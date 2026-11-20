using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace PredictionMarket.Api;

public static class Endpoints
{
    public static IEndpointRouteBuilder MapPredictionMarketEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var events = endpoints.MapGroup("/api/events").WithTags("Events");
        events.MapGet("/{eventId:guid}", async (Guid eventId, IMarketQueryService queries, CancellationToken ct) =>
            await queries.GetEventAsync(eventId, ct) is { } predictionEvent ? Results.Ok(predictionEvent) : Results.NotFound());

        var markets = endpoints.MapGroup("/api/markets").WithTags("Markets");
        markets.MapGet("/", async (HttpContext context, PredictionMarketDbContext db, IMarketQueryService queries, CancellationToken ct) =>
            Results.Ok(await WhiteLabelContext.FilterVisibleAsync(db, WhiteLabelContext.Effective(context),
                await queries.GetMarketsAsync(ct), x => x.EventId, ct)));
        markets.MapGet("/by-slug/{slug}", async (string slug, IMarketQueryService queries, CancellationToken ct) =>
            await queries.GetMarketBySlugAsync(slug, ct) is { } market ? Results.Ok(market) : Results.NotFound());
        markets.MapGet("/{marketId:guid}/history", async (Guid marketId, string? range, HttpContext context, IMarketHistoryQueryService queries, CancellationToken ct) =>
        {
            // A trade may be the final realtime event for a market. Its immediate refetch must never receive
            // a pre-trade server/proxy cache entry with no later event available to correct the chart.
            context.Response.Headers.CacheControl = "no-store";
            var requestedRange = range ?? "1d";
            if (!MarketHistoryRangePolicy.TryParse(requestedRange, out var parsedRange))
                return Results.BadRequest(new { Error = "invalid_history_range", Allowed = MarketHistoryRangePolicy.AllowedValues });
            return await queries.GetHistoryAsync(marketId, parsedRange, ct) is { } history
                ? Results.Ok(history)
                : Results.NotFound();
        }).RequireRateLimiting(AuthPolicies.HistoryRateLimit);
        markets.MapGet("/{marketId:guid}/reference-history", async (
            Guid marketId,
            string? interval,
            DateTimeOffset? from,
            DateTimeOffset? to,
            HttpContext context,
            IReferenceHistoryQueryService queries,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var requestedInterval = interval ?? "15m";
            if (!ReferenceHistoryPolicy.IsAllowedInterval(requestedInterval))
                return Results.BadRequest(new { Error = "invalid_reference_interval", Allowed = ReferenceHistoryPolicy.AllowedIntervals });
            if (!from.HasValue || !to.HasValue || !ReferenceHistoryPolicy.IsValidRange(from.Value, to.Value))
                return Results.BadRequest(new { Error = "invalid_reference_range", MaxDays = 400 });
            return await queries.GetAsync(marketId, requestedInterval, from.Value, to.Value, ct) is { } history
                ? Results.Ok(history)
                : Results.NotFound();
        }).RequireRateLimiting(AuthPolicies.HistoryRateLimit);
        markets.MapGet("/{marketId:guid}", async (Guid marketId, IMarketQueryService queries, CancellationToken ct) =>
            await queries.GetMarketAsync(marketId, ct) is { } market ? Results.Ok(market) : Results.NotFound());
        markets.MapGet("/{marketId:guid}/book", GetMarketBookAsync);

