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
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Owns the daily temperature family: one occurrence per active city and local calendar day, its two thresholds, the
/// ensemble probability behind them, lifecycle, and settlement against the same grid cell the market was created from.
/// </summary>
internal sealed class EfNaturalWeatherAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    INaturalWeatherProvider weather,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfNaturalWeatherAutomationService> logger) : INaturalWeatherAutomationService
{
    private const string MarketAdvisoryLockName = "prediction-market:natural-weather-market:v1";
    private const string SettlementAdvisoryLockName = "prediction-market:natural-weather-settlement:v1";

    // ---------------------------------------------------------------- market cycle

    public async Task<NaturalWeatherCycleResult> RunMarketCycleAsync(CancellationToken cancellationToken = default)
    {
        // The provider-free lifecycle pass runs even while the family is disabled, so switching automation off never
        // strands participant exposure or leaves reservations locked past the betting boundary.
        var enabled = configuration.GetValue("NaturalWeather:Enabled", false);
        if (!await CycleAdvisoryLock.TryAcquireAsync(db, MarketAdvisoryLockName, cancellationToken))
        {
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
            return new NaturalWeatherCycleResult(enabled, false, 0, 0, 0, 0, 0);
        }

        LifecyclePassResult lifecycle;
        try
        {
            lifecycle = await AdvanceLifecycleAsync(cancellationToken);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, MarketAdvisoryLockName);
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
        }

        if (!enabled) return new NaturalWeatherCycleResult(false, true, 0, lifecycle.Closed, 0, 0, lifecycle.Failed);

