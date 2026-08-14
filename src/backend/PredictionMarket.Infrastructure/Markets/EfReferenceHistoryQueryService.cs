using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Markets;

internal sealed class EfReferenceHistoryQueryService(PredictionMarketDbContext db, TimeProvider clock)
    : IReferenceHistoryQueryService
{
    public async Task<ReferenceHistoryDto?> GetAsync(
        Guid marketId,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        var market = await db.Markets.AsNoTracking()
            .Where(x => x.Id == marketId && x.Status != MarketStatus.Draft &&
                        x.SourceProvider == "twelvedata" && x.SourceSymbol != null)
            .Select(x => new { x.Id, Provider = x.SourceProvider!, Symbol = x.SourceSymbol!, x.OpensAt, x.ClosesAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (market is null) return null;

        var boundedFrom = from < market.OpensAt ? market.OpensAt : from;
        var boundedTo = to > market.ClosesAt ? market.ClosesAt : to;
        if (boundedTo <= boundedFrom)
            return new ReferenceHistoryDto(market.Id, market.Provider, market.Symbol, interval, boundedFrom, [], []);

        var candles = await db.QuoteCandles.AsNoTracking()
            .Where(x => x.Provider == market.Provider && x.Symbol == market.Symbol && x.Interval == interval &&
                        x.WindowStart >= boundedFrom && x.WindowStart < boundedTo && x.WindowEnd <= boundedTo)
            .OrderBy(x => x.WindowStart)
            .Take(ReferenceHistoryPolicy.MaxPoints + 1)
            .Select(x => new
            {
                Point = new ReferenceHistoryPointDto(x.WindowStart, x.Open, x.High, x.Low, x.Close, x.Volume),
                x.WindowEnd
            })
            .ToListAsync(cancellationToken);
        if (candles.Count > ReferenceHistoryPolicy.MaxPoints)
            throw new DomainException("Reference history range contains too many points; request a larger interval.");

        var ticks = await LoadDisplayTicksAsync(market.Provider, market.Symbol, boundedFrom, boundedTo, cancellationToken);

        var lastCandleEnd = candles.Count == 0 ? (DateTimeOffset?)null : candles[^1].WindowEnd;
        var lastTickAt = ticks.Count == 0 ? (DateTimeOffset?)null : ticks[^1].At;
        var asOf = lastCandleEnd is { } candleEnd && lastTickAt is { } tickAt
            ? (tickAt > candleEnd ? tickAt : candleEnd)
            : lastCandleEnd ?? lastTickAt ?? boundedFrom;
        return new ReferenceHistoryDto(market.Id, market.Provider, market.Symbol, interval, asOf,
            candles.Select(x => x.Point).ToArray(), ticks);
    }

    private async Task<IReadOnlyList<ReferenceTickDto>> LoadDisplayTicksAsync(
        string provider,
        string symbol,
        DateTimeOffset boundedFrom,
        DateTimeOffset boundedTo,
        CancellationToken cancellationToken)
    {
        var retainedFrom = clock.GetUtcNow().ToUniversalTime() - ReferenceHistoryPolicy.DisplayTickRetention;
        var tickFrom = boundedFrom < retainedFrom ? retainedFrom : boundedFrom;
        if (tickFrom >= boundedTo)
            return [];

        var range = boundedTo - boundedFrom;
        var query = db.QuoteDisplayTicks.AsNoTracking()
            .Where(x => x.Provider == provider && x.Symbol == symbol &&
                        x.At >= tickFrom && x.At < boundedTo);

        if (ReferenceHistoryPolicy.DisplayTickSampleInterval(range) == TimeSpan.Zero)
        {
            var newest = await query
                .OrderByDescending(x => x.At)
                .Take(ReferenceHistoryPolicy.MaxTicks)
                .Select(x => new ReferenceTickDto(x.At, x.Price))
                .ToListAsync(cancellationToken);
            newest.Reverse();
            return newest;
        }

        var rawTicks = await query
            .OrderBy(x => x.At)
            .Select(x => new ReferenceTickDto(x.At, x.Price))
            .ToListAsync(cancellationToken);
        return ReferenceHistoryPolicy.SampleTicks(rawTicks, range);
    }
}
