using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

internal sealed class EfFootballOddsAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    IFootballOddsProvider provider,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfFootballOddsAutomationService> logger) : IFootballOddsAutomationService
{
    private const string SyncAdvisoryLockName = "prediction-market:football-odds-sync:v1";
    private const string MonitorAdvisoryLockName = "prediction-market:football-odds-monitor:v1";
    private const string CategorySlug = "sports";
    private const string CategoryTitle = "Спорт";
    private const int MaximumMonitoredMatchesPerCycle = 40;

    public async Task<FootballOddsSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = FootballOddsSettings.Read(configuration);
        if (!settings.Enabled) return new FootballOddsSyncResult(false, false, false, 0, 0, 0, 0, 0, 0, 0, null);

        var now = clock.GetUtcNow().ToUniversalTime();
        var state = await db.FootballOddsSyncStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == provider.Name, cancellationToken);
        if (state is not null && !state.IsDue(now))
            return new FootballOddsSyncResult(true, false, false, 0, 0, 0, 0, 0, 0, 0, state.LastCreditsRemaining);

        await EnsureLeaguesAsync(settings, now, cancellationToken);
        var leagues = await db.FootballLeagues.AsNoTracking()
            .Where(league => league.IsActive)
            .OrderBy(league => league.SortOrder)
            .ThenBy(league => league.SportKey)
            .ToListAsync(cancellationToken);
        if (leagues.Count == 0)
            return new FootballOddsSyncResult(true, false, false, 0, 0, 0, 0, 0, 0, 0, null);

        // Provider I/O precedes the advisory lock. The events endpoint is free; odds are fetched only for the
        // selected nearest fixtures that still have a free active slot.
        var snapshot = await FetchSyncSnapshotAsync(leagues, settings, now, cancellationToken);
        var lockAcquired = await CycleAdvisoryLock.TryAcquireAsync(db, SyncAdvisoryLockName, cancellationToken);
        if (!lockAcquired)
            return new FootballOddsSyncResult(true, false, false, snapshot.LeaguesFetched, 0, 0, 0, 0, 0, 0,
                snapshot.CreditsRemaining);
        try
        {
            return await PersistSyncSnapshotAsync(snapshot, settings, cancellationToken);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, SyncAdvisoryLockName);
            await CloseCycleConnectionAsync();
        }
    }

    public async Task<FootballOddsMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = FootballOddsSettings.Read(configuration);
        var lockAcquired = await CycleAdvisoryLock.TryAcquireAsync(db, MonitorAdvisoryLockName, cancellationToken);
        if (!lockAcquired)
            return new FootballOddsMonitorResult(settings.Enabled, false, 0, 0, 0, 0, 0, 0, null);

        ClosePassResult close;
        try
        {
            close = await CloseDueMarketsAsync(cancellationToken);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, MonitorAdvisoryLockName);
            await CloseCycleConnectionAsync();
        }

        if (!settings.Enabled)
            return new FootballOddsMonitorResult(false, true, close.Closed, 0, 0, 0, 0, close.Failed, null);

        var observation = await ObserveScoresAsync(settings, cancellationToken);
        var resolution = await ResolveDueMatchesAsync(settings, cancellationToken);
        return new FootballOddsMonitorResult(true, true, close.Closed, observation.Observed, resolution.Resolved,
            resolution.Stalled, resolution.Retried, close.Failed + observation.Failed + resolution.Failed,
            observation.CreditsRemaining);
    }

    private async Task<SyncSnapshot> FetchSyncSnapshotAsync(
        IReadOnlyList<FootballLeague> leagues,
        FootballOddsSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var fixtures = new List<FootballFixtureEntry>();
        int? creditsRemaining = null;
        foreach (var league in leagues)
        {
            var fetched = await provider.FetchEventsAsync(league.SportKey, cancellationToken);
            creditsRemaining = fetched.CreditsRemaining ?? creditsRemaining;
            if (!fetched.IsAvailable)
                return new SyncSnapshot(false, fetched.RetryableError ?? "Football events provider is unavailable.",
                    leagues.Count, fixtures, [], creditsRemaining);
            fixtures.AddRange(fetched.Fixtures!);
        }

        var existingIds = (await db.FootballMatches.AsNoTracking()
                .Where(match => match.Provider == provider.Name)
                .Select(match => new { match.ExternalEventId, match.Status, match.PredictionEventId })
                .ToListAsync(cancellationToken))
            .ToDictionary(match => match.ExternalEventId, StringComparer.OrdinalIgnoreCase);
        var active = existingIds.Count(match => match.Value.Status is FootballMatchStatus.MarketsCreated
            or FootballMatchStatus.AwaitingScore or FootballMatchStatus.Stalled);
        var remaining = Math.Max(0, settings.MaxActiveEvents - active);
        var candidates = FootballMatchPlanner.SelectNearest(
            fixtures.Where(fixture =>
                !existingIds.TryGetValue(fixture.ExternalEventId, out var row) || row.PredictionEventId is null),
            now, remaining);

        IReadOnlyList<FootballOddsQuoteEntry> quotes = [];
        if (candidates.Count > 0)
        {
            foreach (var group in candidates.GroupBy(fixture => fixture.SportKey, StringComparer.OrdinalIgnoreCase))
            {
                var odds = await provider.FetchOddsAsync(group.Key, group.Select(fixture => fixture.ExternalEventId).ToArray(),
                    cancellationToken);
                creditsRemaining = odds.CreditsRemaining ?? creditsRemaining;
                if (!odds.IsAvailable)
                {
                    logger.LogWarning("Football odds fetch failed for {SportKey}: {Error}. Markets will use the fallback split.",
                        group.Key, odds.RetryableError);
                    continue;
                }

                quotes = [.. quotes, .. odds.Quotes!];
            }
        }

        return new SyncSnapshot(true, null, leagues.Count, fixtures, quotes, creditsRemaining);
    }

    private async Task<FootballOddsSyncResult> PersistSyncSnapshotAsync(
        SyncSnapshot snapshot,
        FootballOddsSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var state = await db.FootballOddsSyncStates.SingleOrDefaultAsync(x => x.Provider == provider.Name, cancellationToken)
            ?? FootballOddsSyncState.Create(provider.Name, now);
        if (state.Id == Guid.Empty || !await db.FootballOddsSyncStates.AnyAsync(x => x.Id == state.Id, cancellationToken))
            db.FootballOddsSyncStates.Add(state);
        if (!state.IsDue(now))
            return new FootballOddsSyncResult(true, true, false, snapshot.LeaguesFetched, 0, 0, 0, 0, 0, 0,
                snapshot.CreditsRemaining);

        if (!snapshot.Succeeded)
        {
            state.RecordFailure(snapshot.Error ?? "Football events provider is unavailable.", now, settings.RetryDelay);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Football-odds sync failed and will retry: {Error}", snapshot.Error);
            return new FootballOddsSyncResult(true, true, true, snapshot.LeaguesFetched, 0, 0, 0, 0, 0, 1,
                snapshot.CreditsRemaining);
        }

        var discovered = 0;
        var updated = 0;
        var skipped = 0;
        var created = 0;
        var failed = 0;
        var quotesStored = 0;
        var leagueTitles = await db.FootballLeagues.AsNoTracking()
            .ToDictionaryAsync(league => league.SportKey, StringComparer.OrdinalIgnoreCase, cancellationToken);

        foreach (var fixture in snapshot.Fixtures
                     .OrderBy(item => item.CommenceTime)
                     .ThenBy(item => item.ExternalEventId, StringComparer.Ordinal))
        {
            var leagueTitle = leagueTitles.TryGetValue(fixture.SportKey, out var league)
                ? league.TitleEn
                : fixture.SportTitle;
            var match = await db.FootballMatches.SingleOrDefaultAsync(item =>
                item.Provider == provider.Name && item.ExternalEventId == fixture.ExternalEventId, cancellationToken);
            if (match is null)
            {
                try
                {
                    match = FootballMatch.Create(provider.Name, fixture.ExternalEventId, fixture.SportKey, leagueTitle,
                        fixture.HomeTeam, fixture.AwayTeam, fixture.CommenceTime, now);
                    db.FootballMatches.Add(match);
                    discovered++;
                }
                catch (DomainException exception)
                {
                    skipped++;
                    logger.LogWarning(exception, "Skipped unreadable football fixture {ExternalEventId}", fixture.ExternalEventId);
                    continue;
                }
            }
            else
            {
                match.ApplyFixtureReading(fixture.SportKey, leagueTitle, fixture.HomeTeam, fixture.AwayTeam,
                    fixture.CommenceTime, now);
                updated++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var active = await db.FootballMatches.CountAsync(match =>
            match.Provider == provider.Name &&
            (match.Status == FootballMatchStatus.MarketsCreated ||
             match.Status == FootballMatchStatus.AwaitingScore ||
             match.Status == FootballMatchStatus.Stalled), cancellationToken);
        var remaining = Math.Max(0, settings.MaxActiveEvents - active);
        var eligibleIds = await db.FootballMatches
            .Where(match => match.Provider == provider.Name && match.PredictionEventId == null)
            .OrderBy(match => match.CommenceTime)
            .ThenBy(match => match.ExternalEventId)
            .Select(match => match.Id)
            .ToListAsync(cancellationToken);

        foreach (var matchId in eligibleIds)
        {
            // TryCreateMarketGroupAsync clears the tracker after each attempt. Reload so skip reasons and the
            // sync-state success write land on tracked rows rather than detached instances.
            var match = await db.FootballMatches.SingleAsync(item => item.Id == matchId, cancellationToken);
            if (remaining <= 0)
            {
                match.RecordSkipReason($"Active football events already at the configured cap of {settings.MaxActiveEvents}.", now);
                skipped++;
                continue;
            }

            var window = FootballMatchPlanner.TryPlan(match.CommenceTime, now, settings.BettingCutoff, settings.MinimumLead,
                settings.ObservationDelay);
            if (window is null)
            {
                match.RecordSkipReason("The match starts too soon to open a tradeable market.", now);
                skipped++;
                continue;
            }

            var quotes = snapshot.Quotes
                .Where(quote => string.Equals(quote.ExternalEventId, match.ExternalEventId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            try
            {
                if (await TryCreateMarketGroupAsync(match.Id, quotes, settings, cancellationToken))
                {
                    created++;
                    remaining--;
                    quotesStored += await PersistOddsQuotesAsync(match.Id, match.ExternalEventId, quotes, now, cancellationToken);
                }
                else skipped++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Football market group creation failed for match {MatchId}", match.Id);
            }
        }

        var persistedState = await db.FootballOddsSyncStates.SingleAsync(item => item.Id == state.Id, cancellationToken);
        persistedState.RecordSuccess(now, settings.SyncInterval, snapshot.CreditsRemaining);
        await db.SaveChangesAsync(cancellationToken);
        return new FootballOddsSyncResult(true, true, true, snapshot.LeaguesFetched, discovered, updated, created,
            quotesStored, skipped, failed, snapshot.CreditsRemaining);
    }

    private async Task<int> PersistOddsQuotesAsync(
        Guid matchId,
        string externalEventId,
        IReadOnlyList<FootballOddsQuoteEntry> quotes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var stored = 0;
        foreach (var quote in quotes)
        {
            try
            {
                db.FootballOddsQuotes.Add(FootballOddsQuote.Create(matchId, externalEventId, quote.Bookmaker, "h2h",
                    quote.OutcomeName, quote.Price, quote.LastUpdate, now));
                stored++;
            }
            catch (DomainException)
            {
                // A single malformed bookmaker row must not block the published market.
            }
        }

        if (stored > 0) await db.SaveChangesAsync(cancellationToken);
        return stored;
    }

    private async Task<bool> TryCreateMarketGroupAsync(
        Guid matchId,
        IReadOnlyList<FootballOddsQuoteEntry> quotes,
        FootballOddsSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            if (db.Database.IsRelational())
                await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);

            var match = await LoadMatchForUpdateAsync(matchId, cancellationToken)
                ?? throw new DomainException("Football match was not found.");
            if (match.HasMarkets)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var creationNow = clock.GetUtcNow().ToUniversalTime();
            var window = FootballMatchPlanner.TryPlan(match.CommenceTime, creationNow, settings.BettingCutoff,
                settings.MinimumLead, settings.ObservationDelay);
            if (window is null)
            {
                match.RecordSkipReason("The match starts too soon to open a tradeable market.", creationNow);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var active = await db.FootballMatches.CountAsync(item =>
                item.Provider == provider.Name && item.Id != match.Id &&
                (item.Status == FootballMatchStatus.MarketsCreated ||
                 item.Status == FootballMatchStatus.AwaitingScore ||
                 item.Status == FootballMatchStatus.Stalled), cancellationToken);
            if (active >= settings.MaxActiveEvents)
            {
                match.RecordSkipReason($"Active football events already at the configured cap of {settings.MaxActiveEvents}.",
                    creationNow);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var marketMaker = await LockFirstMarketMakerAsync(cancellationToken)
                ?? throw new DomainException("Seeded system market-maker account is required for football-odds automation.");
            var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == CategorySlug, cancellationToken);
            if (category is null)
            {
                category = Category.Create(CategorySlug, CategoryTitle);
                category.Update(CategoryTitle, 2, true);
                db.Categories.Add(category);
            }

            var eventSlug = FootballMatchPlanner.EventSlug(match.Provider, match.ExternalEventId);
            if (await db.Events.AnyAsync(x => x.Slug == eventSlug, cancellationToken))
            {
                match.RecordSkipReason($"An unattached prediction event already uses the slug {eventSlug}.", creationNow);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                throw new DomainException(
                    $"Football match {match.Id} cannot create markets because event slug {eventSlug} is already taken.");
            }

            var league = await db.FootballLeagues.AsNoTracking()
                .SingleOrDefaultAsync(item => item.SportKey == match.SportKey, cancellationToken);
            var leagueTitle = league?.TitleEn ?? match.LeagueTitle;
            var predictionEvent = PredictionEvent.Create(category.Id, eventSlug,
                FootballMatchCopy.EventTitle(match.HomeTeam, match.AwayTeam, leagueTitle),
                FootballMatchCopy.EventDescription(match.HomeTeam, match.AwayTeam, leagueTitle, match.CommenceTime),
                creationNow);
            predictionEvent.Update(predictionEvent.Title, predictionEvent.Description, null, match.CommenceTime, creationNow);
            predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive,
                FootballMatchPlanner.SeriesKey(match.Provider, match.SportKey), creationNow);
            db.Events.Add(predictionEvent);

            var probabilities = FootballMatchProbabilities.Resolve(match.HomeTeam, match.AwayTeam, quotes);
            foreach (var variant in FootballMatchPlanner.Variants)
            {
                var yesBps = probabilities.ForVariant(variant);
                var market = Market.Create(predictionEvent.Id,
                    FootballMatchPlanner.MarketSlug(match.Provider, match.ExternalEventId, variant),
                    FootballMatchCopy.MarketTitle(variant, match.HomeTeam, match.AwayTeam),
                    FootballMatchCopy.MarketRules(variant, match.HomeTeam, match.AwayTeam, leagueTitle, match.CommenceTime,
                        window.TradingClosesAt, window.ExpectedResolutionAt, probabilities.Source),
                    MarketTemplate.FootballMatch, window.OpensAt, window.ClosesAt, creationNow, window.TradingClosesAt);
                market.ConfigureFootballMatch(match.Provider, match.ExternalEventId, window.ExpectedResolutionAt);
                market.AddOutcome("yes", FootballMatchCopy.OutcomeTitle(true), yesBps, 0);
                market.AddOutcome("no", FootballMatchCopy.OutcomeTitle(false),
                    MarketConstants.ProbabilityBasisPoints - yesBps, 1);
                market.Open(creationNow);
                db.Markets.Add(market);

                var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral,
                    $"Football match collateral {market.Id}", creationNow);
                db.WalletAccounts.Add(collateralWallet);
                db.MarketCollaterals.Add(MarketCollateral.Create(market.Id, collateralWallet.Id));
                db.MarketMakerConfigs.Add(MarketMakerConfig.Create(market.Id, marketMaker.Id, creationNow));
                db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, creationNow));
                db.FootballMatchMarkets.Add(FootballMatchMarket.Create(match.Id, market.Id, variant, creationNow));
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.created", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    AutomationKey = FootballMatchPlanner.AutomationKey(match.Provider, match.ExternalEventId),
                    Variant = variant.ToString(),
                    match.HomeTeam,
                    match.AwayTeam,
                    match.SportKey,
                    Kickoff = match.CommenceTime,
                    TradingClosesAt = window.TradingClosesAt,
                    ExpectedResolutionAt = window.ExpectedResolutionAt,
                    Status = market.Status.ToString()
                }), creationNow));
            }

            match.AttachMarketGroup(predictionEvent.Id, probabilities.Source, creationNow);
            match.ClearRetry(creationNow);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return true;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private sealed record ClosePassResult(int Closed, int Failed);

    private async Task<ClosePassResult> CloseDueMarketsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.FootballMatches.AsNoTracking()
            .Where(match => db.FootballMatchMarkets.Any(link => link.MatchId == match.Id &&
                db.Markets.Any(market => market.Id == link.MarketId &&
                    market.Template == MarketTemplate.FootballMatch && market.ClosesAt <= now &&
                    (market.Status == MarketStatus.Open || market.Status == MarketStatus.Suspended ||
                     market.Status == MarketStatus.Closing))))
            .OrderBy(match => match.CommenceTime)
            .ThenBy(match => match.Id)
            .Select(match => match.Id)
            .Take(MaximumMonitoredMatchesPerCycle)
            .ToListAsync(cancellationToken);
        if (due.Count == 0) return new ClosePassResult(0, 0);

        var closed = 0;
        var failed = 0;
        foreach (var matchId in due)
        {
            try
            {
                closed += await CloseMarketGroupAsync(matchId, now, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception,
                    "Football-odds staged close failed for match {MatchId}; all eligible variants remain Closing and will retry",
                    matchId);
            }
        }

        return new ClosePassResult(closed, failed);
    }

    private async Task<int> CloseMarketGroupAsync(Guid matchId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var marketIds = await db.FootballMatchMarkets.AsNoTracking()
            .Where(link => link.MatchId == matchId)
            .OrderBy(link => link.MarketId)
            .Select(link => link.MarketId)
            .ToListAsync(cancellationToken);
        if (marketIds.Count != FootballMatchPlanner.Variants.Count)
            throw new DomainException("A football match must own exactly one market per variant before closing.");

        await using (var transition = db.Database.IsRelational()
                         ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                         : null)
        {
            try
            {
                var markets = await LockMarketGroupAsync(marketIds, cancellationToken);
                if (markets.Any(market => market.Template != MarketTemplate.FootballMatch || now < market.ClosesAt))
                    throw new DomainException("Every football-match variant must be due before its group can close.");
                if (markets.Any(market => market.Status is not
                        (MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing or MarketStatus.Closed)))
                    throw new DomainException(
                        $"A football-match group cannot close from statuses: {string.Join(", ", markets.Select(market => market.Status))}.");
                if (markets.All(market => market.Status == MarketStatus.Closed))
                {
                    if (transition is not null) await transition.CommitAsync(cancellationToken);
                    return 0;
                }

                foreach (var market in markets.Where(market => market.Status is MarketStatus.Open or MarketStatus.Suspended))
                    market.BeginClosing(now);
                await db.SaveChangesAsync(cancellationToken);
                if (transition is not null) await transition.CommitAsync(cancellationToken);
            }
            catch
            {
                if (transition is not null) await transition.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                throw;
            }
        }

        db.ChangeTracker.Clear();
        var orders = await db.Orders.AsNoTracking()
            .Where(order => marketIds.Contains(order.MarketId) &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
            .OrderBy(order => order.MarketId)
            .ThenBy(order => order.BookSequence)
            .ThenBy(order => order.Id)
            .Select(order => new { order.Id, order.AccountId })
            .ToListAsync(cancellationToken);
        foreach (var order in orders) await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);

        db.ChangeTracker.Clear();
        await using var closeTransaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var markets = await LockMarketGroupAsync(marketIds, cancellationToken);
            if (markets.Any(market => market.Status is not (MarketStatus.Closing or MarketStatus.Closed)))
                throw new DomainException(
                    $"Every football-match variant must be Closing before completion; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.");
            if (await db.Orders.AsNoTracking().AnyAsync(order => marketIds.Contains(order.MarketId) &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled), cancellationToken))
                throw new DomainException("Active orders remain after football-match group expiration.");

            var completing = markets.Where(market => market.Status == MarketStatus.Closing).ToList();
            foreach (var market in completing)
            {
                market.CompleteClosing(now);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                    RealtimePayloadJson.Serialize(new
                    {
                        MarketId = market.Id, Status = market.Status.ToString(), Action = "close", Automated = true
                    }), now));
            }

            var match = await db.FootballMatches.SingleAsync(item => item.Id == matchId, cancellationToken);
            match.MarkAwaitingScore(now);
            await db.SaveChangesAsync(cancellationToken);
            if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return completing.Count;
        }
        catch
        {
            if (closeTransaction is not null) await closeTransaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<List<Market>> LockMarketGroupAsync(IReadOnlyList<Guid> marketIds, CancellationToken cancellationToken)
    {
        var markets = new List<Market>(marketIds.Count);
        foreach (var marketId in marketIds)
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            markets.Add(await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                ?? throw new DomainException("A football-match market was not found."));
        }

        return markets;
    }

    private sealed record ObservationPassResult(int Observed, int Failed, int? CreditsRemaining);

    private async Task<ObservationPassResult> ObserveScoresAsync(FootballOddsSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.FootballMatches.AsNoTracking()
            .Where(match => match.Provider == provider.Name &&
                match.PredictionEventId != null &&
                match.Status != FootballMatchStatus.Resolved &&
                match.HomeScore == null &&
                (!match.NextAttemptAt.HasValue || match.NextAttemptAt <= now) &&
                db.FootballMatchMarkets.Any(link => link.MatchId == match.Id &&
                    db.Markets.Any(market => market.Id == link.MarketId &&
                        market.ExpectedResolutionAt != null &&
                        market.ExpectedResolutionAt <= now)))
            .OrderBy(match => match.LastAttemptAt ?? match.CommenceTime)
            .ThenBy(match => match.CommenceTime)
            .ThenBy(match => match.Id)
            .Take(MaximumMonitoredMatchesPerCycle)
            .ToListAsync(cancellationToken);
        if (due.Count == 0) return new ObservationPassResult(0, 0, null);

        var observed = 0;
        var failed = 0;
        int? creditsRemaining = null;
        foreach (var group in due.GroupBy(match => match.SportKey, StringComparer.OrdinalIgnoreCase))
        {
            var daysFrom = group.Max(match => FootballMatchPlanner.ScoreDaysFrom(match.CommenceTime, now));
            var fetch = await provider.FetchConfirmedScoresAsync(group.Key,
                group.Select(match => match.ExternalEventId).ToArray(), daysFrom, cancellationToken);
            creditsRemaining = fetch.CreditsRemaining ?? creditsRemaining;
            if (!fetch.IsAvailable)
            {
                foreach (var match in group)
                {
                    try
                    {
                        await ScheduleMatchRetryAsync(match.Id, fetch.RetryableError ?? "Football scores are unavailable.",
                            settings.RetryDelay, cancellationToken);
                        failed++;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        db.ChangeTracker.Clear();
                        logger.LogError(exception, "Football score retry scheduling failed for match {MatchId}", match.Id);
                    }
                }

                continue;
            }

            var byId = fetch.Scores!.ToDictionary(score => score.ExternalEventId, StringComparer.OrdinalIgnoreCase);
            foreach (var match in group)
            {
                if (!byId.TryGetValue(match.ExternalEventId, out var score) || !score.Completed ||
                    score.HomeScore is null || score.AwayScore is null)
                {
                    try
                    {
                        await ScheduleMatchRetryAsync(match.Id, "The match result is not yet available from both confirmations.",
                            settings.RetryDelay, cancellationToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        db.ChangeTracker.Clear();
                        logger.LogError(exception, "Football score wait scheduling failed for match {MatchId}", match.Id);
                    }

                    continue;
                }

                if (!string.Equals(score.HomeTeam, match.HomeTeam, StringComparison.Ordinal) ||
                    !string.Equals(score.AwayTeam, match.AwayTeam, StringComparison.Ordinal) ||
                    !string.Equals(score.SportKey, match.SportKey, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await ScheduleMatchRetryAsync(match.Id,
                            "Score identity does not match the frozen home team, away team or sport key.",
                            settings.RetryDelay, cancellationToken);
                        failed++;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        db.ChangeTracker.Clear();
                        logger.LogError(exception, "Football identity-mismatch retry failed for match {MatchId}", match.Id);
                    }

                    continue;
                }

                try
                {
                    if (await PersistObservedScoreAsync(match.Id, score.HomeScore.Value, score.AwayScore.Value,
                            fetch.SourceUrl, fetch.VerificationSourceUrl, cancellationToken))
                        observed++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    db.ChangeTracker.Clear();
                    logger.LogError(exception, "Football score persistence failed for match {MatchId}", match.Id);
                }
            }
        }

        return new ObservationPassResult(observed, failed, creditsRemaining);
    }

    private sealed record ResolutionPassResult(int Resolved, int Stalled, int Retried, int Failed);

    private async Task<ResolutionPassResult> ResolveDueMatchesAsync(FootballOddsSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.FootballMatches.AsNoTracking()
            .Where(match => match.Provider == provider.Name &&
                match.PredictionEventId != null &&
                match.Status != FootballMatchStatus.Resolved &&
                match.HomeScore != null &&
                match.AwayScore != null &&
                (!match.NextAttemptAt.HasValue || match.NextAttemptAt <= now))
            .OrderBy(match => match.ScoreObservedAt ?? match.CommenceTime)
            .ThenBy(match => match.Id)
            .Select(match => match.Id)
            .Take(MaximumMonitoredMatchesPerCycle)
            .ToListAsync(cancellationToken);

        var adminId = await db.Users.AsNoTracking().Where(x => x.Role == UserRole.Admin && !x.IsBlocked)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        var resolved = 0;
        var stalled = 0;
        var retried = 0;
        var failed = 0;
        foreach (var matchId in due)
        {
            try
            {
                if (!adminId.HasValue)
                {
                    await ScheduleMatchRetryAsync(matchId, "A seeded active administrator is required to resolve football matches.",
                        settings.RetryDelay, cancellationToken);
                    retried++;
                    continue;
                }

                var outcome = await PersistResolutionAsync(matchId, adminId.Value, settings, cancellationToken);
                if (outcome == ResolutionOutcome.Created) resolved++;
                else if (outcome == ResolutionOutcome.Retry) retried++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Football-odds resolution failed for match {MatchId}", matchId);
            }
        }

        var stallBefore = now - settings.StallAfter;
        var stallCandidates = await db.FootballMatches.AsNoTracking()
            .Where(match => match.Provider == provider.Name &&
                match.PredictionEventId != null &&
                match.Status != FootballMatchStatus.Resolved &&
                match.Status != FootballMatchStatus.Stalled &&
                match.CommenceTime <= stallBefore)
            .OrderBy(match => match.CommenceTime)
            .ThenBy(match => match.Id)
            .Select(match => match.Id)
            .ToListAsync(cancellationToken);
        foreach (var matchId in stallCandidates)
        {
            try
            {
                if (await PersistStalledAsync(matchId, stallBefore, settings.StallAfter, cancellationToken))
                    stalled++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Football stall persistence failed for match {MatchId}", matchId);
            }
        }

        return new ResolutionPassResult(resolved, stalled, retried, failed);
    }

    private enum ResolutionOutcome { Created, Retry }

    private async Task<ResolutionOutcome> PersistResolutionAsync(
        Guid matchId,
        Guid adminId,
        FootballOddsSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            var match = await LoadMatchForUpdateAsync(matchId, cancellationToken)
                ?? throw new DomainException("Football match was not found.");
            if (match.Status == FootballMatchStatus.Resolved)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Created;
            }

            if (match.NextAttemptAt.HasValue && match.NextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (!await db.Users.AnyAsync(x => x.Id == adminId && x.Role == UserRole.Admin && !x.IsBlocked, cancellationToken))
            {
                match.ScheduleRetry("The configured automation actor is no longer an active administrator.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (match.HomeScore is not { } homeScore || match.AwayScore is not { } awayScore)
            {
                match.ScheduleRetry("A football match cannot resolve without both confirmed scores.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            var links = await db.FootballMatchMarkets.Where(x => x.MatchId == match.Id)
                .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
            if (links.Count != FootballMatchPlanner.Variants.Count)
                throw new DomainException("A football match must own exactly one market per variant before resolution.");

            var markets = new List<Market>(links.Count);
            foreach (var link in links)
            {
                await MarketTransactionLock.AcquireAsync(db, link.MarketId, cancellationToken);
                markets.Add(await MarketTransactionLock.LoadMarketAsync(db, link.MarketId, cancellationToken)
                    ?? throw new DomainException("A football-match market was not found."));
            }

            if (markets.Any(market => now < (market.ExpectedResolutionAt ?? market.ClosesAt)))
            {
                match.ScheduleRetry("Resolution was attempted before the observation boundary.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (markets.Any(market => market.Status != MarketStatus.Closed))
            {
                match.ScheduleRetry(
                    $"All variant markets must be closed before resolution; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId),
                    cancellationToken))
            {
                match.ScheduleRetry("An existing resolution for a variant market requires administrator review.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            var winner = FootballMatchResolver.Decide(homeScore, awayScore);
            var method = ValidateResolutionProviderIdentity(markets[0].SourceProvider, provider.Name);
            var evidenceJson = JsonSerializer.Serialize(new
            {
                Provider = match.Provider,
                match.ExternalEventId,
                match.SportKey,
                match.LeagueTitle,
                match.HomeTeam,
                match.AwayTeam,
                match.CommenceTime,
                HomeScore = homeScore,
                AwayScore = awayScore,
                Winner = winner.ToString(),
                PrimarySourceUrl = match.SourceUrl,
                VerificationSourceUrl = match.VerificationSourceUrl,
                Confirmations = 2,
                RetrievedAt = match.ScoreObservedAt,
                ResolvedAt = now,
                AutomationKey = FootballMatchPlanner.AutomationKey(match.Provider, match.ExternalEventId)
            });

            foreach (var link in links)
            {
                var market = markets.Single(candidate => candidate.Id == link.MarketId);
                var outcomes = await db.Outcomes.Where(x => x.MarketId == market.Id).OrderBy(x => x.SortOrder)
                    .ToListAsync(cancellationToken);
                if (outcomes.Count != 2 || outcomes.All(x => x.Slug != "yes") || outcomes.All(x => x.Slug != "no"))
                    throw new DomainException("A football-match market must expose exactly the yes and no outcomes.");
                var winningOutcome = link.Variant == winner
                    ? outcomes.Single(x => x.Slug == "yes")
                    : outcomes.Single(x => x.Slug == "no");
                var resolution = MarketResolution.Propose(market.Id, method, winningOutcome.Id, adminId, evidenceJson,
                    match.SourceUrl, now);
                foreach (var outcome in outcomes)
                    resolution.AddPayout(outcome.Id, outcome.Id == winningOutcome.Id ? MarketConstants.PayoutAtoms : 0);
                resolution.Confirm(now);
                db.MarketResolutions.Add(resolution);
                market.BeginResolving(now);
                link.MarkResolved(resolution.Id, now);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
                    RealtimePayloadJson.Serialize(new
                    {
                        MarketId = market.Id,
                        ResolutionId = resolution.Id,
                        Automated = true,
                        Variant = link.Variant.ToString(),
                        Winner = winner.ToString(),
                        HomeScore = homeScore,
                        AwayScore = awayScore,
                        WinningOutcomeSlug = winningOutcome.Slug,
                        Status = market.Status.ToString()
                    }), now));
            }

            match.MarkResolved(winner, evidenceJson, now);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return ResolutionOutcome.Created;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    internal static ResolutionMethod ValidateResolutionProviderIdentity(string? marketSourceProvider, string configuredProvider)
    {
        var marketIdentity = marketSourceProvider?.Trim().ToLowerInvariant();
        var configuredIdentity = configuredProvider?.Trim().ToLowerInvariant();
        if (marketIdentity is not ("oddsapi" or "mock") ||
            !string.Equals(marketIdentity, configuredIdentity, StringComparison.Ordinal))
        {
            throw new DomainException(
                "Football-odds provider identity must exactly match the market source; mock data is valid only for an explicitly mock market.");
        }

        return marketIdentity == "oddsapi" ? ResolutionMethod.OddsApiScores : ResolutionMethod.MockOddsApiScores;
    }

    private async Task<bool> PersistObservedScoreAsync(
        Guid matchId,
        int homeScore,
        int awayScore,
        string? sourceUrl,
        string? verificationSourceUrl,
        CancellationToken cancellationToken)
    {
        return await InShortTransactionAsync(async () =>
        {
            var tracked = await LoadMatchForUpdateAsync(matchId, cancellationToken);
            if (tracked is null || tracked.Status == FootballMatchStatus.Resolved || tracked.HomeScore is not null)
                return false;
            var now = clock.GetUtcNow().ToUniversalTime();
            tracked.RecordScore(homeScore, awayScore, sourceUrl, verificationSourceUrl, now);
            tracked.ClearRetry(now);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    private async Task<bool> PersistStalledAsync(
        Guid matchId,
        DateTimeOffset stallBefore,
        TimeSpan stallAfter,
        CancellationToken cancellationToken)
    {
        return await InShortTransactionAsync(async () =>
        {
            var match = await LoadMatchForUpdateAsync(matchId, cancellationToken);
            if (match is null ||
                match.PredictionEventId is null ||
                match.Status is FootballMatchStatus.Resolved or FootballMatchStatus.Stalled ||
                match.CommenceTime > stallBefore)
                return false;
            var now = clock.GetUtcNow().ToUniversalTime();
            match.MarkStalled(now);
            if (match.Status != FootballMatchStatus.Stalled) return false;
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                "Football match {MatchId} is stalled after {StallAfter}; it is not voided and will keep retrying",
                match.Id, stallAfter);
            return true;
        }, cancellationToken);
    }

    private async Task ScheduleMatchRetryAsync(Guid matchId, string error, TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        await InShortTransactionAsync(async () =>
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            var match = await LoadMatchForUpdateAsync(matchId, cancellationToken);
            if (match is null || match.Status == FootballMatchStatus.Resolved) return false;
            match.ScheduleRetry(error, now.Add(retryDelay), now);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    private async Task<T> InShortTransactionAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var result = await action();
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return result;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task EnsureLeaguesAsync(FootballOddsSettings settings, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await db.FootballLeagues.ToDictionaryAsync(league => league.SportKey, StringComparer.OrdinalIgnoreCase,
            cancellationToken);
        foreach (var definition in settings.Leagues)
        {
            if (existing.TryGetValue(definition.SportKey, out var league))
            {
                league.Update(definition.TitleEn, definition.TitleRu, definition.SortOrder, true, now);
                continue;
            }

            db.FootballLeagues.Add(FootballLeague.Create(definition.SportKey, definition.TitleEn, definition.TitleRu,
                definition.SortOrder, now));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private Task<FootballMatch?> LoadMatchForUpdateAsync(Guid matchId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.FootballMatches.FromSqlInterpolated($"SELECT * FROM football_matches WHERE \"Id\" = {matchId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.FootballMatches.SingleOrDefaultAsync(x => x.Id == matchId, cancellationToken);

    private async Task CloseCycleConnectionAsync()
    {
        if (db.Database.IsRelational()) await db.Database.CloseConnectionAsync();
    }

    private async Task<WalletAccount?> LockFirstMarketMakerAsync(CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return (await db.WalletAccounts.FromSqlRaw(
                    "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'SystemMarketMaker' ORDER BY \"CreatedAt\", \"Id\" LIMIT 1 FOR UPDATE")
                .ToListAsync(cancellationToken)).SingleOrDefault();
        return await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);
    }

    private sealed record SyncSnapshot(
        bool Succeeded,
        string? Error,
        int LeaguesFetched,
        IReadOnlyList<FootballFixtureEntry> Fixtures,
        IReadOnlyList<FootballOddsQuoteEntry> Quotes,
        int? CreditsRemaining);
}

internal sealed record FootballOddsSettings(
    bool Enabled,
    TimeSpan SyncInterval,
    TimeSpan BettingCutoff,
    TimeSpan MinimumLead,
    TimeSpan ObservationDelay,
    TimeSpan StallAfter,
    TimeSpan RetryDelay,
    int MaxActiveEvents,
    int MonthlyCreditLimit,
    IReadOnlyList<FootballLeagueDefinition> Leagues)
{
    public static FootballOddsSettings Read(IConfiguration configuration)
    {
        var enabled = configuration.GetValue("FootballOdds:Enabled", false);
        var syncInterval = TimeSpan.FromHours(Math.Clamp(configuration.GetValue("FootballOdds:SyncIntervalHours", 6), 1, 168));
        var bettingCutoff = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("FootballOdds:BettingCutoffMinutes", 5), 1, 120));
        var minimumLead = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("FootballOdds:MinimumLeadMinutes", 15), 1, 10_080));
        var observationDelay = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("FootballOdds:ObservationDelayMinutes", 120), 30, 1_440));
        var stallAfter = TimeSpan.FromHours(Math.Clamp(configuration.GetValue("FootballOdds:StallAfterHours", 24), 2, 168));
        var retryDelay = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("FootballOdds:RetryMinutes", 30), 1, 1_440));
        var maxActive = Math.Clamp(configuration.GetValue("FootballOdds:MaxActiveEvents", FootballMatchPlanner.DefaultMaxActiveEvents), 1, 100);
        var monthlyLimit = Math.Clamp(configuration.GetValue("FootballOdds:MonthlyCreditLimit", 500), 1, 10_000);
        var leagues = ReadLeagues(configuration);
        return new FootballOddsSettings(enabled, syncInterval, bettingCutoff, minimumLead, observationDelay, stallAfter,
            retryDelay, maxActive, monthlyLimit, leagues);
    }

    private static IReadOnlyList<FootballLeagueDefinition> ReadLeagues(IConfiguration configuration)
    {
        var configured = new List<FootballLeagueDefinition>();
        var section = configuration.GetSection("FootballOdds:Leagues");
        foreach (var child in section.GetChildren().OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var sportKey = child["SportKey"]?.Trim();
            if (string.IsNullOrEmpty(sportKey)) continue;
            var titleEn = child["TitleEn"]?.Trim();
            var titleRu = child["TitleRu"]?.Trim();
            if (string.IsNullOrEmpty(titleEn) || string.IsNullOrEmpty(titleRu))
                throw new InvalidOperationException("FootballOdds:Leagues entries require SportKey, TitleEn and TitleRu.");
            var sortOrder = child.GetValue("SortOrder", 100 + configured.Count);
            configured.Add(new FootballLeagueDefinition(sportKey, titleEn, titleRu, sortOrder));
        }

        return configured.Count == 0 ? FootballLeagueCatalog.Defaults : configured;
    }
}
