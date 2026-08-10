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
        var markets = endpoints.MapGroup("/api/markets").WithTags("Markets");
        markets.MapGet("/", async (IMarketQueryService queries, CancellationToken ct) => Results.Ok(await queries.GetMarketsAsync(ct)));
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
        markets.MapGet("/{marketId:guid}", async (Guid marketId, IMarketQueryService queries, CancellationToken ct) =>
            await queries.GetMarketAsync(marketId, ct) is { } market ? Results.Ok(market) : Results.NotFound());
        markets.MapGet("/{marketId:guid}/book", async (Guid marketId, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            if (!await db.Markets.AsNoTracking().AnyAsync(x => x.Id == marketId && x.Status != MarketStatus.Draft, ct)) return Results.NotFound();
            var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == marketId).OrderBy(x => x.SortOrder).ToListAsync(ct);
            var orders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
                .Select(x => new { x.OutcomeId, x.Side, x.LimitPriceAtoms, Remaining = x.Quantity - x.FilledQuantity }).ToListAsync(ct);
            var book = outcomes.Select(outcome => new
            {
                outcome.Id, outcome.Title,
                Bids = orders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Buy).GroupBy(x => x.LimitPriceAtoms)
                    .OrderByDescending(x => x.Key).Take(20).Select(x => new { PriceAtoms = x.Key, Quantity = x.Sum(y => y.Remaining) }),
                Asks = orders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Sell).GroupBy(x => x.LimitPriceAtoms)
                    .OrderBy(x => x.Key).Take(20).Select(x => new { PriceAtoms = x.Key, Quantity = x.Sum(y => y.Remaining) })
            });
            return Results.Ok(new { MarketId = marketId, Outcomes = book });
        });

        var orders = endpoints.MapGroup("/api/orders").WithTags("Orders");
        orders.MapPost("/", async (PlaceOrderRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db, IOrderCommandService commands, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var accountId = await db.WalletAccounts.Where(x => x.OwnerUserId == userId).Select(x => x.Id).SingleAsync(ct);
            var source = request.TimeInForce == OrderTimeInForce.ImmediateOrCancel ? OrderSource.Quick : OrderSource.Limit;
            var result = await commands.PlaceAsync(new PlaceOrderCommand(accountId, request.MarketId, request.OutcomeId,
                request.Side, request.TimeInForce, source, request.LimitPriceAtoms, request.Quantity, request.ClientOrderId), ct);
            return Results.Ok(result);
        }).RequireAuthorization(AuthPolicies.User).RequireAntiforgery().RequireRateLimiting(AuthPolicies.OrderRateLimit);
        orders.MapDelete("/{orderId:guid}", async (Guid orderId, ClaimsPrincipal principal, PredictionMarketDbContext db, IOrderCommandService commands, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var accountId = await db.WalletAccounts.Where(x => x.OwnerUserId == userId).Select(x => x.Id).SingleAsync(ct);
            return await commands.CancelAsync(accountId, orderId, ct) is { } result ? Results.Ok(result) : Results.NotFound();
        }).RequireAuthorization(AuthPolicies.User).RequireAntiforgery().RequireRateLimiting(AuthPolicies.OrderRateLimit);
        return endpoints;
    }
}

public sealed record PlaceOrderRequest(
    Guid MarketId,
    Guid OutcomeId,
    OrderSide Side,
    OrderTimeInForce TimeInForce,
    int LimitPriceAtoms,
    long Quantity,
    Guid ClientOrderId);
