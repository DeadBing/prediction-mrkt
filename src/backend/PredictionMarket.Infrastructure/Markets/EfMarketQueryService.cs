using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Markets;

internal sealed class EfMarketQueryService(PredictionMarketDbContext db) : IMarketQueryService
{
    public async Task<IReadOnlyList<MarketSummaryDto>> GetMarketsAsync(CancellationToken cancellationToken = default)
    {
        var ids = await db.Markets.AsNoTracking().Where(x => x.Status != MarketStatus.Draft)
            .OrderByDescending(x => x.CreatedAt).Select(x => x.Id).Take(100).ToListAsync(cancellationToken);
        return await BuildAsync(ids, cancellationToken);
    }

    public async Task<MarketSummaryDto?> GetMarketAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        var id = await db.Markets.AsNoTracking().Where(x => x.Id == marketId && x.Status != MarketStatus.Draft)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        return id.HasValue ? (await BuildAsync([id.Value], cancellationToken)).SingleOrDefault() : null;
    }

    public async Task<MarketSummaryDto?> GetMarketBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.Length > 100) return null;
        var ids = await db.Markets.AsNoTracking().Where(x => x.Slug == slug && x.Status != MarketStatus.Draft)
            .Select(x => x.Id).Take(2).ToListAsync(cancellationToken);
        return ids.Count == 1 ? (await BuildAsync(ids, cancellationToken)).SingleOrDefault() : null;
    }

    private async Task<IReadOnlyList<MarketSummaryDto>> BuildAsync(IReadOnlyCollection<Guid> marketIds, CancellationToken cancellationToken)
    {
        if (marketIds.Count == 0) return [];
        var markets = await db.Markets.AsNoTracking().Where(x => marketIds.Contains(x.Id) && x.Status != MarketStatus.Draft).ToListAsync(cancellationToken);
        var ids = markets.Select(x => x.Id).ToArray();
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => ids.Contains(x.MarketId)).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var orders = await db.Orders.AsNoTracking().Where(x => ids.Contains(x.MarketId) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => new { x.MarketId, x.OutcomeId, x.Side, x.LimitPriceAtoms, Remaining = x.Quantity - x.FilledQuantity })
            .ToListAsync(cancellationToken);
        // MVP history is intentionally bounded by the local play-money deployment. Loading the selected markets' fills once
        // keeps volume, unique-trader counts and per-market recent trades mutually consistent without N+1 queries.
        var fills = await db.Fills.AsNoTracking().Where(x => ids.Contains(x.MarketId))
            .Select(x => new { x.Id, x.MarketId, x.OutcomeId, x.BuyerAccountId, x.SellerAccountId, x.PriceAtoms, x.Quantity, x.GrossAtoms, x.CreatedAt })
            .ToListAsync(cancellationToken);
        var order = marketIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);

        return markets.OrderBy(x => order[x.Id]).Select(market =>
        {
            var marketOutcomes = outcomes.Where(x => x.MarketId == market.Id).OrderBy(x => x.SortOrder).ToArray();
            var marketOrders = orders.Where(x => x.MarketId == market.Id).ToArray();
            var marketFills = fills.Where(x => x.MarketId == market.Id).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToArray();
            var books = marketOutcomes.Select(outcome =>
            {
                var outcomeOrders = marketOrders.Where(x => x.OutcomeId == outcome.Id).ToArray();
                var last = marketFills.FirstOrDefault(x => x.OutcomeId == outcome.Id);
                return new OutcomeBookDto(outcome.Id, outcome.Slug, outcome.Title, outcome.SortOrder, outcome.InitialProbabilityBps,
                    outcomeOrders.Where(x => x.Side == OrderSide.Buy).Select(x => (int?)x.LimitPriceAtoms).Max(),
                    outcomeOrders.Where(x => x.Side == OrderSide.Sell).Select(x => (int?)x.LimitPriceAtoms).Min(),
                    last?.PriceAtoms);
            }).ToArray();
            var volume = marketFills.Aggregate(0L, (total, fill) => checked(total + fill.GrossAtoms));
            var traders = marketFills.SelectMany(fill => new[] { fill.BuyerAccountId, fill.SellerAccountId }).Distinct().Count();
            var liquidity = marketOrders.Aggregate(0L, (total, resting) =>
                checked(total + checked(resting.Remaining * (long)resting.LimitPriceAtoms)));
            var recent = marketFills.Take(20).Select(fill => new RecentTradeDto(fill.Id, fill.OutcomeId, fill.PriceAtoms, fill.Quantity, fill.CreatedAt)).ToArray();
            return new MarketSummaryDto(market.Id, market.EventId, market.Slug, market.Title, market.Rules, market.Template,
                market.Status, market.OpensAt, market.ClosesAt, market.ExpectedResolutionAt, market.SourceProvider,
                market.SourceSymbol, market.SourceInterval, market.BookVersion, books, volume, traders, liquidity, recent);
        }).ToArray();
    }
}