        var settings = NaturalWeatherSettings.Read(configuration);
        var provisioning = await ProvisionNextLocalDayAsync(settings, cancellationToken);
        return new NaturalWeatherCycleResult(true, true, provisioning.Created, lifecycle.Closed, provisioning.Skipped,
            provisioning.Retried, lifecycle.Failed + provisioning.Failed);
    }

    private sealed record LifecyclePassResult(int Closed, int Failed);

    private async Task<LifecyclePassResult> AdvanceLifecycleAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await (from link in db.NaturalWeatherMarkets.AsNoTracking()
                         join market in db.Markets.AsNoTracking() on link.MarketId equals market.Id
                         where market.Template == MarketTemplate.NaturalWeather &&
                               (market.Status == MarketStatus.Open || market.Status == MarketStatus.Suspended ||
                                market.Status == MarketStatus.Closing) &&
                               (market.ClosesAt <= now || ((market.TradingClosesAt ?? market.ClosesAt) <= now &&
                                (market.TradingEndedAt == null || db.Orders.Any(o => o.MarketId == market.Id &&
                                  (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)))))
                         orderby market.ClosesAt, market.Id
                         select new { market.Id, market.ClosesAt, market.TradingClosesAt, market.TradingEndedAt })
            .Take(400).ToListAsync(cancellationToken);

        var closed = 0;
        var failed = 0;
        foreach (var market in due)
        {
            try
            {
                if (now >= market.ClosesAt)
                {
                    if (await NaturalMarketOperations.CloseTradeableMarketAsync(db, orderCommands, market.Id,
                            NaturalWeatherPlanner.AutomationKeyPrefix, now, cancellationToken)) closed++;
                    continue;
                }

                // Betting stops a configured buffer before the local target day begins, but the market keeps observing
                // it. Resting orders are released at that boundary instead of holding reservations for another day.
                var bettingClosesAt = market.TradingClosesAt ?? market.ClosesAt;
                if (now >= bettingClosesAt)
                    await NaturalMarketOperations.EndBettingAsync(db, orderCommands, market.Id, now, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Weather lifecycle failed for market {MarketId}; it stays non-tradeable and retries",
                    market.Id);
            }
        }

        return new LifecyclePassResult(closed, failed);
    }

    // ---------------------------------------------------------------- provisioning

    private sealed record ProvisioningPassResult(int Created, int Skipped, int Retried, int Failed);

    private async Task<ProvisioningPassResult> ProvisionNextLocalDayAsync(
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        var cities = await db.NaturalWeatherCities.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Code)
            .ToListAsync(cancellationToken);
        if (cities.Count == 0) return new ProvisioningPassResult(0, 0, 0, 0);

        var created = 0;
        var skipped = 0;
        var retried = 0;
        var failed = 0;
        // Rotate the first candidate so a persistent provider failure for one city cannot monopolize the budget.
        var startIndex = (int)((clock.GetUtcNow().ToUnixTimeSeconds() / 60) % cities.Count);
        foreach (var city in cities.Skip(startIndex).Concat(cities.Take(startIndex)))
        {
            try
            {
                if (created + retried + failed >= settings.MaximumCitiesPerCycle) break;
                var outcome = await TryProvisionCityAsync(city, settings, cancellationToken);
                switch (outcome)
                {
                    case ProvisioningOutcome.Created: created++; break;
                    case ProvisioningOutcome.Skipped: skipped++; break;
                    case ProvisioningOutcome.Retry: retried++; break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Weather provisioning failed for city {City}", city.Code);
            }
        }

        return new ProvisioningPassResult(created, skipped, retried, failed);
    }

    private enum ProvisioningOutcome { Created, Skipped, Retry }

    private async Task<ProvisioningOutcome> TryProvisionCityAsync(
        NaturalWeatherCity city,
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        TimeZoneInfo zone;
        try { zone = NaturalTimeZone.Resolve(city.TimeZoneId); }
        catch (DomainException exception)
        {
            logger.LogError("Weather city {City} has an unusable time zone and creates no market: {Reason}", city.Code,
                exception.Message);
            return ProvisioningOutcome.Skipped;
        }

        var now = clock.GetUtcNow().ToUniversalTime();
        var window = NaturalWeatherPlanner.TryPlanNextDay(zone, now, settings.CreationTimeLocal, settings.BettingCloseBuffer,
            settings.SettlementDelay, settings.MinimumLead);
        if (window is null) return ProvisioningOutcome.Skipped;
        if (await db.NaturalWeatherOccurrences.AsNoTracking().AnyAsync(x => x.Provider == weather.Name &&
                x.CityCode == city.Code && x.TargetDate == window.TargetDate, cancellationToken))
            return ProvisioningOutcome.Skipped;

        var location = new NaturalWeatherLocation(city.Latitude, city.Longitude, city.Elevation, city.TimeZoneId,
            settings.CellSelection);

        // Provider I/O deliberately precedes the transaction. A missing, stale or malformed forecast must never become
        // an invented threshold: the market simply is not created and the next cycle retries.
        NaturalTemperatureFetchResult forecast;
        try { forecast = await weather.FetchForecastAsync(location, window.TargetDate, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            forecast = NaturalTemperatureFetchResult.Retryable($"{weather.Name} forecast failed: {exception.Message}");
        }

        if (!forecast.IsAvailable)
        {
            logger.LogWarning(
                "Weather markets for {City} {TargetDate:yyyy-MM-dd} were not created because the forecast is unusable: {Reason}",
                city.Code, window.TargetDate, forecast.RetryableError);
            return ProvisioningOutcome.Retry;
        }

        var maximumThreshold = NaturalRounding.RoundHalfUp(forecast.Forecast!.MaximumCelsius);
        var minimumThreshold = NaturalRounding.RoundHalfUp(forecast.Forecast.MinimumCelsius);
        var probabilities = await ResolveProbabilitiesAsync(location, window.TargetDate, maximumThreshold,
            minimumThreshold, settings, cancellationToken);

        return await TryCreateOccurrenceAsync(city, zone, window, location, forecast, probabilities, settings, cancellationToken)
            ? ProvisioningOutcome.Created
            : ProvisioningOutcome.Skipped;
    }

    private sealed record ResolvedProbabilities(
        NaturalWeatherProbabilities Values,
        NaturalProbabilitySource Source,
        NaturalFallbackReason FallbackReason,
        string? FallbackDetail,
        string? SourceUrl);

    /// <summary>
    /// Reads the ensemble and, when it cannot produce the configured minimum number of valid members, retries once
    /// before recording the declared fallback. A fallback is stored as a fallback and never as an ensemble reading.
    /// </summary>
    private async Task<ResolvedProbabilities> ResolveProbabilitiesAsync(
        NaturalWeatherLocation location,
        DateOnly targetDate,
        int maximumThreshold,
        int minimumThreshold,
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        var reason = NaturalFallbackReason.EnsembleUnavailable;
        string? detail = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            NaturalEnsembleFetchResult fetch;
            try { fetch = await weather.FetchEnsembleAsync(location, targetDate, settings.EnsembleModel, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                fetch = NaturalEnsembleFetchResult.Retryable($"{weather.Name} ensemble failed: {exception.Message}");
            }

            if (!fetch.IsAvailable)
            {
                reason = NaturalFallbackReason.EnsembleUnavailable;
                detail = fetch.RetryableError;
                continue;
            }

            var valid = fetch.Members!.Count(member => member.IsValid);
            if (valid < settings.MinimumEnsembleMembers)
            {
                reason = NaturalFallbackReason.EnsembleInsufficientMembers;
                detail =
                    $"only {valid.ToString(CultureInfo.InvariantCulture)} valid ensemble member(s) were returned, " +
                    $"below the required {settings.MinimumEnsembleMembers.ToString(CultureInfo.InvariantCulture)}";
                continue;
            }

            return new ResolvedProbabilities(
                NaturalWeatherProbabilities.FromEnsemble(fetch.Members!, maximumThreshold, minimumThreshold),
                NaturalProbabilitySource.Ensemble, NaturalFallbackReason.None, null, fetch.SourceUrl);
        }

        logger.LogError(
            "Weather probability for {TargetDate:yyyy-MM-dd} falls back to an even split because the ensemble is unusable ({Reason}): {Detail}",
            targetDate, reason, detail);
        return new ResolvedProbabilities(NaturalWeatherProbabilities.Fallback(), NaturalProbabilitySource.Fallback,
            reason, detail ?? reason.ToString(), null);
    }

    private async Task<bool> TryCreateOccurrenceAsync(
        NaturalWeatherCity city,
        TimeZoneInfo zone,
        NaturalWeatherWindow plannedWindow,
        NaturalWeatherLocation location,
        NaturalTemperatureFetchResult forecast,
        ResolvedProbabilities probabilities,
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            // Both natural families use the existing maker row to serialize creators before identity and time checks.
            var marketMaker = await NaturalMarketOperations.LockFirstMarketMakerAsync(db, cancellationToken)
                ?? throw new DomainException("Seeded system market-maker account is required for natural-market automation.");
            // The admin update takes a row lock on this city. Keep a shared lock until publication commits.
            var coverage = db.Database.IsNpgsql()
                ? db.NaturalWeatherCities.FromSqlInterpolated($"SELECT * FROM natural_weather_cities WHERE \"Id\" = {city.Id} FOR SHARE")
                : db.NaturalWeatherCities.Where(x => x.Id == city.Id);
            if ((await coverage.AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault()?.IsActive != true)
                return false;
            // The clock and the window are both re-derived inside the transaction: a slow provider read must not open a
            // market whose betting window has already effectively closed.
            var creationNow = clock.GetUtcNow().ToUniversalTime();
            var window = NaturalWeatherPlanner.Describe(zone, plannedWindow.TargetDate, creationNow,
                settings.BettingCloseBuffer, settings.SettlementDelay);
            if (window is null || window.TradingClosesAt - creationNow < settings.MinimumLead)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            if (await db.NaturalWeatherOccurrences.AnyAsync(x => x.Provider == weather.Name &&
                    x.CityCode == city.Code && x.TargetDate == window.TargetDate, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var eventSlug = NaturalWeatherPlanner.EventSlug(weather.Name, city.Code, window.TargetDate);
            if (await db.Events.AnyAsync(x => x.Slug == eventSlug, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                throw new DomainException(
                    $"Weather markets for {city.Code} {window.TargetDate:yyyy-MM-dd} cannot be created because event slug {eventSlug} is already taken.");
            }

            var maximumThreshold = NaturalRounding.RoundHalfUp(forecast.Forecast!.MaximumCelsius);
            var minimumThreshold = NaturalRounding.RoundHalfUp(forecast.Forecast.MinimumCelsius);
            var category = await NaturalMarketOperations.EnsureCategoryAsync(db, cancellationToken);
            var occurrence = NaturalWeatherOccurrence.Create(weather.Name, city.Code, window.TargetDate, city.TimeZoneId,
                NaturalTimeZone.LocalDayStartUtc(zone, window.TargetDate), window.ClosesAt, location.Latitude,
                location.Longitude, location.Elevation, NaturalWeatherPlanner.TemperatureUnit, location.CellSelection,
                settings.EnsembleModel, forecast.Forecast.MaximumCelsius, forecast.Forecast.MinimumCelsius,
                maximumThreshold, minimumThreshold, probabilities.Values.MaximumRawBps, probabilities.Values.MaximumBaseBps,
                probabilities.Values.MinimumRawBps, probabilities.Values.MinimumBaseBps, probabilities.Source,
                probabilities.FallbackReason, probabilities.FallbackDetail, probabilities.Values.ValidMembers,
                forecast.SourceUrl, probabilities.SourceUrl, creationNow);

            var predictionEvent = PredictionEvent.Create(category.Id, eventSlug,
                NaturalMarketCopy.WeatherEventTitle(city.LocativePhraseRu, window.TargetDate),
                NaturalMarketCopy.WeatherEventDescription(city.CityNameEn, city.LocativePhraseRu, window.TargetDate,
                    maximumThreshold, minimumThreshold, city.TimeZoneId), creationNow);
            predictionEvent.Update(predictionEvent.Title, predictionEvent.Description, null, occurrence.LocalDayStart, creationNow);
            // The maximum and the minimum question describe the same city-day and settle on their own evidence.
            predictionEvent.ConfigureGrouping(MarketGrouping.Independent,
                NaturalWeatherPlanner.SeriesKey(weather.Name, city.Code), creationNow);
            db.Events.Add(predictionEvent);
            db.NaturalWeatherOccurrences.Add(occurrence);

            foreach (var kind in NaturalWeatherPlanner.Kinds)
            {
                var isMaximum = kind == NaturalWeatherMarketKind.MaximumTemperature;
                var threshold = isMaximum ? maximumThreshold : minimumThreshold;
                var rawBps = isMaximum ? probabilities.Values.MaximumRawBps : probabilities.Values.MinimumRawBps;
                var yesBps = isMaximum ? probabilities.Values.MaximumBaseBps : probabilities.Values.MinimumBaseBps;
                var market = Market.Create(predictionEvent.Id,
                    NaturalWeatherPlanner.MarketSlug(weather.Name, city.Code, window.TargetDate, kind),
                    NaturalMarketCopy.WeatherMarketTitle(kind, city.LocativePhraseRu, window.TargetDate, threshold),
                    NaturalMarketCopy.WeatherMarketRules(kind, city.CityNameEn, city.LocativePhraseRu, window.TargetDate,
                        city.TimeZoneId, window.TradingClosesAt, window.ExpectedResolutionAt, threshold,
                        isMaximum ? forecast.Forecast.MaximumCelsius : forecast.Forecast.MinimumCelsius, location.Latitude,
                        location.Longitude, location.Elevation, location.CellSelection, settings.EnsembleModel, rawBps,
                        yesBps, probabilities.Source, probabilities.Values.ValidMembers, probabilities.FallbackDetail,
                        ProviderLabel()),
                    MarketTemplate.NaturalWeather, creationNow, window.ClosesAt, creationNow, window.TradingClosesAt);
                market.ConfigureNaturalWeather(weather.Name,
                    NaturalWeatherPlanner.OccurrenceKey(city.Code, window.TargetDate), window.ExpectedResolutionAt);
                market.AddOutcome("yes", NaturalMarketCopy.OutcomeTitle(true), yesBps, 0);
                market.AddOutcome("no", NaturalMarketCopy.OutcomeTitle(false),
                    MarketConstants.ProbabilityBasisPoints - yesBps, 1);
                market.Open(creationNow);
                db.Markets.Add(market);
                NaturalMarketOperations.AddMarketInfrastructure(db, market, marketMaker.Id,
                    $"Natural weather collateral {market.Id}", creationNow);
                db.NaturalWeatherMarkets.Add(NaturalWeatherMarket.Create(occurrence.Id, market.Id, kind, creationNow));
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.created", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    AutomationKey = NaturalWeatherPlanner.AutomationKey(weather.Name, city.Code, window.TargetDate, kind),
                    Family = "natural-weather",
                    Kind = kind.ToString(),
                    City = city.Code,
                    TargetDate = window.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    TimeZone = city.TimeZoneId,
                    Threshold = threshold,
                    RawProbabilityBps = rawBps,
                    BaseProbabilityBps = yesBps,
                    ProbabilitySource = probabilities.Source.ToString(),
                    FallbackReason = probabilities.FallbackReason.ToString(),
                    OpensAt = market.OpensAt,
                    TradingClosesAt = window.TradingClosesAt,
                    ClosesAt = market.ClosesAt,
                    ExpectedResolutionAt = window.ExpectedResolutionAt,
                    Status = market.Status.ToString()
                }), creationNow));
            }

            occurrence.AttachMarketGroup(predictionEvent.Id, creationNow);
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

    // ---------------------------------------------------------------- settlement

    public async Task<NaturalWeatherSettlementResult> RunSettlementCycleAsync(CancellationToken cancellationToken = default)
    {
        var enabled = configuration.GetValue("NaturalWeather:Enabled", false);
        if (!enabled) return new NaturalWeatherSettlementResult(false, false, 0, 0, 0, 0, 0);
        if (!await CycleAdvisoryLock.TryAcquireAsync(db, SettlementAdvisoryLockName, cancellationToken))
        {
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
            return new NaturalWeatherSettlementResult(true, false, 0, 0, 0, 0, 0);
        }

        try
        {
            // The cycle coordinator is released before any provider call; per-occurrence and per-market locks make
            // every persisted effect idempotent.
            await CycleAdvisoryLock.ReleaseAsync(db, SettlementAdvisoryLockName);
        }
        finally
        {
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
        }
        return await SettleDueOccurrencesAsync(NaturalWeatherSettings.Read(configuration), cancellationToken);
    }

    private async Task<NaturalWeatherSettlementResult> SettleDueOccurrencesAsync(
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await (from occurrence in db.NaturalWeatherOccurrences.AsNoTracking()
                         where occurrence.Provider == weather.Name &&
                               occurrence.Status != NaturalOccurrenceStatus.Resolved &&
                               occurrence.LocalDayEnd <= now &&
                               (occurrence.NextAttemptAt == null || occurrence.NextAttemptAt <= now) &&
                               db.NaturalWeatherMarkets.Count(link => link.OccurrenceId == occurrence.Id) == 2 &&
                               !db.NaturalWeatherMarkets.Any(link => link.OccurrenceId == occurrence.Id &&
                                   db.Markets.Any(market => market.Id == link.MarketId &&
                                       (market.Status != MarketStatus.Closed ||
                                        market.ExpectedResolutionAt == null || market.ExpectedResolutionAt > now)))
                         orderby occurrence.LastAttemptAt, occurrence.LocalDayEnd, occurrence.CityCode
                         select new
                         {
                             occurrence.Id, occurrence.CityCode, occurrence.TargetDate, occurrence.Latitude,
                             occurrence.Longitude, occurrence.Elevation, occurrence.TimeZoneId, occurrence.CellSelection
                         })
            .Take(settings.MaximumOccurrencesPerCycle).ToListAsync(cancellationToken);
        if (due.Count == 0) return new NaturalWeatherSettlementResult(true, true, 0, 0, 0, 0, 0);

        var adminId = await NaturalMarketOperations.FindAutomationAdminAsync(db, cancellationToken);
        var observed = 0;
        var resolved = 0;
        var stalled = 0;
        var retried = 0;
        var failed = 0;
        foreach (var occurrence in due)
        {
            try
            {
                if (!adminId.HasValue)
                {
                    failed++;
                    var retry = await ScheduleRetryAsync(occurrence.Id,
                        "A seeded, active administrator is required for automated resolution.", settings, cancellationToken);
                    if (retry.Scheduled) retried++;
                    if (retry.Stalled) stalled++;
                    continue;
                }

                var location = new NaturalWeatherLocation(occurrence.Latitude, occurrence.Longitude, occurrence.Elevation,
                    occurrence.TimeZoneId, occurrence.CellSelection);
                NaturalTemperatureFetchResult settlement;
                try { settlement = await weather.FetchSettlementAsync(location, occurrence.TargetDate, cancellationToken); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    settlement = NaturalTemperatureFetchResult.Retryable($"{weather.Name} settlement failed: {exception.Message}");
                }

                if (!settlement.IsAvailable)
                {
                    var retry = await ScheduleRetryAsync(occurrence.Id,
                        settlement.RetryableError ?? "The confirmed settlement reading is unavailable.", settings, cancellationToken);
                    if (retry.Scheduled) retried++;
                    if (retry.Stalled) stalled++;
                    continue;
                }

                var outcome = await PersistResolutionAsync(occurrence.Id, adminId.Value, settlement, settings, cancellationToken);
                if (outcome == ResolutionOutcome.Created) { observed++; resolved++; }
                else if (outcome == ResolutionOutcome.Retry) retried++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Weather settlement failed for occurrence {OccurrenceId}", occurrence.Id);
                var retry = await ScheduleRetryAsync(occurrence.Id, exception.Message, settings, cancellationToken);
                if (retry.Scheduled) retried++;
                if (retry.Stalled) stalled++;
            }
        }

        return new NaturalWeatherSettlementResult(true, true, observed, resolved, stalled, retried, failed);
    }

    internal enum ResolutionOutcome { Created, Retry, AlreadyDone }

    private async Task<ResolutionOutcome> PersistResolutionAsync(
        Guid occurrenceId,
        Guid adminId,
        NaturalTemperatureFetchResult settlement,
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var occurrence = await LoadOccurrenceForUpdateAsync(occurrenceId, cancellationToken);
            if (occurrence is null || occurrence.Status == NaturalOccurrenceStatus.Resolved)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            var now = clock.GetUtcNow().ToUniversalTime();
            if (occurrence.NextAttemptAt is { } nextAttemptAt && nextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            if (now < occurrence.LocalDayEnd)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            if (settlement.Forecast!.TargetDate != occurrence.TargetDate)
                return await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The settlement reading does not describe the traded target date.", settings, now, cancellationToken);

            if (!await AdminActors.IsActivePlatformAdminAsync(db, adminId, cancellationToken))
                return await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The configured automation actor is no longer an active administrator.", settings, now, cancellationToken);

            var links = await db.NaturalWeatherMarkets.Where(x => x.OccurrenceId == occurrence.Id)
                .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
            if (links.Count != NaturalWeatherPlanner.Kinds.Count ||
                links.Select(link => link.Kind).Distinct().Count() != NaturalWeatherPlanner.Kinds.Count)
                throw new DomainException("A weather occurrence must own exactly one market per question.");

            var markets = new List<Market>(links.Count);
            foreach (var link in links)
            {
                await MarketTransactionLock.AcquireAsync(db, link.MarketId, cancellationToken);
                markets.Add(await MarketTransactionLock.LoadMarketAsync(db, link.MarketId, cancellationToken)
                    ?? throw new DomainException("A weather market was not found."));
            }

            if (markets.Any(market => market.Status != MarketStatus.Closed))
                return await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    $"Both markets must be closed before resolution; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.",
                    settings, now, cancellationToken);
            if (markets.Any(market => market.ExpectedResolutionAt is null || now < market.ExpectedResolutionAt.Value))
                return await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The published settlement boundary has not elapsed for every market.", settings, now, cancellationToken);
            if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId), cancellationToken))
                return await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "An existing resolution for one of the markets requires administrator review.", settings, now, cancellationToken);

            var method = ValidateResolutionProviderIdentity(markets[0].SourceProvider, weather.Name);
            var actualMaximum = settlement.Forecast.MaximumCelsius;
            var actualMinimum = settlement.Forecast.MinimumCelsius;
            occurrence.RecordActual(actualMaximum, actualMinimum, settlement.SourceUrl, settlement.VerificationSourceUrl, now);
            // The actual reading is compared unrounded; only the published threshold was ever rounded.
            var maximumYes = NaturalWeatherResolver.MaximumYes(actualMaximum, occurrence.MaximumThresholdCelsius);
            var minimumYes = NaturalWeatherResolver.MinimumYes(actualMinimum, occurrence.MinimumThresholdCelsius);
            var resolutionMarketIds = markets.Select(x => x.Id).ToArray();
            var groupOutcomes = await db.Outcomes.Where(x => resolutionMarketIds.Contains(x.MarketId))
                .OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
            now = clock.GetUtcNow().ToUniversalTime();
            var evidenceJson = JsonSerializer.Serialize(new
            {
                Family = "natural-weather",
                occurrence.Provider,
                occurrence.CityCode,
                TargetDate = occurrence.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                occurrence.TimeZoneId,
                occurrence.LocalDayStart,
                occurrence.LocalDayEnd,
                occurrence.Latitude,
                occurrence.Longitude,
                occurrence.Elevation,
                occurrence.CellSelection,
                occurrence.TemperatureUnit,
                occurrence.EnsembleModel,
                occurrence.ForecastMaximumCelsius,
                occurrence.ForecastMinimumCelsius,
                occurrence.MaximumThresholdCelsius,
                occurrence.MinimumThresholdCelsius,
                occurrence.MaximumRawProbabilityBps,
                occurrence.MaximumBaseProbabilityBps,
                occurrence.MinimumRawProbabilityBps,
                occurrence.MinimumBaseProbabilityBps,
                ProbabilitySource = occurrence.ProbabilitySource.ToString(),
                FallbackReason = occurrence.FallbackReason.ToString(),
                occurrence.FallbackDetail,
                occurrence.EnsembleMembers,
                ActualMaximumCelsius = actualMaximum,
                ActualMinimumCelsius = actualMinimum,
                ResolvedLatitude = settlement.Forecast.ResolvedLatitude,
                ResolvedLongitude = settlement.Forecast.ResolvedLongitude,
                ResolvedElevation = settlement.Forecast.ResolvedElevation,
                MaximumResult = maximumYes,
                MinimumResult = minimumYes,
                PrimarySourceUrl = settlement.SourceUrl,
                VerificationSourceUrl = settlement.VerificationSourceUrl,
                Confirmations = 2,
                ResolvedAt = now
            });

            foreach (var link in links)
            {
                var market = markets.Single(candidate => candidate.Id == link.MarketId);
                var outcomes = groupOutcomes.Where(x => x.MarketId == market.Id).ToList();
                if (outcomes.Count != 2 || outcomes.All(x => x.Slug != "yes") || outcomes.All(x => x.Slug != "no"))
                    throw new DomainException("A weather market must expose exactly the yes and no outcomes.");
                var yes = link.Kind == NaturalWeatherMarketKind.MaximumTemperature ? maximumYes : minimumYes;
                var winner = outcomes.Single(x => x.Slug == (yes ? "yes" : "no"));
                var resolution = MarketResolution.Propose(market.Id, method, winner.Id, adminId, evidenceJson,
                    settlement.SourceUrl, now);
                foreach (var outcome in outcomes)
                    resolution.AddPayout(outcome.Id, outcome.Id == winner.Id ? MarketConstants.PayoutAtoms : 0);
                resolution.Confirm(now);
                db.MarketResolutions.Add(resolution);
                market.BeginResolving(now);
                link.MarkResolved(resolution.Id, yes, now);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
                    RealtimePayloadJson.Serialize(new
                    {
                        MarketId = market.Id,
                        ResolutionId = resolution.Id,
                        Automated = true,
                        Family = "natural-weather",
                        Kind = link.Kind.ToString(),
                        WinningOutcomeSlug = winner.Slug,
                        ActualMaximumCelsius = actualMaximum,
                        ActualMinimumCelsius = actualMinimum,
                        Status = market.Status.ToString()
                    }), now));
            }

            occurrence.MarkResolved(maximumYes, minimumYes, evidenceJson, now);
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
        if (marketIdentity is not ("openmeteo" or "mock") ||
            !string.Equals(marketIdentity, configuredIdentity, StringComparison.Ordinal))
            throw new DomainException(
                "Weather provider identity must exactly match the market source; mock data is valid only for an explicitly mock market.");
        return marketIdentity == "openmeteo" ? ResolutionMethod.OpenMeteoTemperature : ResolutionMethod.MockOpenMeteoTemperature;
    }

    private sealed record RetryScheduleResult(bool Scheduled, bool Stalled);

    private async Task<RetryScheduleResult> ScheduleRetryAsync(
        Guid occurrenceId,
        string error,
        NaturalWeatherSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var occurrence = await LoadOccurrenceForUpdateAsync(occurrenceId, cancellationToken);
            var now = clock.GetUtcNow().ToUniversalTime();
            if (occurrence is null || occurrence.Status == NaturalOccurrenceStatus.Resolved ||
                occurrence.NextAttemptAt is { } nextAttemptAt && nextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return new RetryScheduleResult(false, false);
            }

            occurrence.MarkAwaitingObservation(now);
            occurrence.ScheduleRetry(error, now.Add(settings.SettlementRetryInterval), now);
            var stalled = false;
            // The configured retry budget is the boundary between "the provider is late" and "a human must look".
            if (occurrence.Attempts >= settings.SettlementMaximumRetries && occurrence.Status != NaturalOccurrenceStatus.Stalled)
            {
                occurrence.MarkStalled(now);
                stalled = true;
                logger.LogWarning(
                    "Weather occurrence {OccurrenceId} ({City} {TargetDate:yyyy-MM-dd}) exhausted {Attempts} settlement attempts and needs manual review; it is never voided automatically.",
                    occurrence.Id, occurrence.CityCode, occurrence.TargetDate, occurrence.Attempts);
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

    private async Task<ResolutionOutcome> ScheduleRetryInTransactionAsync(
        NaturalWeatherOccurrence occurrence,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        string error,
        NaturalWeatherSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        occurrence.MarkAwaitingObservation(now);
        occurrence.ScheduleRetry(error, now.Add(settings.SettlementRetryInterval), now);
        if (occurrence.Attempts >= settings.SettlementMaximumRetries) occurrence.MarkStalled(now);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return ResolutionOutcome.Retry;
    }

    private string ProviderLabel() => weather.Name == "openmeteo"
        ? "Open-Meteo (forecast, ensemble и historical-forecast API)"
        : $"{weather.Name} (тестовый источник)";

    private Task<NaturalWeatherOccurrence?> LoadOccurrenceForUpdateAsync(Guid occurrenceId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.NaturalWeatherOccurrences.FromSqlInterpolated(
                    $"SELECT * FROM natural_weather_occurrences WHERE \"Id\" = {occurrenceId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.NaturalWeatherOccurrences.SingleOrDefaultAsync(x => x.Id == occurrenceId, cancellationToken);
}
