using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

public static class MarketMakerQuoteSafety
{
    public static bool HasFreshHeartbeat(DateTimeOffset? heartbeat, DateTimeOffset now, int refreshSeconds) =>
        heartbeat is { } at && at <= now && now - at < TimeSpan.FromSeconds(Math.Max(15, refreshSeconds * 3));

    public static void ValidateFairValue(Market market, IReadOnlyCollection<Guid> outcomeIds,
        MarketMakerFairValue? value, DateTimeOffset now)
    {
        if (market.Template != MarketTemplate.ManualBinary) throw new DomainException("mm_family_not_allowed");
        if (value is null || string.IsNullOrWhiteSpace(value.Source) || value.Source.Trim().Length is < 5 or > 1000 ||
            value.ProbabilitiesBps is null || outcomeIds.Count != 2 || value.ProbabilitiesBps.Count != outcomeIds.Count ||
            outcomeIds.Any(id => !value.ProbabilitiesBps.TryGetValue(id, out var probability) || probability is < 100 or > 9900) ||
            value.ProbabilitiesBps.Values.Sum(x => (long)x) != 10_000 || value.ObservedAt > now ||
            value.ValidUntil <= value.ObservedAt || value.ValidUntil - value.ObservedAt > TimeSpan.FromMinutes(15) ||
            value.ValidUntil > (market.TradingClosesAt ?? market.ClosesAt))
            throw new DomainException("mm_fair_value_required");
        if (now >= value.ValidUntil) throw new DomainException("mm_fair_value_expired");
    }

    public static async Task<MarketMakerFairValue?> ReadAsync(PredictionMarketDbContext db, Guid marketId, CancellationToken ct)
    {
        var json = await (from capital in db.MarketMakerCapitals.AsNoTracking()
                          join proposal in db.MarketMakerCapitalProposals.AsNoTracking() on capital.ApprovedProposalId equals proposal.Id
                          where capital.MarketId == marketId && capital.ReturnedAt == null && proposal.MarketId == marketId &&
                              proposal.ConfirmedAt != null && proposal.CancelledAt == null
                          select proposal.RequestJson).SingleOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<MarketMakerCapitalRequest>(json)?.FairValue;
    }
}
