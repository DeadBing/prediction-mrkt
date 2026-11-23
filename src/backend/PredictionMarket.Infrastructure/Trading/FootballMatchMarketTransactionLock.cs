using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

/// <summary>
/// Expands the established per-market transaction lock to the complete football match-winner group.
/// The fixture and link rows are locked first; market advisory/row locks follow in ascending market-id order.
/// </summary>
public static class FootballMatchMarketTransactionLock
{
    public static async Task<IReadOnlyList<Guid>?> TryLoadScopeMarketIdsAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var matchId = await LoadMatchIdAsync(db, targetMarketId, cancellationToken);
        if (!matchId.HasValue)
        {
            if (await db.Markets.AnyAsync(x => x.Id == targetMarketId && x.Template == MarketTemplate.FootballMatch, cancellationToken))
                throw new DomainException("A football market has no match group.");
            return null;
        }

        var links = await db.FootballMatchMarkets.AsNoTracking()
            .Where(link => link.MatchId == matchId.Value)
            .OrderBy(link => link.MarketId)
            .ToListAsync(cancellationToken);
        ValidateLinks(links, targetMarketId);
        return links.Select(link => link.MarketId).ToArray();
    }

    public static async Task<FootballMatchMarketLockScope?> TryAcquireAndLoadAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var matchId = await LoadMatchIdAsync(db, targetMarketId, cancellationToken);
        if (!matchId.HasValue)
        {
            if (await db.Markets.AnyAsync(x => x.Id == targetMarketId && x.Template == MarketTemplate.FootballMatch, cancellationToken))
                throw new DomainException("A football market has no match group.");
            return null;
        }

        var match = await LoadMatchForUpdateAsync(db, matchId.Value, cancellationToken)
            ?? throw new DomainException("Football match was not found for its market group.");
        var links = await LoadLinksForUpdateAsync(db, match.Id, cancellationToken);
        ValidateLinks(links, targetMarketId);

        var markets = new List<Market>(links.Count);
        foreach (var marketId in links.Select(link => link.MarketId).Order())
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            markets.Add(await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                ?? throw new DomainException("A football-match sibling market was not found."));
        }

        if (match.PredictionEventId is not { } eventId || markets.Any(market => !MatchesFixture(market, match)))
            throw new DomainException("Football-match market group identity is inconsistent.");

        return new FootballMatchMarketLockScope(targetMarketId, match.Id, eventId, markets);
    }

    internal static bool MatchesFixture(Market market, FootballMatch match) =>
        market.Template == MarketTemplate.FootballMatch && market.EventId == match.PredictionEventId &&
        string.Equals(market.SourceProvider, match.Provider, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(market.SourceSymbol, match.ExternalEventId, StringComparison.Ordinal);

    private static Task<Guid?> LoadMatchIdAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken) => db.FootballMatchMarkets.AsNoTracking()
        .Where(link => link.MarketId == targetMarketId)
        .Select(link => (Guid?)link.MatchId)
        .SingleOrDefaultAsync(cancellationToken);

    private static Task<FootballMatch?> LoadMatchForUpdateAsync(
        PredictionMarketDbContext db,
        Guid matchId,
        CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.FootballMatches.FromSqlInterpolated(
                $"SELECT * FROM football_matches WHERE \"Id\" = {matchId} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken)
        : db.FootballMatches.AsNoTracking()
            .SingleOrDefaultAsync(match => match.Id == matchId, cancellationToken);

    private static Task<List<FootballMatchMarket>> LoadLinksForUpdateAsync(
        PredictionMarketDbContext db,
        Guid matchId,
        CancellationToken cancellationToken) => db.Database.IsNpgsql()
        ? db.FootballMatchMarkets.FromSqlInterpolated($"""
                SELECT * FROM football_match_markets
                WHERE "MatchId" = {matchId}
                ORDER BY "MarketId" FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
        : db.FootballMatchMarkets.AsNoTracking()
            .Where(link => link.MatchId == matchId)
            .OrderBy(link => link.MarketId)
            .ToListAsync(cancellationToken);

    private static void ValidateLinks(IReadOnlyCollection<FootballMatchMarket> links, Guid targetMarketId)
    {
        var variants = Enum.GetValues<FootballMatchWinner>();
        if (links.Count != variants.Length ||
            links.All(link => link.MarketId != targetMarketId) ||
            links.Select(link => link.MarketId).Distinct().Count() != variants.Length ||
            links.Select(link => link.Variant).Distinct().Order().SequenceEqual(variants.Order()) is false)
            throw new DomainException("A football match must own exactly one market for every variant.");
    }
}

public sealed record FootballMatchMarketLockScope(
    Guid TargetMarketId,
    Guid MatchId,
    Guid EventId,
    IReadOnlyList<Market> Markets)
{
    public Market TargetMarket => Markets.Single(market => market.Id == TargetMarketId);
    public IReadOnlyList<Guid> MarketIds => Markets.Select(market => market.Id).Order().ToArray();
}

/// <summary>Resolves the economic-release or football group, otherwise a single market.</summary>
public static class GroupedMarketTransactionLock
{
    public static async Task<IReadOnlyList<Guid>> LoadScopeMarketIdsAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var football = await FootballMatchMarketTransactionLock.TryLoadScopeMarketIdsAsync(
            db, targetMarketId, cancellationToken);
        if (football is not null) return football;
        return await EconomicReleaseMarketTransactionLock.LoadScopeMarketIdsAsync(db, targetMarketId, cancellationToken);
    }

    public static async Task<GroupedMarketLockScope?> AcquireAndLoadAsync(
        PredictionMarketDbContext db,
        Guid targetMarketId,
        CancellationToken cancellationToken)
    {
        var football = await FootballMatchMarketTransactionLock.TryAcquireAndLoadAsync(
            db, targetMarketId, cancellationToken);
        if (football is not null)
            return new GroupedMarketLockScope(targetMarketId, football.MatchId, football.EventId, football.Markets, true);

        var economic = await EconomicReleaseMarketTransactionLock.AcquireAndLoadAsync(
            db, targetMarketId, cancellationToken);
        return economic is null
            ? null
            : new GroupedMarketLockScope(targetMarketId, economic.ReleaseId, economic.EventId, economic.Markets,
                economic.IsEconomicRelease);
    }
}

public sealed record GroupedMarketLockScope(
    Guid TargetMarketId,
    Guid? GroupId,
    Guid EventId,
    IReadOnlyList<Market> Markets,
    bool IsGroup)
{
    public Market TargetMarket => Markets.Single(market => market.Id == TargetMarketId);
    public IReadOnlyList<Guid> MarketIds => Markets.Select(market => market.Id).Order().ToArray();
}
