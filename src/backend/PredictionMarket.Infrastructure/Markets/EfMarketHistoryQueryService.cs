using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Markets;

internal sealed class EfMarketHistoryQueryService(
    PredictionMarketDbContext db,
    TimeProvider clock) : IMarketHistoryQueryService
{
    internal const int MaxPointsPerOutcome = 500;
    internal const int MaxSourceFills = 50_000;

    public async Task<MarketHistoryDto?> GetHistoryAsync(
        Guid marketId,
        MarketHistoryRange range,
        CancellationToken cancellationToken = default)
    {
        var market = await db.Markets.AsNoTracking()
            .Where(x => x.Id == marketId && x.Status != MarketStatus.Draft)
            .Select(x => new
            {
                x.Id,
                x.OpensAt,
                x.ClosesAt,
                x.TradingEndedAt,
                Outcomes = x.Outcomes.OrderBy(outcome => outcome.SortOrder)
                    .Select(outcome => new
                    {
                        outcome.Id,
                        outcome.InitialProbabilityBps,
                        outcome.SortOrder
                    })
                    .ToArray()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (market is null) return null;

        var definition = MarketHistoryRangePolicy.Get(range);
        var now = clock.GetUtcNow();
        var tradingAnchor = market.TradingEndedAt is { } endedAt && endedAt < now ? endedAt : now;
        var asOf = tradingAnchor < market.ClosesAt ? tradingAnchor : market.ClosesAt;
        var start = GetRequestedStart(market.OpensAt, asOf, definition.Duration);
        var bucket = TimeSpan.FromSeconds(definition.BucketSeconds);
        var truncated = false;

        var requestedBucketCount = CountBuckets(start, asOf, bucket);
        if (requestedBucketCount > MaxPointsPerOutcome - 1)
        {
            start = asOf - TimeSpan.FromTicks(checked(bucket.Ticks * (MaxPointsPerOutcome - 1L)));
            truncated = true;
        }

        var sourceRows = await RangeRows(market.Id, start, asOf)
            .Take(MaxSourceFills + 1)
            .ToListAsync(cancellationToken);

        if (sourceRows.Count > MaxSourceFills)
        {
            sourceRows.RemoveAt(sourceRows.Count - 1);
            var oldestRetainedAt = sourceRows.Min(x => x.CreatedAt);
            // Never publish an OHLC bucket for which the query discarded its older trades. Advance to
            // the next complete bucket and expose the loss through Truncated.
            start = NextBucketBoundary(start, oldestRetainedAt, bucket);
            if (start > asOf) start = asOf;
            sourceRows = sourceRows.Where(x => x.CreatedAt >= start).ToList();
            truncated = true;
        }

        var baselineByOutcome = new Dictionary<Guid, int>(market.Outcomes.Length);
        // OutcomeId is globally unique and the query shape uses IX_fills_OutcomeId_CreatedAt. At most ten
        // LIMIT 1 lookups avoid scanning/grouping an unbounded market lifetime just to seed the chart.
        foreach (var outcome in market.Outcomes)
        {
            var baseline = await LatestBeforeStartRow(outcome.Id, start).FirstOrDefaultAsync(cancellationToken);
            if (baseline is not null) baselineByOutcome.Add(outcome.Id, baseline.PriceAtoms);
        }

        var orderedRows = sourceRows
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.MatchSequence)
            .ThenBy(x => x.ExecutionPriceKey)
            .ThenBy(x => x.MakerBookSequence)
            .ThenBy(x => x.Id)
            .ToArray();
        var bucketCount = CountBuckets(start, asOf, bucket);
        var outcomes = market.Outcomes.OrderBy(x => x.SortOrder).Select(outcome =>
        {
            var initialPrice = outcome.InitialProbabilityBps;
            var previousClose = baselineByOutcome.GetValueOrDefault(outcome.Id, initialPrice);
            var points = new List<MarketHistoryPointDto>(bucketCount + 1)
            {
                new(start, previousClose, previousClose, previousClose, previousClose, 0, 0, true)
            };
            var outcomeRows = orderedRows.Where(x => x.OutcomeId == outcome.Id)
                .GroupBy(x => GetBucketIndex(x.CreatedAt, start, bucket, bucketCount))
                .Where(group => group.Key >= 0)
                .ToDictionary(group => group.Key, group => group.ToArray());

            for (var index = 0; index < bucketCount; index++)
            {
                var at = start + TimeSpan.FromTicks(checked(bucket.Ticks * (index + 1L)));
                if (at > asOf) at = asOf;
                if (!outcomeRows.TryGetValue(index, out var rows) || rows.Length == 0)
                {
                    points.Add(new(at, previousClose, previousClose, previousClose, previousClose, 0, 0, false));
                    continue;
                }

                var volumeAtoms = 0L;
                foreach (var row in rows) volumeAtoms = checked(volumeAtoms + row.GrossAtoms);
                var open = rows[0].PriceAtoms;
                var close = rows[^1].PriceAtoms;
                points.Add(new(at, open, rows.Max(x => x.PriceAtoms), rows.Min(x => x.PriceAtoms), close,
                    volumeAtoms, rows.Length, false));
                previousClose = close;
            }

            return new OutcomeMarketHistoryDto(outcome.Id, initialPrice, points);
        }).ToArray();

        return new MarketHistoryDto(market.Id, definition.Name, definition.BucketSeconds, asOf, truncated, outcomes);
    }

    private IQueryable<FillHistoryRow> RangeRows(
        Guid marketId,
        DateTimeOffset start,
        DateTimeOffset asOf) =>
        from fill in db.Fills.AsNoTracking()
        join taker in db.Orders.AsNoTracking() on fill.TakerOrderId equals taker.Id
        join maker in db.Orders.AsNoTracking() on fill.MakerOrderId equals maker.Id
        where fill.MarketId == marketId && fill.CreatedAt >= start && fill.CreatedAt <= asOf
        orderby fill.CreatedAt descending,
            taker.BookSequence descending,
            (taker.Side == OrderSide.Buy ? fill.PriceAtoms : -fill.PriceAtoms) descending,
            maker.BookSequence descending,
            fill.Id descending
        select new FillHistoryRow(
            fill.Id,
            fill.OutcomeId,
            fill.PriceAtoms,
            fill.GrossAtoms,
            fill.CreatedAt,
            taker.BookSequence,
            taker.Side == OrderSide.Buy ? fill.PriceAtoms : -fill.PriceAtoms,
            maker.BookSequence);

    internal IQueryable<FillHistoryRow> LatestBeforeStartRow(Guid outcomeId, DateTimeOffset start) =>
        (from fill in db.Fills.AsNoTracking()
         join taker in db.Orders.AsNoTracking() on fill.TakerOrderId equals taker.Id
         join maker in db.Orders.AsNoTracking() on fill.MakerOrderId equals maker.Id
         where fill.OutcomeId == outcomeId && fill.CreatedAt < start
         orderby fill.CreatedAt descending,
             taker.BookSequence descending,
             (taker.Side == OrderSide.Buy ? fill.PriceAtoms : -fill.PriceAtoms) descending,
             maker.BookSequence descending,
             fill.Id descending
         select new FillHistoryRow(
             fill.Id,
             fill.OutcomeId,
             fill.PriceAtoms,
             fill.GrossAtoms,
             fill.CreatedAt,
             taker.BookSequence,
             taker.Side == OrderSide.Buy ? fill.PriceAtoms : -fill.PriceAtoms,
             maker.BookSequence))
        .Take(1);

    private static DateTimeOffset GetRequestedStart(
        DateTimeOffset opensAt,
        DateTimeOffset asOf,
        TimeSpan? duration)
    {
        if (opensAt >= asOf) return asOf;
        if (!duration.HasValue) return opensAt;
        var requested = asOf - duration.Value;
        return requested > opensAt ? requested : opensAt;
    }

    private static int CountBuckets(DateTimeOffset start, DateTimeOffset asOf, TimeSpan bucket)
    {
        var ticks = (asOf - start).Ticks;
        if (ticks <= 0) return 0;
        return checked((int)((ticks + bucket.Ticks - 1) / bucket.Ticks));
    }

    private static int GetBucketIndex(
        DateTimeOffset at,
        DateTimeOffset start,
        TimeSpan bucket,
        int bucketCount)
    {
        if (bucketCount == 0 || at < start) return -1;
        var index = (at - start).Ticks / bucket.Ticks;
        return checked((int)Math.Min(index, bucketCount - 1L));
    }

    private static DateTimeOffset NextBucketBoundary(
        DateTimeOffset start,
        DateTimeOffset at,
        TimeSpan bucket)
    {
        var elapsedTicks = Math.Max(0, (at - start).Ticks);
        var buckets = elapsedTicks / bucket.Ticks + 1;
        return start + TimeSpan.FromTicks(checked(bucket.Ticks * buckets));
    }

    internal sealed record FillHistoryRow(
        Guid Id,
        Guid OutcomeId,
        int PriceAtoms,
        long GrossAtoms,
        DateTimeOffset CreatedAt,
        long MatchSequence,
        int ExecutionPriceKey,
        long MakerBookSequence);
}