        var orders = endpoints.MapGroup("/api/orders").WithTags("Orders");
        foreach (var preview in new[] { false, true })
        {
            orders.MapPost(preview ? "/preview" : "/", (PlaceOrderRequest request, HttpContext context,
                PredictionMarketDbContext db, IOrderCommandService commands, CancellationToken ct) =>
                ProcessOrderAsync(preview, request, context, db, commands, ct))
                .RequireAuthorization(AuthPolicies.User).RequireAntiforgery().RequireRateLimiting(AuthPolicies.OrderRateLimit);
        }
        orders.MapDelete("/{orderId:guid}", async (Guid orderId, ClaimsPrincipal principal, PredictionMarketDbContext db, IOrderCommandService commands, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var accountId = await db.WalletAccounts.Where(x => x.OwnerUserId == userId).Select(x => x.Id).SingleAsync(ct);
            return await commands.CancelAsync(accountId, orderId, ct) is { } result ? Results.Ok(result) : Results.NotFound();
        }).RequireAuthorization(AuthPolicies.User).RequireAntiforgery().RequireRateLimiting(AuthPolicies.OrderRateLimit);
        return endpoints;
    }

    private static async Task<IResult> ProcessOrderAsync(bool preview, PlaceOrderRequest request, HttpContext context,
        PredictionMarketDbContext db, IOrderCommandService commands, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var userId = context.User.GetUserId();
        var accountId = await db.WalletAccounts.Where(x => x.OwnerUserId == userId).Select(x => x.Id).SingleAsync(ct);
        // A white label that hides a market blocks new exposure there for its clients. Selling owned inventory and
        // cancelling stay available, so hiding never traps a position (ADR 0004).
        if (request.Side == OrderSide.Buy)
        {
            var whiteLabelId = await db.Users.Where(x => x.Id == userId).Select(x => x.WhiteLabelId).SingleAsync(ct);
            if (!await WhiteLabelContext.IsMarketVisibleAsync(db, whiteLabelId, request.MarketId, ct))
                return Results.Conflict(new { error = "market_not_available" });
        }
        var source = request.TimeInForce == OrderTimeInForce.ImmediateOrCancel ? OrderSource.Quick : OrderSource.Limit;
        var command = new PlaceOrderCommand(accountId, request.MarketId, request.OutcomeId,
            request.Side, request.TimeInForce, source, request.LimitPriceAtoms, request.Quantity, request.ClientOrderId,
            request.ExpectedFeeProfileId, request.ExpectedFeeProfileRevision);
        if (!preview) return Results.Ok(await commands.PlaceAsync(command, ct));
        if (!db.Database.IsRelational()) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        // PlaceAsync enlists in this outer transaction. Even its early exits and outbox writes roll back.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var estimate = await commands.PlaceAsync(command with { ClientOrderId = Guid.NewGuid() }, ct);
        await tx.RollbackAsync(ct);
        db.ChangeTracker.Clear();
        return Results.Ok(new OrderExecutionEstimate(estimate.FilledQuantity, estimate.Fills.Sum(f => f.GrossAtoms),
            estimate.Fills.Sum(f => f.FeeAtoms)));
    }

    internal static async Task<IResult> GetMarketBookAsync(
        Guid marketId,
        HttpContext context,
        PredictionMarketDbContext db,
        CancellationToken ct)
    {
        // The response is the reconnect/event recovery snapshot. A cached pre-trade book would leave the browser
        // permanently stale when the triggering event has already been delivered.
        context.Response.Headers.CacheControl = "no-store";
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct) : null;
        var market = await db.Markets.AsNoTracking()
            .Where(x => x.Id == marketId && x.Status != MarketStatus.Draft)
            .Select(x => new { x.BookVersion, x.Template })
            .SingleOrDefaultAsync(ct);
        if (market is null) return Results.NotFound();

        var outcomes = await db.Outcomes.AsNoTracking()
            .Where(x => x.MarketId == marketId)
            .OrderBy(x => x.SortOrder)
            .ToListAsync(ct);
        var supportsParticipantMint = MarketConstants.SupportsParticipantMint(market.Template, outcomes.Count);
        var orders = await db.Orders.AsNoTracking()
            .Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => new
            {
                x.OutcomeId, x.Side, x.LimitPriceAtoms, Remaining = x.Quantity - x.FilledQuantity,
                Participant = supportsParticipantMint && x.Source != OrderSource.MarketMaker &&
                    db.WalletAccounts.Any(account => account.Id == x.AccountId && account.Kind == WalletAccountKind.User &&
                        db.Users.Any(user => user.Id == account.OwnerUserId && !user.IsBlocked))
            })
            .ToListAsync(ct);
        var recentTrades = await db.Fills.AsNoTracking()
            .Where(x => x.MarketId == marketId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.MatchSequence)
            .ThenByDescending(x => x.ExecutionIndex)
            .ThenByDescending(x => x.Id)
            .Take(50)
            .Select(x => new MarketBookTradeResponse(x.Id, x.OutcomeId, x.Kind, x.ExecutionGroupId, x.PriceAtoms,
                x.Quantity, x.CreatedAt, x.MatchSequence, x.ExecutionIndex))
            .ToListAsync(ct);
        var book = outcomes.Select(outcome => new MarketBookOutcomeResponse(
            outcome.Id,
            outcome.Title,
            orders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Buy)
                .GroupBy(x => x.LimitPriceAtoms)
                .OrderByDescending(x => x.Key)
                .Take(20)
                .Select(x => new MarketBookLevelResponse(x.Key, x.Sum(y => y.Remaining),
                    x.Where(y => y.Participant).Sum(y => y.Remaining)))
                .ToArray(),
            orders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Sell)
                .GroupBy(x => x.LimitPriceAtoms)
                .OrderBy(x => x.Key)
                .Take(20)
                .Select(x => new MarketBookLevelResponse(x.Key, x.Sum(y => y.Remaining)))
                .ToArray()))
            .ToArray();

        if (transaction is not null) await transaction.CommitAsync(ct);
        return Results.Ok(new MarketBookResponse(marketId, market.BookVersion, book, recentTrades));
    }
}

internal sealed record MarketBookLevelResponse(int PriceAtoms, long Quantity, long ParticipantQuantity = 0);
internal sealed record MarketBookOutcomeResponse(
    Guid Id,
    string Title,
    IReadOnlyList<MarketBookLevelResponse> Bids,
    IReadOnlyList<MarketBookLevelResponse> Asks);
internal sealed record MarketBookTradeResponse(
    Guid Id,
    Guid OutcomeId,
    FillKind Kind,
    Guid ExecutionGroupId,
    int PriceAtoms,
    long Quantity,
    DateTimeOffset CreatedAt,
    long MatchSequence,
    int ExecutionIndex);
internal sealed record MarketBookResponse(
    Guid MarketId,
    long BookVersion,
    IReadOnlyList<MarketBookOutcomeResponse> Outcomes,
    IReadOnlyList<MarketBookTradeResponse> RecentTrades);

public sealed record OrderExecutionEstimate(long FilledQuantity, long GrossAtoms, long FeeAtoms);

public sealed record PlaceOrderRequest(
    Guid MarketId,
    Guid OutcomeId,
    OrderSide Side,
    OrderTimeInForce TimeInForce,
    int LimitPriceAtoms,
    long Quantity,
    Guid ClientOrderId,
    Guid? ExpectedFeeProfileId = null,
    long? ExpectedFeeProfileRevision = null);
