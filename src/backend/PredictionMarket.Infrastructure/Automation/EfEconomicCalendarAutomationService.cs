using PredictionMarket.Infrastructure.Administration;
using System.Data;
using System.Globalization;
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

internal sealed class EfEconomicCalendarAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    IEconomicCalendarProvider calendar,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfEconomicCalendarAutomationService> logger) : IEconomicCalendarAutomationService
{
    private const string SyncAdvisoryLockName = "prediction-market:economic-calendar-sync:v1";
    private const string MonitorAdvisoryLockName = "prediction-market:economic-calendar-monitor:v1";
    private const string CategorySlug = "economy";
    private const string CategoryTitle = "Экономика";
    private const int MaximumMonitoredReleasesPerCycle = 100;

    public async Task<EconomicCalendarSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = EconomicCalendarSettings.Read(configuration);
        if (!settings.Enabled) return new EconomicCalendarSyncResult(false, false, false, 0, 0, 0, 0, 0, 0);

        var startedAt = clock.GetUtcNow().ToUniversalTime();
        var epoch = EconomicCalendarSyncSchedule.CurrentEpoch(startedAt);
        var state = await db.EconomicCalendarSyncStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == calendar.Name, cancellationToken);
        var result = new EconomicCalendarSyncResult(true, false, false, 0, 0, 0, 0, 0, 0);
        if (state is not null && !ShouldRunSync(state, epoch, startedAt, settings.RetryDelay)) return result;
        var start = state?.ScanEpoch == epoch && state.ScanStartedOn is { } saved
            ? saved : EconomicCalendarClock.ToProviderDate(startedAt);
        var dates = EconomicCalendarSyncSchedule.HorizonDates(start, settings.SyncHorizonDays);
        foreach (var date in dates)
        {
            if (state?.ScanEpoch == epoch && state.ScannedDates?.Contains(date) == true) continue;
            EconomicCalendarFetchResult fetch;
            try { fetch = await calendar.FetchDayAsync(date, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                fetch = EconomicCalendarFetchResult.Retryable($"{calendar.Name} failed for {date:yyyy-MM-dd}: {exception.Message}");
            }
            if (!await CycleAdvisoryLock.TryAcquireAsync(db, SyncAdvisoryLockName, cancellationToken))
            {
                await CloseCycleConnectionAsync();
                return result;
            }
            try
            {
                var now = clock.GetUtcNow().ToUniversalTime();
                if (EconomicCalendarSyncSchedule.CurrentEpoch(now) != epoch) return result;
                state = await LoadSyncStateAsync(now, cancellationToken);
                if (!result.SyncRan && !ShouldRunSync(state, epoch, now, settings.RetryDelay)) return result;
                if (state.IsEpochComplete(epoch) || (state.ScanEpoch == epoch && state.ScanStartedOn != start)) return result;
                if (state.ScanEpoch == epoch && state.ScannedDates?.Contains(date) == true) continue;

                var day = await PersistDayAsync(settings, date, fetch, cancellationToken);
                state = await db.EconomicCalendarSyncStates.SingleAsync(x => x.Provider == calendar.Name, cancellationToken);
                var error = day.Error;
                if (error is null)
                {
                    state.RecordDay(epoch, start, date, fetch.Entries!.Count > 0);
                    if (dates.All(state.ScannedDates!.Contains))
                    {
                        if (dates.Any(state.ReadableDates!.Contains)) state.RecordSuccess(epoch, now);
                        else
                        {
                            state.ClearScan();
                            error = $"calendar horizon {dates[0]:yyyy-MM-dd}..{dates[^1]:yyyy-MM-dd} returned zero readable rows";
                        }
                    }
                }
                if (error is not null && result.Failed == 0) state.RecordFailure(error, now);
                await db.SaveChangesAsync(cancellationToken);
                result = new(true, true, true, result.DaysFetched + (fetch.IsAvailable ? 1 : 0),
                    result.ReleasesDiscovered + day.Releases.Discovered, result.ReleasesUpdated + day.Releases.Updated,
                    result.MarketGroupsCreated + day.Created, result.Skipped + day.Releases.Skipped,
                    result.Failed + day.Failures + (day.Error is null && error is not null ? 1 : 0));
                db.ChangeTracker.Clear();
            }
            finally
            {
                await CycleAdvisoryLock.ReleaseAsync(db, SyncAdvisoryLockName);
                await CloseCycleConnectionAsync();
            }
        }
        return result;
    }

    public async Task<EconomicCalendarMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default)
    {
        // The provider-facing settings are intentionally parsed only after the provider-free close pass. A malformed
        // disabled configuration must not strand existing exposure in Open/Closing.
        var enabled = configuration.GetValue("EconomicCalendar:Enabled", false);
        if (!await CycleAdvisoryLock.TryAcquireAsync(db, MonitorAdvisoryLockName, cancellationToken))
        {
            await CloseCycleConnectionAsync();
            return new EconomicCalendarMonitorResult(enabled, false, 0, 0, 0, 0, 0, 0);
        }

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

        // Disabling discovery/observation/resolution must never strand existing exposure. The calendar monitor
        // retains ownership of the group-aware close pass, but performs no provider I/O while disabled.
        if (!enabled)
            return new EconomicCalendarMonitorResult(false, true, close.Closed, 0, 0, 0, 0, close.Failed);

        // The cycle coordinator is intentionally released before any provider call. Overlapping workers can observe
        // the same day, while per-release and per-market transaction locks make every persisted effect idempotent.
        var settings = EconomicCalendarSettings.Read(configuration);
        var observation = await ObserveActualValuesAsync(settings, cancellationToken);
        var resolved = await ResolveDueReleasesAsync(settings, cancellationToken);
        return new EconomicCalendarMonitorResult(true, true, close.Closed, observation.Observed, resolved.Resolved,
            observation.Stalled, observation.Retried + resolved.Retried,
            close.Failed + observation.Failed + resolved.Failed);
    }

    // ---------------------------------------------------------------- synchronisation

    private sealed record DayResult(PersistOutcome Releases, int Created, int Failures, string? Error);

    private static bool ShouldRunSync(
        EconomicCalendarSyncState state, DateTimeOffset epoch, DateTimeOffset now, TimeSpan retryDelay) =>
        !state.IsEpochComplete(epoch) &&
        !(state.LastRunAt is { } lastRunAt && state.Attempts > 0 && now < lastRunAt.Add(retryDelay));

    private async Task<DayResult> PersistDayAsync(EconomicCalendarSettings settings, DateOnly date,
        EconomicCalendarFetchResult fetch, CancellationToken cancellationToken)
    {
        if (!fetch.IsAvailable)
            return new(new(0, 0, 0, []), 0, 1, fetch.RetryableError ?? $"calendar day {date:yyyy-MM-dd} is unavailable");
        if (fetch.UnreadableRows > 0)
            logger.LogWarning("Calendar day {Date} returned {Count} unreadable row(s)", date, fetch.UnreadableRows);
        var eligible = fetch.Entries!.Where(entry => EconomicCalendarFilter.IsHighImpact(entry.Impact)
                                               && EconomicCalendarFilter.IsEnglishEventName(entry.EventName)
                                               && EconomicCalendarFilter.TryMapCurrency(entry.Currency, out _))
            .GroupBy(entry => entry.ExternalId, StringComparer.Ordinal)
            .Select(group => group.First()).OrderBy(entry => entry.PublishTime).ToList();
        var releases = await PersistReleasesAsync(eligible, settings, cancellationToken);
        var created = 0;
        var failed = 0;
        string? error = null;
        foreach (var releaseId in releases.CreatableReleaseIds)
        {
            try
            {
                if (await TryCreateMarketGroupAsync(releaseId, settings, cancellationToken)) created++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                error ??= $"market creation failed for release {releaseId}: {exception.Message}";
                logger.LogError(exception, "Economic-calendar market creation failed for release {ReleaseId}", releaseId);
            }
        }
        db.ChangeTracker.Clear();
        return new(releases, created, failed, error);
    }

    private async Task<EconomicCalendarSyncState> LoadSyncStateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var state = await db.EconomicCalendarSyncStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == calendar.Name, cancellationToken);
        if (state is not null) return state;

        var created = EconomicCalendarSyncState.Create(calendar.Name, now);
        db.EconomicCalendarSyncStates.Add(created);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return await db.EconomicCalendarSyncStates.AsNoTracking()
                .SingleAsync(x => x.Provider == calendar.Name, cancellationToken);
        }

        db.ChangeTracker.Clear();
        return created;
    }

    private sealed record PersistOutcome(int Discovered, int Updated, int Skipped, IReadOnlyList<Guid> CreatableReleaseIds);

    private async Task<PersistOutcome> PersistReleasesAsync(
        IReadOnlyList<EconomicCalendarEntry> entries,
        EconomicCalendarSettings settings,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0) return new PersistOutcome(0, 0, 0, []);
        db.ChangeTracker.Clear();
        var externalIds = entries.Select(entry => entry.ExternalId).ToArray();
        var existing = await db.EconomicReleases
            .Where(x => x.Provider == calendar.Name && externalIds.Contains(x.ExternalId))
            .ToDictionaryAsync(x => x.ExternalId, StringComparer.Ordinal, cancellationToken);

        var now = clock.GetUtcNow().ToUniversalTime();
        var discovered = 0;
        var updated = 0;
        var skipped = 0;
        var creatable = new List<Guid>();
        foreach (var entry in entries)
        {
            if (!EconomicCalendarFilter.TryMapCurrency(entry.Currency, out var country)) continue;

            // Everything the domain can refuse for one entry is contained here. A single unusable reading must not
            // cost the whole weekly sync the releases that came with it.
            try
            {
                var eventType = EconomicReleaseClassifier.Classify(entry.EventName);
                var hasForecast = EconomicValueParser.TryParse(entry.ForecastRaw, out var forecast);
                var hasPrevious = EconomicValueParser.TryParse(entry.PreviousRaw, out var previous);

                if (!existing.TryGetValue(entry.ExternalId, out var release))
                {
                    release = EconomicRelease.Create(calendar.Name, entry.ExternalId, entry.EventName, country,
                        entry.Currency, eventType, entry.PublishTime, now);
                    db.EconomicReleases.Add(release);
                    existing[entry.ExternalId] = release;
                    discovered++;
                }
                else
                {
                    updated++;
                }

                release.ApplyCalendarReading(entry.EventName, eventType, entry.PublishTime,
                    entry.ForecastRaw, hasForecast ? forecast : null, entry.PreviousRaw, hasPrevious ? previous : null, now);

                if (release.HasMarkets) continue;
                var skipReason = DescribeIneligibility(entry, hasForecast, hasPrevious, settings, now);
                release.RecordSkipReason(skipReason, now);
                if (skipReason is null) creatable.Add(release.Id);
                else skipped++;
            }
            catch (DomainException exception)
            {
                skipped++;
                logger.LogWarning("Calendar entry {ExternalId} was rejected and stored no usable release: {Reason}",
                    entry.ExternalId, exception.Message);
                // A partially mutated tracked entity must not reach SaveChanges alongside the healthy ones.
                if (existing.TryGetValue(entry.ExternalId, out var rejected))
                {
                    db.Entry(rejected).State = EntityState.Detached;
                    existing.Remove(entry.ExternalId);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return new PersistOutcome(discovered, updated, skipped, creatable);
    }

    /// <summary>Returns null when the release qualifies for markets, otherwise the recorded reason it does not.</summary>
    private static string? DescribeIneligibility(
        EconomicCalendarEntry entry,
        bool hasForecast,
        bool hasPrevious,
        EconomicCalendarSettings settings,
        DateTimeOffset now)
    {
        if (!hasForecast && !hasPrevious) return "Forecast and previous values are missing or not numeric.";
        if (!hasForecast) return "Forecast value is missing or not numeric.";
        if (!hasPrevious) return "Previous value is missing or not numeric.";
        return EconomicReleasePlanner.TryPlan(entry.PublishTime, now, settings.BettingCutoff, settings.MinimumLead) is null
            ? "The release publishes too soon to open a tradeable market."
            : null;
    }

    private async Task<bool> TryCreateMarketGroupAsync(Guid releaseId, EconomicCalendarSettings settings, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            var release = await LoadReleaseForUpdateAsync(releaseId, cancellationToken);
            if (release is null || release.HasMarkets || release.Status != EconomicReleaseStatus.Discovered)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var forecast = release.ForecastValueNum;
            var previous = release.PreviousValueNum;
            if (forecast is null || previous is null || release.ForecastValueRaw is null || release.PreviousValueRaw is null)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            // The clock is re-read inside the transaction so a slow provider read cannot create a market whose
            // betting window has already effectively closed.
            var creationNow = clock.GetUtcNow().ToUniversalTime();
            var window = EconomicReleasePlanner.TryPlan(release.PublishTime, creationNow, settings.BettingCutoff, settings.MinimumLead);
            if (window is null)
            {
                release.RecordSkipReason("The release publishes too soon to open a tradeable market.", creationNow);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var marketMaker = await LockFirstMarketMakerAsync(cancellationToken)
                ?? throw new DomainException("Seeded system market-maker account is required for economic-calendar automation.");
            var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == CategorySlug, cancellationToken);
            if (category is null)
            {
                category = Category.Create(CategorySlug, CategoryTitle);
                category.Update(CategoryTitle, 1, true);
                db.Categories.Add(category);
            }

            var eventSlug = EconomicReleasePlanner.EventSlug(release.Provider, release.ExternalId);
            if (await db.Events.AnyAsync(x => x.Slug == eventSlug, cancellationToken))
            {
                // An event with this identity exists but is not attached to the release. That needs an operator, so
                // the reason is recorded and the caller reports a failure rather than completing the weekly epoch.
                release.RecordSkipReason($"An unattached prediction event already uses the slug {eventSlug}.", creationNow);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                throw new DomainException(
                    $"Economic-calendar release {release.Id} cannot create markets because event slug {eventSlug} is already taken.");
            }

            var predictionEvent = PredictionEvent.Create(category.Id, eventSlug,
                EconomicReleaseCopy.EventTitle(release.Country, release.EventName, release.PublishTime),
                EconomicReleaseCopy.EventDescription(release.Country, release.EventName, release.PublishTime,
                    release.ForecastValueRaw, forecast.Value, release.PreviousValueRaw, previous.Value), creationNow);
            predictionEvent.Update(predictionEvent.Title, predictionEvent.Description, null, release.PublishTime, creationNow);
            // Exactly one of the three variant markets resolves yes, so the event is browsable as one grouped question.
            predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive,
                EconomicReleasePlanner.SeriesKey(release.Provider, release.Country, release.EventName), creationNow);
            db.Events.Add(predictionEvent);

            var probabilities = EconomicReleaseProbabilities.Resolve(release.EventType, forecast.Value, previous.Value);
            var epsilon = settings.EpsilonFor(release.EventType);
            foreach (var variant in EconomicReleasePlanner.Variants)
            {
                var yesBps = probabilities.ForVariant(variant);
                var market = Market.Create(predictionEvent.Id,
                    EconomicReleasePlanner.MarketSlug(release.Provider, release.ExternalId, variant),
                    EconomicReleaseCopy.MarketTitle(variant, release.Country, release.EventName, release.PublishTime, release.PreviousValueRaw),
                    EconomicReleaseCopy.MarketRules(variant, release.Country, release.EventName, release.PublishTime,
                        window.ClosesAt, release.ForecastValueRaw, forecast.Value, release.PreviousValueRaw, previous.Value, epsilon),
                    MarketTemplate.EconomicRelease, window.OpensAt, window.ClosesAt, creationNow);
                market.ConfigureEconomicRelease(release.Provider, release.ExternalId, window.ExpectedResolutionAt);
                market.AddOutcome("yes", EconomicReleaseCopy.OutcomeTitle(true), yesBps, 0);
                market.AddOutcome("no", EconomicReleaseCopy.OutcomeTitle(false),
                    MarketConstants.ProbabilityBasisPoints - yesBps, 1);
                market.Open(creationNow);
                db.Markets.Add(market);

                var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral,
                    $"Economic release collateral {market.Id}", creationNow);
                db.WalletAccounts.Add(collateralWallet);
                db.MarketCollaterals.Add(MarketCollateral.Create(market.Id, collateralWallet.Id));
                db.MarketMakerConfigs.Add(MarketMakerConfig.Create(market.Id, marketMaker.Id, creationNow));
                db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, creationNow));
                db.EconomicReleaseMarkets.Add(EconomicReleaseMarket.Create(release.Id, market.Id, variant, creationNow));
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.created", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    AutomationKey = EconomicReleasePlanner.AutomationKey(release.Provider, release.ExternalId),
                    Variant = variant.ToString(),
                    Country = release.Country.ToString(),
                    EventName = release.EventName,
                    PublishTime = release.PublishTime,
                    ClosesAt = window.ClosesAt,
                    ExpectedResolutionAt = window.ExpectedResolutionAt,
                    Status = market.Status.ToString()
                }), creationNow));
            }

            release.AttachMarketGroup(predictionEvent.Id, epsilon, creationNow);
            release.ClearRetry(creationNow);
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

    // ---------------------------------------------------------------- staged close

    private sealed record ClosePassResult(int Closed, int Failed);

    private async Task<ClosePassResult> CloseDueMarketsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.EconomicReleases.AsNoTracking()
            .Where(release => db.EconomicReleaseMarkets.Any(link => link.ReleaseId == release.Id &&
                db.Markets.Any(market => market.Id == link.MarketId &&
                    market.Template == MarketTemplate.EconomicRelease && market.ClosesAt <= now &&
                    (market.Status == MarketStatus.Open || market.Status == MarketStatus.Suspended ||
                     market.Status == MarketStatus.Closing))))
            .OrderBy(release => release.PublishTime)
            .ThenBy(release => release.Id)
            .Select(release => release.Id)
            .Take(MaximumMonitoredReleasesPerCycle)
            .ToListAsync(cancellationToken);
        if (due.Count == 0) return new ClosePassResult(0, 0);

        var closed = 0;
        var failed = 0;
        foreach (var releaseId in due)
        {
            try
            {
                closed += await CloseMarketGroupAsync(releaseId, now, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Economic-calendar staged close failed for release {ReleaseId}; all eligible variants remain Closing and will retry",
                    releaseId);
            }
        }

        return new ClosePassResult(closed, failed);
    }

    private async Task<int> CloseMarketGroupAsync(
        Guid releaseId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var marketIds = await db.EconomicReleaseMarkets.AsNoTracking()
            .Where(link => link.ReleaseId == releaseId)
            .OrderBy(link => link.MarketId)
            .Select(link => link.MarketId)
            .ToListAsync(cancellationToken);
        if (marketIds.Count != EconomicReleasePlanner.Variants.Count)
            throw new DomainException("An economic release must own exactly one market per variant before closing.");

        // First stop order acceptance for every sibling in one transaction. The ascending market-id order is shared
        // with group resolution and prevents two calendar passes from taking the same locks in reverse order.
        await using (var transition = db.Database.IsRelational()
                         ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                         : null)
        {
            try
            {
                var markets = await LockMarketGroupAsync(marketIds, cancellationToken);
                if (markets.Any(market => market.Template != MarketTemplate.EconomicRelease || now < market.ClosesAt))
                    throw new DomainException("Every economic-release variant must be due before its group can close.");
                if (markets.Any(market => market.Status is not
                        (MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing or MarketStatus.Closed)))
                    throw new DomainException(
                        $"An economic-release group cannot close from statuses: {string.Join(", ", markets.Select(market => market.Status))}.");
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

        // Expiration takes its own short command transactions after the group locks have been released. A command
        // failure cannot close only the healthy siblings: all three stay non-tradeable in Closing until the retry.
        db.ChangeTracker.Clear();
        var orders = await db.Orders.AsNoTracking()
            .Where(order => marketIds.Contains(order.MarketId) &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
            .OrderBy(order => order.MarketId)
            .ThenBy(order => order.BookSequence)
            .ThenBy(order => order.Id)
            .Select(order => new { order.Id, order.AccountId })
            .ToListAsync(cancellationToken);

        List<Exception>? expirationErrors = null;
        foreach (var order in orders)
        {
            try { await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (expirationErrors ??= []).Add(exception);
                db.ChangeTracker.Clear();
            }
        }
        if (expirationErrors is not null)
            throw new AggregateException("Economic-release order expirations will retry.", expirationErrors);

        // Complete all siblings together only after the active-order predicate has been rechecked while every market
        // is locked. This is also the retry path after a previous expiration failure.
        db.ChangeTracker.Clear();
        await using var closeTransaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var markets = await LockMarketGroupAsync(marketIds, cancellationToken);
            if (markets.Any(market => market.Status is not (MarketStatus.Closing or MarketStatus.Closed)))
                throw new DomainException(
                    $"Every economic-release variant must be Closing before completion; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.");

            if (await db.Orders.AsNoTracking().AnyAsync(order => marketIds.Contains(order.MarketId) &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled), cancellationToken))
                throw new DomainException("Active orders remain after economic-release group expiration.");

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

    private async Task<List<Market>> LockMarketGroupAsync(
        IReadOnlyList<Guid> marketIds,
        CancellationToken cancellationToken)
    {
        var markets = new List<Market>(marketIds.Count);
        foreach (var marketId in marketIds)
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            markets.Add(await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                ?? throw new DomainException("An economic-release market was not found."));
        }

        return markets;
    }

    // ---------------------------------------------------------------- actual observation

    private sealed record ObservationPassResult(int Observed, int Stalled, int Retried, int Failed);

    private async Task<ObservationPassResult> ObserveActualValuesAsync(EconomicCalendarSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        await WarnAboutForeignProviderReleasesAsync(cancellationToken);
        var monitorFrom = now + settings.BettingCutoff;
        var pending = await db.EconomicReleases.AsNoTracking()
            .Where(x => x.Provider == calendar.Name
                        && x.PredictionEventId != null
                        && x.ActualValueNum == null
                        && x.Status != EconomicReleaseStatus.Resolved
                        && x.PublishTime <= monitorFrom
                        && (x.ProviderPublishTime == null || x.ProviderPublishTime <= now)
                        && (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.LastAttemptAt.HasValue)
            .ThenBy(x => x.LastAttemptAt)
            .ThenBy(x => x.PublishTime)
            .ThenBy(x => x.Id)
            .Take(MaximumMonitoredReleasesPerCycle)
            .Select(x => new { x.Id, x.ExternalId, x.PublishTime, x.ProviderPublishTime, x.MarketsCreatedAt, x.Attempts })
            .ToListAsync(cancellationToken);
        if (pending.Count == 0) return new ObservationPassResult(0, 0, 0, 0);

        // A value cannot exist before the release publishes, so the provider is only queried from the boundary on.
        var readable = pending.Where(release => now >= release.PublishTime).ToList();
        var observed = 0;
        var stalled = 0;
        var retried = 0;
        var failed = 0;

        var today = EconomicCalendarClock.ToProviderDate(now);
        var confirmed = new Dictionary<DateOnly, EconomicCalendarFetchResult>();
        async Task<EconomicCalendarFetchResult> ReadDayAsync(DateOnly date)
        {
            if (confirmed.TryGetValue(date, out var cached)) return cached;
            try { return confirmed[date] = await calendar.FetchConfirmedDayAsync(date, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return confirmed[date] = EconomicCalendarFetchResult.Retryable($"{calendar.Name} confirmed calendar failed for {date:yyyy-MM-dd}: {exception.Message}");
            }
        }

        foreach (var release in readable)
        {
            var expectedDay = EconomicCalendarClock.ToProviderDate(release.ProviderPublishTime ?? release.PublishTime);
            if (expectedDay > today) continue;
            // A date change may occur between weekly scans. Check today's page and revisit intervening days
            // after downtime, sharing both provider confirmations for a date across the entire monitor pass.
            var days = new List<DateOnly> { expectedDay };
            if (today > expectedDay) days.Add(today);
            var firstPossibleDay = EconomicCalendarClock.ToProviderDate(release.MarketsCreatedAt ?? release.PublishTime);
            var historyDays = today.DayNumber - firstPossibleDay.DayNumber;
            if (release.Attempts > 0 && historyDays > 0)
            {
                var recoveryDay = today.AddDays(-1 - (release.Attempts - 1) % historyDays);
                if (!days.Contains(recoveryDay)) days.Add(recoveryDay);
            }
            var fetch = await ReadDayAsync(days[0]);
            foreach (var date in days.Skip(1))
            {
                if (!fetch.IsAvailable || fetch.Entries!.Any(row => row.ExternalId == release.ExternalId &&
                    !string.IsNullOrWhiteSpace(row.ActualRaw))) break;
                fetch = await ReadDayAsync(date);
            }
            try
            {
                string? error;
                if (!fetch.IsAvailable)
                {
                    error = fetch.RetryableError ?? "Confirmed calendar reading is unavailable.";
                }
                else
                {
                    var entry = fetch.Entries!.FirstOrDefault(candidate => candidate.ExternalId == release.ExternalId);
                    error = entry is null
                        ? "The release was absent from both confirmed calendar readings."
                        : !EconomicValueParser.TryParse(entry.ActualRaw, out var actual)
                            ? "The confirmed actual value is missing or not numeric."
                            : await TryRecordActualAsync(release.Id, entry, actual, fetch, cancellationToken)
                                ? null
                                : "The release was no longer eligible to record an actual value.";
                }

                if (error is null) { observed++; continue; }
                var retry = await ScheduleObservationRetryAsync(
                    release.Id, error, settings, cancellationToken, skipIfActualAvailable: true);
                if (retry.Scheduled) retried++;
                if (retry.Stalled) stalled++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                logger.LogError(exception, "Economic-calendar observation failed for release {ReleaseId}", release.Id);
            }
        }

        return new ObservationPassResult(observed, stalled, retried, failed);
    }

    /// <summary>
    /// Releases created by a different provider are never observed or resolved by this one, because mock evidence
    /// must not settle a live market and vice versa. Switching providers therefore strands them, so the condition is
    /// reported rather than left silent.
    /// </summary>
    private async Task WarnAboutForeignProviderReleasesAsync(CancellationToken cancellationToken)
    {
        var stranded = await db.EconomicReleases.AsNoTracking()
            .Where(x => x.Provider != calendar.Name && x.PredictionEventId != null &&
                        x.Status != EconomicReleaseStatus.Resolved)
            .GroupBy(x => x.Provider)
            .Select(group => new { Provider = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        foreach (var group in stranded)
            logger.LogWarning(
                "{Count} economic release(s) created by provider {StrandedProvider} cannot be observed by the configured provider {ConfiguredProvider}; their markets will not resolve until that provider is configured again.",
                group.Count, group.Provider, calendar.Name);
    }

    private async Task<bool> TryRecordActualAsync(
        Guid releaseId,
        EconomicCalendarEntry entry,
        decimal actual,
        EconomicCalendarFetchResult fetch,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var release = await LoadReleaseForUpdateAsync(releaseId, cancellationToken);
            if (release is null || !release.HasMarkets || release.Status == EconomicReleaseStatus.Resolved ||
                release.ActualValueNum is not null)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return release?.ActualValueNum is not null;
            }

            var now = clock.GetUtcNow().ToUniversalTime();
            if (now < release.PublishTime || now < release.ProviderPublishTime || now < entry.PublishTime ||
                !string.Equals(entry.ExternalId, release.ExternalId, StringComparison.Ordinal) ||
                !string.Equals(entry.Currency, release.Currency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.EventName, release.EventName, StringComparison.OrdinalIgnoreCase))
                return false;
            var hasObservedPrevious = EconomicValueParser.TryParse(entry.PreviousRaw, out var observedPrevious);
            release.RecordActual(entry.ActualRaw!, actual, entry.PreviousRaw, hasObservedPrevious ? observedPrevious : null,
                fetch.SourceUrl, fetch.VerificationSourceUrl, now);
            release.MarkAwaitingActual(now);
            release.ClearRetry(now);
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

    private sealed record RetryScheduleResult(bool Scheduled, bool Stalled);

    /// <summary>Records at most one retry for a release/backoff window under its row lock.</summary>
    private async Task<RetryScheduleResult> ScheduleObservationRetryAsync(
        Guid releaseId,
        string error,
        EconomicCalendarSettings settings,
        CancellationToken cancellationToken,
        bool skipIfActualAvailable = false)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var release = await LoadReleaseForUpdateAsync(releaseId, cancellationToken);
            var now = clock.GetUtcNow().ToUniversalTime();
            if (release is null || release.Status == EconomicReleaseStatus.Resolved ||
                (skipIfActualAvailable && release.ActualValueNum is not null) ||
                release.NextAttemptAt is { } nextAttemptAt && nextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return new RetryScheduleResult(false, false);
            }

            release.MarkAwaitingActual(now);
            release.ScheduleRetry(error, now.Add(settings.RetryDelay), now);
            var stalled = false;
            if (now >= EconomicReleasePlanner.StallsAt(release.PublishTime, settings.StallAfter) &&
                release.Status != EconomicReleaseStatus.Stalled)
            {
                release.MarkStalled(now);
                stalled = true;
                logger.LogWarning(
                    "Economic release {ReleaseId} ({EventName}) has no actual value after the stall boundary; it stays on retry and is never voided automatically.",
                    release.Id, release.EventName);
            }

            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return new RetryScheduleResult(true, stalled);
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    // ---------------------------------------------------------------- resolution

    private sealed record ResolutionPassResult(int Resolved, int Retried, int Failed);

    private async Task<ResolutionPassResult> ResolveDueReleasesAsync(EconomicCalendarSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await db.EconomicReleases.AsNoTracking()
            .Where(x => x.Provider == calendar.Name
                        && x.PredictionEventId != null
                        && x.ActualValueNum != null
                        && x.Status != EconomicReleaseStatus.Resolved
                        && x.PublishTime <= now
                        && (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.LastAttemptAt.HasValue)
            .ThenBy(x => x.LastAttemptAt)
            .ThenBy(x => x.PublishTime)
            .ThenBy(x => x.Id)
            .Take(MaximumMonitoredReleasesPerCycle)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        if (due.Count == 0) return new ResolutionPassResult(0, 0, 0);

        var adminId = await AdminActors.FindAutomationActorAsync(db, cancellationToken);
        var resolved = 0;
        var retried = 0;
        var failed = 0;
        foreach (var releaseId in due)
        {
            try
            {
                if (!adminId.HasValue)
                {
                    var retry = await ScheduleObservationRetryAsync(releaseId,
                        "A seeded, active admin actor is required for automated resolution.", settings, cancellationToken);
                    if (retry.Scheduled) retried++;
                    failed++;
                    continue;
                }

                var outcome = await PersistResolutionAsync(releaseId, adminId.Value, settings, cancellationToken);
                if (outcome == ResolutionOutcome.Created) resolved++;
                else if (outcome == ResolutionOutcome.Retry) retried++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                logger.LogError(exception, "Economic-calendar resolution failed for release {ReleaseId}", releaseId);
                var retry = await ScheduleObservationRetryAsync(releaseId, exception.Message, settings, cancellationToken);
                if (retry.Scheduled) retried++;
            }
        }

        return new ResolutionPassResult(resolved, retried, failed);
    }

    internal enum ResolutionOutcome { Created, Retry, AlreadyDone }

    /// <summary>
    /// Resolves all three variant markets of one release in a single transaction, so a release can never be left
    /// with some variants paying out and others not.
    /// </summary>
    internal async Task<ResolutionOutcome> PersistResolutionAsync(
        Guid releaseId,
        Guid adminId,
        EconomicCalendarSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var release = await LoadReleaseForUpdateAsync(releaseId, cancellationToken);
            if (release is null || release.Status == EconomicReleaseStatus.Resolved)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            var now = clock.GetUtcNow().ToUniversalTime();
            // The candidate query is only a snapshot. A concurrent monitor may have scheduled the retry while this
            // transaction waited for the release lock, so recheck the backoff before incrementing Attempts again.
            if (release.NextAttemptAt is { } nextAttemptAt && nextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            if (now < release.PublishTime)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (release.ActualValueNum is not { } actual || release.PreviousValueNum is not { } previous ||
                release.ActualValueRaw is null)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (!await AdminActors.IsActivePlatformAdminAsync(db, adminId, cancellationToken))
            {
                release.ScheduleRetry("The configured automation actor is no longer an active administrator.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            var links = await db.EconomicReleaseMarkets.Where(x => x.ReleaseId == release.Id)
                .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
            if (links.Count != EconomicReleasePlanner.Variants.Count)
                throw new DomainException("An economic release must own exactly one market per variant before resolution.");

            // Markets are always locked in ascending id order so this pass can never deadlock with itself.
            var markets = new List<Market>(links.Count);
            foreach (var link in links)
            {
                await MarketTransactionLock.AcquireAsync(db, link.MarketId, cancellationToken);
                markets.Add(await MarketTransactionLock.LoadMarketAsync(db, link.MarketId, cancellationToken)
                    ?? throw new DomainException("An economic-release market was not found."));
            }

            if (markets.Any(market => market.Status != MarketStatus.Closed))
            {
                release.ScheduleRetry(
                    $"All variant markets must be closed before resolution; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId), cancellationToken))
            {
                release.ScheduleRetry("An existing resolution for a variant market requires administrator review.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            // The tolerance frozen at creation decides, never the current configuration: the published rules quote it
            // and participants traded on it.
            if (release.EpsilonUsed is not { } epsilon)
            {
                release.ScheduleRetry("The release has no frozen epsilon and cannot be resolved.",
                    now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            var direction = EconomicReleaseResolver.Decide(actual, previous, epsilon);
            var winningVariant = EconomicReleaseResolver.WinningVariant(direction);
            var method = ValidateResolutionProviderIdentity(markets[0].SourceProvider, calendar.Name);
            var previousRevised = release.ObservedPreviousValueNum.HasValue && release.ObservedPreviousValueNum.Value != previous;
            if (previousRevised)
                logger.LogWarning(
                    "Economic release {ReleaseId} resolved against the frozen previous value {Frozen}; the provider now reports {Observed}.",
                    release.Id, previous, release.ObservedPreviousValueNum);

            var resolutionMarketIds = markets.Select(x => x.Id).ToArray();
            var groupOutcomes = await db.Outcomes.Where(x => resolutionMarketIds.Contains(x.MarketId))
                .OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
            now = clock.GetUtcNow().ToUniversalTime();
            var evidenceJson = JsonSerializer.Serialize(new
            {
                Provider = release.Provider,
                release.ExternalId,
                release.EventName,
                Country = release.Country.ToString(),
                release.Currency,
                EventType = release.EventType.ToString(),
                release.PublishTime,
                ForecastRaw = release.ForecastValueRaw,
                ForecastNum = release.ForecastValueNum,
                FrozenPreviousRaw = release.PreviousValueRaw,
                FrozenPreviousNum = previous,
                ObservedPreviousRaw = release.ObservedPreviousValueRaw,
                ObservedPreviousNum = release.ObservedPreviousValueNum,
                PreviousRevisedAfterCreation = previousRevised,
                ActualRaw = release.ActualValueRaw,
                ActualNum = actual,
                Epsilon = epsilon,
                Direction = direction.ToString(),
                WinningVariant = winningVariant.ToString(),
                ForecastUsedInResolution = false,
                PrimarySourceUrl = release.SourceUrl,
                VerificationSourceUrl = release.VerificationSourceUrl,
                Confirmations = 2,
                RetrievedAt = release.ActualObservedAt,
                ResolvedAt = now,
                AutomationKey = EconomicReleasePlanner.AutomationKey(release.Provider, release.ExternalId)
            });

            foreach (var link in links)
            {
                var market = markets.Single(candidate => candidate.Id == link.MarketId);
                var outcomes = groupOutcomes.Where(x => x.MarketId == market.Id).ToList();
                if (outcomes.Count != 2 || outcomes.All(x => x.Slug != "yes") || outcomes.All(x => x.Slug != "no"))
                    throw new DomainException("An economic-release market must expose exactly the yes and no outcomes.");
                var winner = link.Variant == winningVariant
                    ? outcomes.Single(x => x.Slug == "yes")
                    : outcomes.Single(x => x.Slug == "no");
                var publicSource = method == ResolutionMethod.EconomicRelease
                    ? EconomicCalendarClock.PublicEvidenceUrl(release.SourceUrl, release.ExternalId) : release.SourceUrl;
                var resolution = MarketResolution.Propose(market.Id, method, winner.Id, adminId, evidenceJson, publicSource, now);
                foreach (var outcome in outcomes)
                    resolution.AddPayout(outcome.Id, outcome.Id == winner.Id ? MarketConstants.PayoutAtoms : 0);
                resolution.Confirm(now);
                db.MarketResolutions.Add(resolution);
                market.BeginResolving(now);
                link.MarkResolved(resolution.Id, now);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    ResolutionId = resolution.Id,
                    Automated = true,
                    Variant = link.Variant.ToString(),
                    Direction = direction.ToString(),
                    WinningOutcomeSlug = winner.Slug,
                    ActualValue = release.ActualValueRaw,
                    PreviousValue = release.PreviousValueRaw,
                    Status = market.Status.ToString()
                }), now));
            }

            release.MarkResolved(direction, evidenceJson, now);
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

    /// <summary>Mock evidence is only ever valid for an explicitly mock market.</summary>
    internal static ResolutionMethod ValidateResolutionProviderIdentity(string? marketSourceProvider, string configuredProvider)
    {
        var marketIdentity = marketSourceProvider?.Trim().ToLowerInvariant();
        var configuredIdentity = configuredProvider?.Trim().ToLowerInvariant();
        if (marketIdentity is not ("forexfactory" or "mock") ||
            !string.Equals(marketIdentity, configuredIdentity, StringComparison.Ordinal))
        {
            throw new DomainException(
                "Economic-calendar provider identity must exactly match the market source; mock data is valid only for an explicitly mock market.");
        }

        return marketIdentity == "forexfactory" ? ResolutionMethod.EconomicRelease : ResolutionMethod.MockEconomicRelease;
    }

    private Task<EconomicRelease?> LoadReleaseForUpdateAsync(Guid releaseId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.EconomicReleases.FromSqlInterpolated($"SELECT * FROM economic_releases WHERE \"Id\" = {releaseId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.EconomicReleases.SingleOrDefaultAsync(x => x.Id == releaseId, cancellationToken);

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
}

internal sealed record EconomicCalendarSettings(
    bool Enabled,
    TimeSpan BettingCutoff,
    TimeSpan StallAfter,
    TimeSpan MinimumLead,
    TimeSpan RetryDelay,
    int SyncHorizonDays,
    int MonitorCycleSeconds,
    decimal Epsilon,
    IReadOnlyDictionary<EconomicReleaseEventType, decimal> EpsilonOverrides)
{
    public decimal EpsilonFor(EconomicReleaseEventType eventType) =>
        EpsilonOverrides.TryGetValue(eventType, out var epsilon) ? epsilon : Epsilon;

    public static EconomicCalendarSettings Read(IConfiguration configuration)
    {
        // Disabled by default: the automation writes MarketTemplate/ResolutionMethod values that an older
        // binary cannot deserialise, so it must only be switched on after every instance is upgraded.
        var enabled = configuration.GetValue("EconomicCalendar:Enabled", false);
        var bettingCutoff = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("EconomicCalendar:BettingCutoffMinutes", 5), 1, 120));
        var stallAfter = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("EconomicCalendar:StallAfterMinutes", 10), 1, 1_440));
        var minimumLead = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("EconomicCalendar:MinimumLeadMinutes", 15), 1, 10_080));
        var retryDelay = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("EconomicCalendar:RetrySeconds", 60), 5, 3_600));
        var horizon = Math.Clamp(configuration.GetValue("EconomicCalendar:SyncHorizonDays", EconomicCalendarSyncSchedule.DefaultHorizonDays), 1, 120);
        var monitorSeconds = Math.Clamp(configuration.GetValue("EconomicCalendar:MonitorCycleSeconds", 60), 5, 3_600);
        var epsilon = ReadEpsilon(configuration["EconomicCalendar:Epsilon"], 0.000000001m);
        var overrides = new Dictionary<EconomicReleaseEventType, decimal>();
        foreach (var eventType in Enum.GetValues<EconomicReleaseEventType>())
        {
            var raw = configuration[$"EconomicCalendar:EpsilonOverrides:{eventType}"];
            if (!string.IsNullOrWhiteSpace(raw)) overrides[eventType] = ReadEpsilon(raw, epsilon);
        }

        return new EconomicCalendarSettings(enabled, bettingCutoff, stallAfter, minimumLead, retryDelay, horizon,
            monitorSeconds, epsilon, overrides);
    }

    private static decimal ReadEpsilon(string? raw, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            throw new InvalidOperationException("EconomicCalendar epsilon values must be non-negative decimals.");
        return value;
    }
}
