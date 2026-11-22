using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var account = endpoints.MapGroup("/api/account").WithTags("Account").RequireAuthorization(AuthPolicies.User);
        account.MapGet("/wallet", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var wallet = await GetWalletAsync(principal, db, ct);
            return Results.Ok(new
            {
                wallet.Id, wallet.AvailableAtoms, wallet.ReservedAtoms,
                AvailableVusd = MarketConstants.AtomsToVusd(wallet.AvailableAtoms),
                ReservedVusd = MarketConstants.AtomsToVusd(wallet.ReservedAtoms)
            });
        });

        account.MapGet("/portfolio", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var wallet = await GetWalletAsync(principal, db, ct);
            var rows = await (from position in db.Positions.AsNoTracking()
                              join outcome in db.Outcomes.AsNoTracking() on position.OutcomeId equals outcome.Id
                              join market in db.Markets.AsNoTracking() on outcome.MarketId equals market.Id
                              where position.AccountId == wallet.Id && position.Quantity > 0
                              orderby market.ClosesAt, outcome.SortOrder
                              select new { position, outcome, market }).ToListAsync(ct);
            var outcomeIds = rows.Select(x => x.outcome.Id).ToArray();
            var lastPrices = await db.Fills.AsNoTracking().Where(x => outcomeIds.Contains(x.OutcomeId)).GroupBy(x => x.OutcomeId)
                .Select(group => new
                {
                    OutcomeId = group.Key,
                    Price = group.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.MatchSequence)
                        .ThenByDescending(x => x.ExecutionIndex).Select(x => x.PriceAtoms).First()
                })
                .ToDictionaryAsync(x => x.OutcomeId, x => x.Price, ct);
            return Results.Ok(rows.Select(row =>
            {
                var mark = lastPrices.GetValueOrDefault(row.outcome.Id, row.outcome.InitialProbabilityBps);
                return new
                {
                    MarketId = row.market.Id, MarketSlug = row.market.Slug, MarketTitle = row.market.Title,
                    row.market.Status, row.market.ClosesAt,
                    OutcomeId = row.outcome.Id, OutcomeTitle = row.outcome.Title, OutcomeSortOrder = row.outcome.SortOrder,
                    row.position.Quantity, row.position.ReservedQuantity, row.position.FreeQuantity, row.position.CostBasisAtoms,
                    AverageEntryAtoms = row.position.Quantity == 0 ? 0 : row.position.CostBasisAtoms / (decimal)row.position.Quantity,
                    MarkPriceAtoms = mark, MarkValueAtoms = checked(row.position.Quantity * mark), row.position.RealizedPnlAtoms
                };
            }));
        });

        account.MapGet("/orders", async (ClaimsPrincipal principal, OrderStatus? status, int? take, bool? activeOnly, Guid? afterId, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var wallet = await GetWalletAsync(principal, db, ct); var limit = Math.Clamp(take ?? 100, 1, 200);
            var query = from order in db.Orders.AsNoTracking()
                        join outcome in db.Outcomes.AsNoTracking() on order.OutcomeId equals outcome.Id
                        join market in db.Markets.AsNoTracking() on order.MarketId equals market.Id
                        where order.AccountId == wallet.Id
                        select new { order, outcome, market };
            if (status.HasValue) query = query.Where(x => x.order.Status == status.Value);
            if (activeOnly == true) query = query.Where(x => x.order.Status == OrderStatus.Open || x.order.Status == OrderStatus.PartiallyFilled);
            if (afterId is { } cursor)
            {
                var at = await db.Orders.AsNoTracking().Where(x => x.AccountId == wallet.Id && x.Id == cursor)
                    .Select(x => (DateTimeOffset?)x.CreatedAt).SingleOrDefaultAsync(ct);
                if (!at.HasValue) return Results.BadRequest(new { error = "operations_invalid_cursor" });
                query = query.Where(x => x.order.CreatedAt < at.Value || (x.order.CreatedAt == at.Value && x.order.Id.CompareTo(cursor) < 0));
            }
            var fillsPerOrder = Math.Min(200, 1000 / limit);
            return Results.Ok(await query.OrderByDescending(x => x.order.CreatedAt).ThenByDescending(x => x.order.Id).Take(limit).Select(x => new
            {
                x.order.Id, x.order.MarketId, MarketSlug = x.market.Slug, MarketTitle = x.market.Title,
                x.order.OutcomeId, OutcomeTitle = x.outcome.Title, OutcomeSortOrder = x.outcome.SortOrder,
                x.order.Side, x.order.TimeInForce, x.order.Source, x.order.LimitPriceAtoms, x.order.Quantity,
                x.order.FilledQuantity, RemainingQuantity = x.order.Quantity - x.order.FilledQuantity,
                x.order.Status, x.order.CreatedAt, x.order.ClosedAt,
                TotalFeeAtoms = db.Fills.Where(fill => fill.BuyOrderId == x.order.Id || fill.SellOrderId == x.order.Id)
                    .Sum(fill => (long?)(fill.BuyOrderId == x.order.Id ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms)) ?? 0,
                FillCount = db.Fills.Count(fill => fill.BuyOrderId == x.order.Id || fill.SellOrderId == x.order.Id),
                Fills = db.Fills.Where(fill => fill.BuyOrderId == x.order.Id || fill.SellOrderId == x.order.Id)
                    .OrderByDescending(fill => fill.CreatedAt).ThenByDescending(fill => fill.MatchSequence)
                    .ThenByDescending(fill => fill.ExecutionIndex).ThenByDescending(fill => fill.Id).Take(fillsPerOrder)
                    .Select(fill => new { fill.Id, fill.PriceAtoms, fill.Quantity, fill.CreatedAt,
                        FeeAtoms = fill.BuyOrderId == x.order.Id ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
                        AppliedFeeRate = (fill.BuyOrderId == x.order.Id ? fill.BuyerAppliedFeeRate : fill.SellerAppliedFeeRate)
                            ?? (fill.MakerOrderId == x.order.Id ? fill.MakerFeeRate : fill.TakerFeeRate),
                        FeeProfileId = (fill.BuyOrderId == x.order.Id ? fill.BuyerFeeProfileId : fill.SellerFeeProfileId) ?? fill.FeeProfileId,
                        FeeProfileRevision = (fill.BuyOrderId == x.order.Id ? fill.BuyerFeeProfileRevision : fill.SellerFeeProfileRevision) ?? fill.FeeProfileRevision,
                        FeeModel = fill.BuyOrderId == x.order.Id ? fill.BuyerFeeModel : fill.SellerFeeModel,
                        IsMaker = fill.MakerOrderId == x.order.Id }).ToList()
            }).ToListAsync(ct));
        });

        account.MapGet("/fills", async (ClaimsPrincipal principal, int? take, Guid? orderId, Guid? afterId, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var wallet = await GetWalletAsync(principal, db, ct); var limit = Math.Clamp(take ?? 100, 1, 200);
            return Results.Ok(await LoadFillsAsync(wallet.Id, limit, db, ct, orderId, afterId));
        });

        account.MapGet("/ledger", async (ClaimsPrincipal principal, int? take, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var wallet = await GetWalletAsync(principal, db, ct); var limit = Math.Clamp(take ?? 100, 1, 200);
            var entries = await (from entry in db.LedgerEntries.AsNoTracking()
                                 join journal in db.LedgerJournals.AsNoTracking() on entry.JournalId equals journal.Id
                                 where entry.AccountId == wallet.Id
                                 orderby journal.CreatedAt descending, entry.Id descending
                                 select new { entry.Id, entry.JournalId, journal.Type, journal.Reference, entry.Bucket, entry.AmountAtoms, journal.CreatedAt })
                .Take(limit).ToListAsync(ct);
            return Results.Ok(entries);
        });
        return endpoints;
    }

    internal static async Task<List<AccountFillResponse>> LoadFillsAsync(Guid accountId, int limit, PredictionMarketDbContext db, CancellationToken ct, Guid? orderId = null, Guid? afterId = null)
    {
        var fills = db.Fills.AsNoTracking().Where(fill => fill.BuyerAccountId == accountId || (fill.Kind == FillKind.Trade && fill.SellerAccountId == accountId));
        if (orderId is { } order) fills = fills.Where(f => f.BuyOrderId == order || f.SellOrderId == order);
        if (afterId is { } cursor)
        {
            var row = await fills.Where(f => f.Id == cursor).Select(f => new { f.CreatedAt, f.MatchSequence, f.ExecutionIndex }).SingleOrDefaultAsync(ct);
            if (row is null) throw new DomainException("operations_invalid_cursor");
            fills = fills.Where(f => f.CreatedAt < row.CreatedAt || (f.CreatedAt == row.CreatedAt &&
                (f.MatchSequence < row.MatchSequence || (f.MatchSequence == row.MatchSequence &&
                 (f.ExecutionIndex < row.ExecutionIndex || (f.ExecutionIndex == row.ExecutionIndex && f.Id.CompareTo(cursor) < 0))))));
        }
        return await (from fill in fills
                join outcome in db.Outcomes.AsNoTracking() on fill.OutcomeId equals outcome.Id
                join market in db.Markets.AsNoTracking() on fill.MarketId equals market.Id
                orderby fill.CreatedAt descending, fill.MatchSequence descending, fill.ExecutionIndex descending, fill.Id descending
                select new AccountFillResponse(
                    fill.Id,
                    fill.MarketId,
                    market.Slug,
                    market.Title,
                    fill.OutcomeId,
                    outcome.Title,
                    fill.BuyerAccountId == accountId ? OrderSide.Buy : OrderSide.Sell,
                    fill.PriceAtoms,
                    fill.Quantity,
                    fill.GrossAtoms,
                    fill.CreatedAt,
                    fill.MakerOrderId == (fill.BuyerAccountId == accountId ? fill.BuyOrderId : fill.SellOrderId),
                    fill.BuyerAccountId == accountId ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
                    (fill.BuyerAccountId == accountId ? fill.BuyerAppliedFeeRate : fill.SellerAppliedFeeRate) ??
                        (fill.MakerOrderId == (fill.BuyerAccountId == accountId ? fill.BuyOrderId : fill.SellOrderId) ? fill.MakerFeeRate : fill.TakerFeeRate),
                    (fill.BuyerAccountId == accountId ? fill.BuyerFeeProfileId : fill.SellerFeeProfileId) ?? fill.FeeProfileId,
                    (fill.BuyerAccountId == accountId ? fill.BuyerFeeProfileRevision : fill.SellerFeeProfileRevision) ?? fill.FeeProfileRevision,
                    fill.MakerFeeRate, fill.TakerFeeRate,
                    fill.BuyerAccountId == accountId ? fill.BuyerFeeModel : fill.SellerFeeModel))
            .Take(limit)
            .ToListAsync(ct);
    }

    private static async Task<Domain.Wallet.WalletAccount> GetWalletAsync(ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        return await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == userId, ct);
    }
}

internal sealed record AccountFillResponse(
    Guid Id,
    Guid MarketId,
    string MarketSlug,
    string MarketTitle,
    Guid OutcomeId,
    string OutcomeTitle,
    OrderSide Side,
    int PriceAtoms,
    long Quantity,
    long GrossAtoms,
    DateTimeOffset CreatedAt,
    bool IsMaker,
    long FeeAtoms,
    decimal AppliedFeeRate,
    Guid? FeeProfileId,
    long FeeProfileRevision,
    decimal MakerFeeRate,
    decimal TakerFeeRate,
    Domain.Trading.TradingFeeModel? FeeModel);
