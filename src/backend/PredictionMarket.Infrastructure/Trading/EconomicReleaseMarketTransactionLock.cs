using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

/// <summary>
/// Expands the established per-market transaction lock to the complete economic-release group.
/// The release and link rows are locked first, matching economic-calendar resolution, and market
/// advisory/row locks are then acquired in ascending market-id order.
/// </summary>
public static class EconomicReleaseMarketTransactionLock
{
    public static async Task<IReadOnlyList<Guid>> LoadScopeMarketIdsAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var releaseId = await LoadReleaseIdAsync(db, targetMarketId, cancellationToken);
        if (!releaseId.HasValue) return [targetMarketId];

        var links = await db.EconomicReleaseMarkets.AsNoTracking()
            .Where(link => link.ReleaseId == releaseId.Value)
            .OrderBy(link => link.MarketId)
            .ToListAsync(cancellationToken);
        ValidateLinks(links, targetMarketId);
        return links.Select(link => link.MarketId).ToArray();
    }

    public static async Task<EconomicReleaseMarketLockScope?> AcquireAndLoadAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var releaseId = await LoadReleaseIdAsync(db, targetMarketId, cancellationToken);

        if (!releaseId.HasValue)
        {
            await MarketTransactionLock.AcquireAsync(db, targetMarketId, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, targetMarketId, cancellationToken);
            if (market?.Template == MarketTemplate.EconomicRelease)
                throw new DomainException("Economic-release market membership is unavailable.");
            return market is null
                ? null
                : new EconomicReleaseMarketLockScope(targetMarketId, null, market.EventId, [market]);
        }

        var release = await LoadReleaseForUpdateAsync(db, releaseId.Value, cancellationToken)
            ?? throw new DomainException("Economic release was not found for its market group.");
        var links = await LoadLinksForUpdateAsync(db, release.Id, cancellationToken);
        ValidateLinks(links, targetMarketId);

        var markets = new List<Market>(links.Count);
        foreach (var marketId in links.Select(link => link.MarketId).Order())
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            markets.Add(await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                ?? throw new DomainException("An economic-release sibling market was not found."));
        }

        if (release.PredictionEventId is not { } eventId ||
            markets.Any(market =>
                market.Template != MarketTemplate.EconomicRelease ||
                market.EventId != eventId ||
                !string.Equals(market.SourceProvider, release.Provider, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(market.SourceSymbol, release.ExternalId, StringComparison.Ordinal)))
            throw new DomainException("Economic-release market group identity is inconsistent.");

        return new EconomicReleaseMarketLockScope(targetMarketId, release.Id, eventId, markets);
    }

    private static Task<Guid?> LoadReleaseIdAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken) => db.EconomicReleaseMarkets.AsNoTracking()
        .Where(link => link.MarketId == targetMarketId)
        .Select(link => (Guid?)link.ReleaseId)
        .SingleOrDefaultAsync(cancellationToken);

    private static Task<EconomicRelease?> LoadReleaseForUpdateAsync(
        PredictionMarketDbContext db,
        Guid releaseId,
        CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.EconomicReleases.FromSqlInterpolated(
                $"SELECT * FROM economic_releases WHERE \"Id\" = {releaseId} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken)
        : db.EconomicReleases.AsNoTracking()
            .SingleOrDefaultAsync(release => release.Id == releaseId, cancellationToken);

    private static Task<List<EconomicReleaseMarket>> LoadLinksForUpdateAsync(
        PredictionMarketDbContext db,
        Guid releaseId,
        CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.EconomicReleaseMarkets.FromSqlInterpolated($"""
                SELECT * FROM economic_release_markets
                WHERE "ReleaseId" = {releaseId}
                ORDER BY "MarketId" FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
        : db.EconomicReleaseMarkets.AsNoTracking()
            .Where(link => link.ReleaseId == releaseId)
            .OrderBy(link => link.MarketId)
            .ToListAsync(cancellationToken);

    private static void ValidateLinks(IReadOnlyCollection<EconomicReleaseMarket> links, Guid targetMarketId)
    {
        var variants = Enum.GetValues<EconomicReleaseVariant>();
        if (links.Count != variants.Length ||
            links.All(link => link.MarketId != targetMarketId) ||
            links.Select(link => link.MarketId).Distinct().Count() != variants.Length ||
            links.Select(link => link.Variant).Distinct().Order().SequenceEqual(variants.Order()) is false)
            throw new DomainException("An economic release must own exactly one market for every variant.");
    }
}

public sealed record EconomicReleaseMarketLockScope(
    Guid TargetMarketId,
    Guid? ReleaseId,
    Guid EventId,
    IReadOnlyList<Market> Markets)
{
    public bool IsEconomicRelease => ReleaseId.HasValue;
    public Market TargetMarket => Markets.Single(market => market.Id == TargetMarketId);
    public IReadOnlyList<Guid> MarketIds => Markets.Select(market => market.Id).Order().ToArray();
}
