using PredictionMarket.Infrastructure.Administration;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Owns the earthquake family end to end: catalogue ingestion, monthly provisioning, lifecycle, the early record of a
/// met condition, and resolution from a re-read of the complete period.
/// </summary>
internal sealed class EfNaturalEarthquakeAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    INaturalEarthquakeProvider catalogue,
    INaturalCountryLocator locator,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfNaturalEarthquakeAutomationService> logger) : INaturalEarthquakeAutomationService
{
    private const string IngestionAdvisoryLockName = "prediction-market:natural-earthquake-ingestion:v1";
    private const string MarketAdvisoryLockName = "prediction-market:natural-earthquake-market:v1";

    /// <summary>
    /// How many times a window may be halved when the catalogue refuses it for exceeding its result limit. A month
    /// split six times reaches roughly twelve hours, which is far below any plausible cap.
    /// </summary>
    private const int MaximumWindowSplitDepth = 6;

    /// <summary>The catalogue reports truncation rather than data, and the caller has to narrow the window itself.</summary>
    private const string TruncationMarker = "must be split";

    // ---------------------------------------------------------------- ingestion

    public async Task<NaturalEarthquakeIngestionResult> RunIngestionCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = NaturalEarthquakeSettings.Read(configuration);
        if (!settings.Enabled) return new NaturalEarthquakeIngestionResult(false, false, 0, 0, 0, 0);

        var now = clock.GetUtcNow().ToUniversalTime();
        var period = NaturalEarthquakePlanner.Describe(now, settings.FinalSettlementDelay, settings.HistoryMonths);
        // The history window plus the month currently being traded. The open month is never final, so it is refreshed
        // on its own cadence instead of being treated as complete.
        var windows = NaturalEarthquakePlanner.HistoryMonthStarts(period).Append(period.PeriodStart).ToArray();

        // The due check runs without the cross-worker lock and the catalogue is read before it is taken. Two workers
        // may fetch the same immutable window, but only one persists it; the winner re-checks the ledger under the
        // lock. Holding a pooled connection through provider I/O is exactly what this ordering avoids.
        var due = await LoadDueWindowsAsync(settings, windows, now, cancellationToken);
        if (due.Count == 0) return new NaturalEarthquakeIngestionResult(true, true, 0, 0, 0, 0);

        var snapshots = new List<WindowSnapshot>(due.Count);
        foreach (var windowStart in due)
            snapshots.Add(new WindowSnapshot(windowStart, clock.GetUtcNow(),
                await FetchWindowAsync(windowStart, windowStart.AddMonths(1), settings, cancellationToken)));

        if (!await CycleAdvisoryLock.TryAcquireAsync(db, IngestionAdvisoryLockName, cancellationToken))
        {
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
            return new NaturalEarthquakeIngestionResult(true, false, 0, 0, 0, 0);
        }

        try
        {
            return await PersistSnapshotsAsync(settings, windows, snapshots, cancellationToken);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, IngestionAdvisoryLockName);
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
        }
    }

    private sealed record WindowSnapshot(DateTimeOffset WindowStart, DateTimeOffset ReadStartedAt, NaturalEarthquakeFetchResult Fetch);

    private async Task<List<DateTimeOffset>> LoadDueWindowsAsync(
        NaturalEarthquakeSettings settings,
        IReadOnlyList<DateTimeOffset> windows,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ledger = await db.NaturalEarthquakeIngestions.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.GeoVersion == locator.GeoVersion &&
                        x.MinimumMagnitude == settings.MinimumMagnitude && windows.Contains(x.WindowStart))
            .ToDictionaryAsync(x => x.WindowStart, cancellationToken);
        var due = new List<DateTimeOffset>();
        foreach (var windowStart in windows)
        {
            if (due.Count >= settings.MaximumWindowsPerCycle) break;
            if (!ledger.TryGetValue(windowStart, out var row) || IsIngestionDue(row, now, settings)) due.Add(windowStart);
        }

        return due;
    }

    private async Task<NaturalEarthquakeIngestionResult> PersistSnapshotsAsync(
        NaturalEarthquakeSettings settings,
        IReadOnlyList<DateTimeOffset> windows,
        IReadOnlyList<WindowSnapshot> snapshots,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var ledger = await LoadIngestionLedgerAsync(settings, windows, now, cancellationToken);
        var fetched = 0;
        var stored = 0;
        var completed = 0;
        var failed = 0;
        foreach (var (windowStart, readStartedAt, fetch) in snapshots)
        {
            var row = ledger[windowStart];
            // Re-checked under the lock: another worker may have persisted this window while we were reading.
            if (!IsIngestionDue(row, now, settings) || row.LastSuccessAt > readStartedAt) continue;

            fetched++;
            try
            {
                if (!fetch.IsAvailable)
                {
                    failed++;
                    await RecordIngestionFailureAsync(row.Id, fetch.RetryableError ?? "The catalogue window is unavailable.",
                        settings, cancellationToken);
                    continue;
                }

                if (fetch.UnreadableRows > 0)
                {
                    logger.LogWarning(
                        "Earthquake window {Window} returned {Count} row(s) that could not be read; they are never counted.",
                        windowStart, fetch.UnreadableRows);
                    // An ended window becomes frozen history behind published thresholds. Never complete it from a
                    // read that may be missing a quake; retry instead. An open window is still refreshed later.
                    if (row.WindowEnd <= now)
                    {
                        failed++;
                        await RecordIngestionFailureAsync(row.Id,
                            $"The catalogue returned {fetch.UnreadableRows} row(s) that could not be read; the ended window is not completed.",
                            settings, cancellationToken);
                        continue;
                    }
                }
                var outcome = await PersistWindowAsync(row.Id, fetch.Readings!, readStartedAt, fetch.UnreadableRows == 0,
                    settings, cancellationToken);
                stored += outcome.Stored;
                if (outcome.Completed) completed++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Earthquake ingestion failed for window {Window}", windowStart);
                await RecordIngestionFailureAsync(row.Id, exception.Message, settings, cancellationToken);
            }
        }

        return new NaturalEarthquakeIngestionResult(true, true, fetched, stored, completed, failed);
    }

    /// <summary>
    /// Reads one window, halving it when the catalogue refuses the request for exceeding its result limit. Without this
    /// a single unusually busy month would be permanently unreadable and the history could never become complete.
    /// </summary>
    private async Task<NaturalEarthquakeFetchResult> FetchWindowAsync(
        DateTimeOffset startInclusive,
        DateTimeOffset endExclusive,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken,
        int depth = 0)
    {
        NaturalEarthquakeFetchResult fetch;
        try
        {
            fetch = await catalogue.FetchWindowAsync(startInclusive, endExclusive, settings.MinimumMagnitude, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return NaturalEarthquakeFetchResult.Retryable(
                $"{catalogue.Name} catalogue failed for {startInclusive:O}..{endExclusive:O}: {exception.Message}");
        }

        if (fetch.IsAvailable || depth >= MaximumWindowSplitDepth || !IsTruncated(fetch)) return fetch;
        var midpoint = startInclusive + (endExclusive - startInclusive) / 2;
        if (midpoint <= startInclusive || midpoint >= endExclusive) return fetch;
        var first = await FetchWindowAsync(startInclusive, midpoint, settings, cancellationToken, depth + 1);
        if (!first.IsAvailable) return first;
        var second = await FetchWindowAsync(midpoint, endExclusive, settings, cancellationToken, depth + 1);
        if (!second.IsAvailable) return second;
        return NaturalEarthquakeFetchResult.Available([.. first.Readings!, .. second.Readings!], first.SourceUrl,
            second.SourceUrl, first.UnreadableRows + second.UnreadableRows);
    }

    private static bool IsTruncated(NaturalEarthquakeFetchResult fetch) =>
        fetch.RetryableError?.Contains(TruncationMarker, StringComparison.Ordinal) == true ||
        fetch.RetryableError?.Contains("result limit", StringComparison.Ordinal) == true;

    /// <summary>The confirmed counterpart of <see cref="FetchWindowAsync"/>, with the same splitting behaviour.</summary>
    private async Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(
        DateTimeOffset startInclusive,
        DateTimeOffset endExclusive,
        decimal minimumMagnitude,
        CancellationToken cancellationToken,
        int depth = 0)
    {
        NaturalEarthquakeFetchResult fetch;
        try
        {
            fetch = await catalogue.FetchConfirmedWindowAsync(startInclusive, endExclusive, minimumMagnitude, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return NaturalEarthquakeFetchResult.Retryable(
                $"{catalogue.Name} confirmed catalogue failed for {startInclusive:O}..{endExclusive:O}: {exception.Message}");
        }

        if (fetch.IsAvailable || depth >= MaximumWindowSplitDepth || !IsTruncated(fetch)) return fetch;
        var midpoint = startInclusive + (endExclusive - startInclusive) / 2;
        if (midpoint <= startInclusive || midpoint >= endExclusive) return fetch;
        var first = await FetchConfirmedWindowAsync(startInclusive, midpoint, minimumMagnitude, cancellationToken, depth + 1);
        if (!first.IsAvailable) return first;
        var second = await FetchConfirmedWindowAsync(midpoint, endExclusive, minimumMagnitude, cancellationToken, depth + 1);
        if (!second.IsAvailable) return second;
        return NaturalEarthquakeFetchResult.Available([.. first.Readings!, .. second.Readings!], first.SourceUrl,
            second.VerificationSourceUrl, first.UnreadableRows + second.UnreadableRows);
    }

    private static bool IsIngestionDue(NaturalEarthquakeIngestion row, DateTimeOffset now, NaturalEarthquakeSettings settings)
    {
        if (row.NextAttemptAt is { } nextAttemptAt && now < nextAttemptAt) return false;
        if (!row.IsComplete) return row.WindowEnd > now
            // The open window keeps receiving quakes, so it is refreshed on a cadence rather than once.
            ? row.LastSuccessAt is not { } lastSuccessAt || now >= lastSuccessAt.Add(settings.OpenWindowRefresh)
            : true;
        return false;
    }

    private async Task<Dictionary<DateTimeOffset, NaturalEarthquakeIngestion>> LoadIngestionLedgerAsync(
        NaturalEarthquakeSettings settings,
        IReadOnlyList<DateTimeOffset> windows,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var existing = await db.NaturalEarthquakeIngestions
            .Where(x => x.Provider == catalogue.Name && x.GeoVersion == locator.GeoVersion &&
                        x.MinimumMagnitude == settings.MinimumMagnitude && windows.Contains(x.WindowStart))
            .ToDictionaryAsync(x => x.WindowStart, cancellationToken);
        var created = false;
        foreach (var windowStart in windows)
        {
            if (existing.ContainsKey(windowStart)) continue;
            var row = NaturalEarthquakeIngestion.Create(catalogue.Name, windowStart, windowStart.AddMonths(1),
                settings.MinimumMagnitude, locator.GeoVersion, now);
            db.NaturalEarthquakeIngestions.Add(row);
            existing[windowStart] = row;
            created = true;
        }

        if (!created) return existing;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return existing;
        }
        catch (DbUpdateException)
        {
            // A concurrent worker created the same ledger rows; the unique index is the arbiter and we re-read.
            db.ChangeTracker.Clear();
            return await db.NaturalEarthquakeIngestions
                .Where(x => x.Provider == catalogue.Name && x.GeoVersion == locator.GeoVersion &&
                            x.MinimumMagnitude == settings.MinimumMagnitude && windows.Contains(x.WindowStart))
                .ToDictionaryAsync(x => x.WindowStart, cancellationToken);
        }
    }

    private sealed record WindowPersistResult(int Stored, bool Completed);

    /// <summary>
    /// Stores every reading that falls inside a supported country. The provider event id deduplicates, so an
    /// overlapping re-read updates a revision instead of counting the quake again.
    /// </summary>
    private async Task<WindowPersistResult> PersistWindowAsync(
        Guid ingestionId,
        IReadOnlyList<NaturalEarthquakeReading> readings,
        DateTimeOffset readStartedAt,
        bool allRowsReadable,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var row = await db.NaturalEarthquakeIngestions.SingleAsync(x => x.Id == ingestionId, cancellationToken);
            var now = clock.GetUtcNow().ToUniversalTime();
            var located = readings
                .Select(reading => (Reading: reading, Country: locator.Locate(reading.Latitude, reading.Longitude)))
                .Where(pair => pair.Country is not null)
                .ToArray();
            var externalIds = located.Select(pair => pair.Reading.ExternalId).ToArray();
            var existing = await db.NaturalEarthquakeObservations
                .Where(x => x.Provider == catalogue.Name && (externalIds.Contains(x.ExternalId) ||
                    (x.WithdrawnAt == null && x.GeoVersion == locator.GeoVersion && x.Magnitude >= row.MinimumMagnitude &&
                     x.OccurredAt >= row.WindowStart && x.OccurredAt < row.WindowEnd)))
                .ToDictionaryAsync(x => x.ExternalId, StringComparer.Ordinal, cancellationToken);

            var stored = 0;
            foreach (var (reading, country) in located)
            {
                try
                {
                    if (existing.TryGetValue(reading.ExternalId, out var observation))
                    {
                        observation.ApplyRevision(country!, reading.OccurredAt, reading.Magnitude, reading.Latitude,
                            reading.Longitude, reading.DepthKm, reading.Place, reading.SourceUpdatedAt, locator.GeoVersion, now);
                    }
                    else
                    {
                        db.NaturalEarthquakeObservations.Add(NaturalEarthquakeObservation.Create(catalogue.Name,
                            reading.ExternalId, country!, reading.OccurredAt, reading.Magnitude, reading.Latitude,
                            reading.Longitude, reading.DepthKm, reading.Place, reading.SourceUpdatedAt,
                            locator.GeoVersion, now));
                    }

                    stored++;
                }
                catch (DomainException exception)
                {
                    logger.LogWarning("Earthquake {ExternalId} was rejected and stored no observation: {Reason}",
                        reading.ExternalId, exception.Message);
                }
            }

            // A window is only recorded as read when every in-country reading was stored. Completing a partial apply
            // would let a later count or median be computed from a missing event.
            if (stored != located.Length)
            {
                row.RecordFailure(
                    $"Stored {stored} of {located.Length} in-country readings; the window stays incomplete so a later count cannot be computed from a partial apply.",
                    now.Add(settings.RetryDelay), now);
            }
            else
            {
                if (allRowsReadable)
                {
                    var observedIds = externalIds.ToHashSet(StringComparer.Ordinal);
                    foreach (var previous in existing.Values)
                        if (!observedIds.Contains(previous.ExternalId) && previous.UpdatedAt <= readStartedAt)
                            previous.Withdraw(now);
                }
                row.RecordSuccess(stored, now, readStartedAt);
            }
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return new WindowPersistResult(stored, row.IsComplete);
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task RecordIngestionFailureAsync(
        Guid ingestionId,
        string error,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var row = await db.NaturalEarthquakeIngestions.SingleOrDefaultAsync(x => x.Id == ingestionId, cancellationToken);
        if (row is null) return;
        var now = clock.GetUtcNow().ToUniversalTime();
        row.RecordFailure(error, now.Add(settings.RetryDelay), now);
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    // ---------------------------------------------------------------- market cycle

    public async Task<NaturalEarthquakeCycleResult> RunMarketCycleAsync(CancellationToken cancellationToken = default)
    {
        // The provider-free close pass runs even while the family is disabled: switching automation off must never
        // strand participant exposure in Open or Closing.
        var enabled = configuration.GetValue("NaturalEarthquake:Enabled", false);
        if (!await CycleAdvisoryLock.TryAcquireAsync(db, MarketAdvisoryLockName, cancellationToken))
        {
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
            return new NaturalEarthquakeCycleResult(enabled, false, 0, 0, 0, 0, 0, 0, 0);
        }

        ClosePassResult close;
        try
        {
            close = await CloseDueMarketsAsync(cancellationToken);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, MarketAdvisoryLockName);
            await NaturalMarketOperations.CloseCycleConnectionAsync(db);
        }

        if (!enabled) return new NaturalEarthquakeCycleResult(false, true, 0, close.Closed, 0, 0, 0, 0, close.Failed);

        var settings = NaturalEarthquakeSettings.Read(configuration);
        var provisioning = await ProvisionCurrentMonthAsync(settings, cancellationToken);
        var conditions = await RecordMetConditionsAsync(settings, cancellationToken);
        var resolution = await ResolveDueOccurrencesAsync(settings, cancellationToken);
        return new NaturalEarthquakeCycleResult(true, true, provisioning.Created, close.Closed, conditions.Recorded,
            resolution.Resolved, resolution.Stalled, resolution.Retried,
            close.Failed + provisioning.Failed + conditions.Failed + resolution.Failed);
    }

    private sealed record ClosePassResult(int Closed, int Failed);

    private async Task<ClosePassResult> CloseDueMarketsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await (from link in db.NaturalEarthquakeMarkets.AsNoTracking()
                         join market in db.Markets.AsNoTracking() on link.MarketId equals market.Id
                         where market.Template == MarketTemplate.NaturalEarthquake && market.ClosesAt <= now &&
                               (market.Status == MarketStatus.Open || market.Status == MarketStatus.Suspended ||
                                market.Status == MarketStatus.Closing)
                         orderby market.ClosesAt, market.Id
                         select market.Id).Take(200).ToListAsync(cancellationToken);
        var closed = 0;
        var failed = 0;
        foreach (var marketId in due)
        {
            try
            {
                if (await NaturalMarketOperations.CloseTradeableMarketAsync(db, orderCommands, marketId,
                        NaturalEarthquakePlanner.AutomationKeyPrefix, now, cancellationToken)) closed++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Earthquake market {MarketId} could not be closed; it stays non-tradeable and retries",
                    marketId);
            }
        }

        return new ClosePassResult(closed, failed);
    }

    // ---------------------------------------------------------------- provisioning

    private sealed record ProvisioningPassResult(int Created, int Failed);

    private async Task<ProvisioningPassResult> ProvisionCurrentMonthAsync(
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var period = NaturalEarthquakePlanner.TryPlanCurrent(now, settings.CreationGrace, settings.FinalSettlementDelay,
            settings.HistoryMonths);
        if (period is null) return new ProvisioningPassResult(0, 0);

        var countries = await db.NaturalEarthquakeCountries.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Code)
            .ToListAsync(cancellationToken);
        if (countries.Count == 0) return new ProvisioningPassResult(0, 0);

        var existing = await db.NaturalEarthquakeOccurrences.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.PeriodStart == period.PeriodStart)
            .Select(x => x.CountryCode)
            .ToListAsync(cancellationToken);
        var missing = countries.Where(country => !existing.Contains(country.Code) && locator.Supports(country.Code)).ToList();
        foreach (var unsupported in countries.Where(country => !locator.Supports(country.Code)))
            logger.LogWarning(
                "Earthquake country {Country} is active but boundary dataset {GeoVersion} cannot classify it, so no market is created.",
                unsupported.Code, locator.GeoVersion);
        if (missing.Count == 0) return new ProvisioningPassResult(0, 0);

        var historyComplete = await IsHistoryCompleteAsync(period, settings, cancellationToken);
        if (!historyComplete)
            logger.LogWarning(
                "Earthquake history for {HistoryStart:yyyy-MM}..{HistoryEnd:yyyy-MM} is incomplete; thresholds fall back to the last successful calculation or the configured default.",
                period.HistoryStart, period.HistoryEnd.AddMonths(-1));
        var history = historyComplete
            ? await LoadHistoryAsync(period, settings, cancellationToken)
            : new Dictionary<string, MonthlySeries>(StringComparer.Ordinal);

        var created = 0;
        var failed = 0;
        foreach (var country in missing.Take(settings.MaximumOccurrencesPerCycle))
        {
            try
            {
                var thresholds = await ResolveThresholdsAsync(country.Code, period, historyComplete, history, settings,
                    cancellationToken);
                // A country without a meaningful question is skipped, not failed: nothing is wrong with the platform.
                if (thresholds is null) continue;
                if (await TryCreateOccurrenceAsync(country, period, thresholds, settings, cancellationToken)) created++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Earthquake provisioning failed for {Country} {Period:yyyy-MM}", country.Code,
                    period.PeriodStart);
            }
        }

        return new ProvisioningPassResult(created, failed);
    }

    private async Task<bool> IsHistoryCompleteAsync(
        NaturalEarthquakePeriod period,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        var months = NaturalEarthquakePlanner.HistoryMonthStarts(period);
        var complete = await db.NaturalEarthquakeIngestions.AsNoTracking()
            .CountAsync(x => x.Provider == catalogue.Name && x.GeoVersion == locator.GeoVersion &&
                             x.MinimumMagnitude == settings.MinimumMagnitude && x.CompletedAt != null &&
                             months.Contains(x.WindowStart), cancellationToken);
        return complete == months.Count;
    }

    private sealed record MonthlySeries(decimal[] MaximumMagnitudes, int[] Counts);

    /// <summary>
    /// Buckets the stored catalogue into per-country monthly maxima and counts.
    /// <para>
    /// Bucketing happens in memory against explicit month boundaries rather than through a database date function, so
    /// the result cannot depend on a connection time zone.
    /// </para>
    /// </summary>
    private async Task<Dictionary<string, MonthlySeries>> LoadHistoryAsync(
        NaturalEarthquakePeriod period,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        var months = NaturalEarthquakePlanner.HistoryMonthStarts(period);
        var rows = await db.NaturalEarthquakeObservations.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.WithdrawnAt == null && x.GeoVersion == locator.GeoVersion &&
                        x.Magnitude >= settings.MinimumMagnitude &&
                        x.OccurredAt >= period.HistoryStart && x.OccurredAt < period.HistoryEnd)
            .Select(x => new { x.CountryCode, x.OccurredAt, x.Magnitude })
            .ToListAsync(cancellationToken);

        var series = new Dictionary<string, MonthlySeries>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!series.TryGetValue(row.CountryCode, out var country))
            {
                country = new MonthlySeries(new decimal[months.Count], new int[months.Count]);
                series[row.CountryCode] = country;
            }

            var index = MonthIndex(months, row.OccurredAt);
            if (index < 0) continue;
            country.Counts[index]++;
            if (row.Magnitude > country.MaximumMagnitudes[index]) country.MaximumMagnitudes[index] = row.Magnitude;
        }

        return series;
    }

    /// <summary>A month with no quake contributes a maximum magnitude of zero and a count of zero, never a gap.</summary>
    private static int MonthIndex(IReadOnlyList<DateTimeOffset> months, DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        var first = months[0];
        var index = (utc.Year - first.Year) * 12 + utc.Month - first.Month;
        return index >= 0 && index < months.Count ? index : -1;
    }

    private sealed record ResolvedThresholds(
        NaturalEarthquakeThresholds Values,
        NaturalThresholdSource Source,
        decimal[] MonthlyMaximumMagnitudes,
        int[] MonthlyCounts);

    /// <summary>
    /// Produces the thresholds a market is published with. History is used whenever it is complete. Otherwise the last
    /// successful calculation for the same country is reused, and only when none exists does the configured default
    /// apply. A fallback never overwrites the stored successful calculation it was derived from.
    /// </summary>
    private async Task<ResolvedThresholds?> ResolveThresholdsAsync(
        string countryCode,
        NaturalEarthquakePeriod period,
        bool historyIsComplete,
        IReadOnlyDictionary<string, MonthlySeries> history,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        if (historyIsComplete)
        {
            var series = history.TryGetValue(countryCode, out var stored)
                ? stored
                : new MonthlySeries(new decimal[period.HistoryMonths], new int[period.HistoryMonths]);
            var values = NaturalEarthquakeThresholds.FromHistory(series.MaximumMagnitudes, series.Counts);
            if (values is null)
            {
                logger.LogWarning(
                    "Earthquake markets for {Country} {Period:yyyy-MM} were not created: over {Months} month(s) the median magnitude or event count rounds to zero, so no meaningful question exists.",
                    countryCode, period.PeriodStart, period.HistoryMonths);
                return null;
            }

            return new ResolvedThresholds(values, NaturalThresholdSource.History, series.MaximumMagnitudes, series.Counts);
        }

        if (!settings.AllowFallbackThresholds)
        {
            logger.LogWarning(
                "Earthquake markets for {Country} {Period:yyyy-MM} were not created: the history is incomplete and fallback thresholds are disabled.",
                countryCode, period.PeriodStart);
            return null;
        }

        var lastKnownGood = await db.NaturalEarthquakeOccurrences.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.CountryCode == countryCode &&
                        x.GeoVersion == locator.GeoVersion && x.MinimumMagnitude == settings.MinimumMagnitude &&
                        x.HistoryMonths == period.HistoryMonths && x.PeriodStart < period.PeriodStart &&
                        x.MagnitudeThresholdSource == NaturalThresholdSource.History &&
                        x.CountThresholdSource == NaturalThresholdSource.History)
            .OrderByDescending(x => x.PeriodStart)
            .FirstOrDefaultAsync(cancellationToken);
        if (lastKnownGood is not null)
        {
            logger.LogWarning(
                "Earthquake thresholds for {Country} {Period:yyyy-MM} reuse the last successful calculation from {Source:yyyy-MM} because the catalogue is unavailable.",
                countryCode, period.PeriodStart, lastKnownGood.PeriodStart);
            return new ResolvedThresholds(
                new NaturalEarthquakeThresholds(lastKnownGood.CalculatedMagnitude, lastKnownGood.MagnitudeRawProbabilityBps,
                    lastKnownGood.MagnitudeBaseProbabilityBps, lastKnownGood.CalculatedCount,
                    lastKnownGood.CountRawProbabilityBps, lastKnownGood.CountBaseProbabilityBps),
                NaturalThresholdSource.LastKnownGood, [], []);
        }

        logger.LogWarning(
            "Earthquake thresholds for {Country} {Period:yyyy-MM} use the configured default because the catalogue is unavailable and no previous calculation exists.",
            countryCode, period.PeriodStart);
        var evenSplit = MarketConstants.ProbabilityBasisPoints / 2;
        return new ResolvedThresholds(
            new NaturalEarthquakeThresholds(settings.FallbackMagnitude, evenSplit, evenSplit, settings.FallbackCount,
                evenSplit, evenSplit),
            NaturalThresholdSource.Default, [], []);
    }

    private async Task<bool> TryCreateOccurrenceAsync(
        NaturalEarthquakeCountry country,
        NaturalEarthquakePeriod period,
        ResolvedThresholds thresholds,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            // Provisioning can overlap after the close-cycle lock is released. Serialize creators on the existing
            // maker row before re-reading the clock and identities; a waiting creator must see the winner's commit.
            var marketMaker = await NaturalMarketOperations.LockFirstMarketMakerAsync(db, cancellationToken)
                ?? throw new DomainException("Seeded system market-maker account is required for natural-market automation.");
            var coverage = db.Database.IsNpgsql()
                ? db.NaturalEarthquakeCountries.FromSqlInterpolated($"SELECT * FROM natural_earthquake_countries WHERE \"Id\" = {country.Id} FOR SHARE")
                : db.NaturalEarthquakeCountries.Where(x => x.Id == country.Id);
            if ((await coverage.AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault()?.IsActive != true)
                return false;
            // The clock is re-read inside the transaction so a slow catalogue read cannot open a month whose creation
            // grace has already expired.
            var creationNow = clock.GetUtcNow().ToUniversalTime();
            if (creationNow >= period.PeriodStart + settings.CreationGrace)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            if (await db.NaturalEarthquakeOccurrences.AnyAsync(x => x.Provider == catalogue.Name &&
                    x.CountryCode == country.Code && x.PeriodStart == period.PeriodStart, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            // History completeness is re-read under the creation transaction. A window that finished after the outer
            // pass decided on a fallback must not freeze LastKnownGood or Default for the month.
            if (thresholds.Source != NaturalThresholdSource.History &&
                await IsHistoryCompleteAsync(period, settings, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }

            var eventSlug = NaturalEarthquakePlanner.EventSlug(catalogue.Name, country.Code, period.PeriodStart);
            if (await db.Events.AnyAsync(x => x.Slug == eventSlug, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                throw new DomainException(
                    $"Earthquake markets for {country.Code} {period.PeriodStart:yyyy-MM} cannot be created because event slug {eventSlug} is already taken.");
            }

            var category = await NaturalMarketOperations.EnsureCategoryAsync(db, cancellationToken);
            var occurrence = NaturalEarthquakeOccurrence.Create(catalogue.Name, country.Code, period.PeriodStart,
                period.PeriodEnd, thresholds.Values.CalculatedMagnitude, thresholds.Values.CalculatedCount,
                thresholds.Values.MagnitudeRawProbabilityBps, thresholds.Values.MagnitudeBaseProbabilityBps,
                thresholds.Values.CountRawProbabilityBps, thresholds.Values.CountBaseProbabilityBps, thresholds.Source,
                thresholds.Source, period.HistoryStart, period.HistoryEnd, period.HistoryMonths,
                settings.MinimumMagnitude, locator.GeoVersion, JsonSerializer.Serialize(thresholds.MonthlyMaximumMagnitudes),
                JsonSerializer.Serialize(thresholds.MonthlyCounts), creationNow);

            var predictionEvent = PredictionEvent.Create(category.Id, eventSlug,
                NaturalMarketCopy.EarthquakeEventTitle(country.LocativePhraseRu, period.PeriodStart),
                NaturalMarketCopy.EarthquakeEventDescription(country.LocativePhraseRu, period.PeriodStart,
                    thresholds.Values.CalculatedMagnitude, thresholds.Values.CalculatedCount, settings.MinimumMagnitude),
                creationNow);
            predictionEvent.Update(predictionEvent.Title, predictionEvent.Description, null, period.PeriodStart, creationNow);
            // Both questions describe the same country-month occurrence and settle on their own evidence.
            predictionEvent.ConfigureGrouping(MarketGrouping.Independent,
                NaturalEarthquakePlanner.SeriesKey(catalogue.Name, country.Code), creationNow);
            db.Events.Add(predictionEvent);
            db.NaturalEarthquakeOccurrences.Add(occurrence);

            foreach (var kind in NaturalEarthquakePlanner.Kinds)
            {
                var threshold = kind == NaturalEarthquakeMarketKind.MaximumMagnitude
                    ? thresholds.Values.CalculatedMagnitude
                    : thresholds.Values.CalculatedCount;
                var rawBps = kind == NaturalEarthquakeMarketKind.MaximumMagnitude
                    ? thresholds.Values.MagnitudeRawProbabilityBps
                    : thresholds.Values.CountRawProbabilityBps;
                var yesBps = kind == NaturalEarthquakeMarketKind.MaximumMagnitude
                    ? thresholds.Values.MagnitudeBaseProbabilityBps
                    : thresholds.Values.CountBaseProbabilityBps;
                var market = Market.Create(predictionEvent.Id,
                    NaturalEarthquakePlanner.MarketSlug(catalogue.Name, country.Code, period.PeriodStart, kind),
                    NaturalMarketCopy.EarthquakeMarketTitle(kind, country.LocativePhraseRu, period.PeriodStart, threshold),
                    NaturalMarketCopy.EarthquakeMarketRules(kind, country.NameEn, country.LocativePhraseRu, period.PeriodStart,
                        period.PeriodEnd, period.ExpectedResolutionAt, threshold, settings.MinimumMagnitude,
                        period.HistoryMonths, period.HistoryStart, period.HistoryEnd, rawBps, yesBps, thresholds.Source,
                        locator.GeoVersion, ProviderLabel()),
                    MarketTemplate.NaturalEarthquake, creationNow, period.PeriodEnd, creationNow);
                market.ConfigureNaturalEarthquake(catalogue.Name,
                    NaturalEarthquakePlanner.OccurrenceKey(country.Code, period.PeriodStart), period.ExpectedResolutionAt);
                market.AddOutcome("yes", NaturalMarketCopy.OutcomeTitle(true), yesBps, 0);
                market.AddOutcome("no", NaturalMarketCopy.OutcomeTitle(false),
                    MarketConstants.ProbabilityBasisPoints - yesBps, 1);
                market.Open(creationNow);
                db.Markets.Add(market);
                NaturalMarketOperations.AddMarketInfrastructure(db, market, marketMaker.Id,
                    $"Natural earthquake collateral {market.Id}", creationNow);
                db.NaturalEarthquakeMarkets.Add(NaturalEarthquakeMarket.Create(occurrence.Id, market.Id, kind, creationNow));
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.created", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    AutomationKey = NaturalEarthquakePlanner.AutomationKey(catalogue.Name, country.Code, period.PeriodStart, kind),
                    Family = "natural-earthquake",
                    Kind = kind.ToString(),
                    Country = country.Code,
                    Threshold = threshold,
                    ThresholdSource = thresholds.Source.ToString(),
                    RawProbabilityBps = rawBps,
                    BaseProbabilityBps = yesBps,
                    OpensAt = market.OpensAt,
                    ClosesAt = market.ClosesAt,
                    ExpectedResolutionAt = period.ExpectedResolutionAt,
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

    // ---------------------------------------------------------------- met conditions

    private sealed record ConditionPassResult(int Recorded, int Failed);

    /// <summary>
    /// Records that a market's Yes answer has already been determined during the traded month. This publishes the fact
    /// without paying out: the complete period is still re-read at the resolution boundary, so a single unconfirmed
    /// catalogue reading can never settle a market.
    /// </summary>
    private async Task<ConditionPassResult> RecordMetConditionsAsync(
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var live = await db.NaturalEarthquakeOccurrences.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.Status != NaturalOccurrenceStatus.Resolved &&
                        x.PeriodStart <= now && x.PeriodEnd > now &&
                        (x.MagnitudeConditionMetAt == null || x.CountConditionMetAt == null))
            .OrderBy(x => x.CountryCode)
            .Take(settings.MaximumOccurrencesPerCycle)
            .Select(x => new
            {
                x.Id, x.CountryCode, x.PeriodStart, x.PeriodEnd, x.CalculatedMagnitude, x.CalculatedCount,
                x.MinimumMagnitude, x.GeoVersion, x.MagnitudeConditionMetAt, x.CountConditionMetAt
            })
            .ToListAsync(cancellationToken);

        var recorded = 0;
        var failed = 0;
        foreach (var occurrence in live)
        {
            try
            {
                // Cheap pre-check so a quiet month does not take the occurrence row lock. The write path re-reads
                // observations under that lock and first-write-wins, so a concurrent cycle cannot rewrite the trigger.
                var observations = await LoadPeriodObservationsAsync(occurrence.CountryCode, occurrence.GeoVersion,
                    occurrence.MinimumMagnitude, occurrence.PeriodStart, occurrence.PeriodEnd, cancellationToken);
                var magnitudeTrigger = occurrence.MagnitudeConditionMetAt is null
                    ? observations.FirstOrDefault(x => x.Magnitude >= occurrence.CalculatedMagnitude)
                    : null;
                var countTrigger = occurrence.CountConditionMetAt is null && observations.Count >= occurrence.CalculatedCount
                    ? observations[occurrence.CalculatedCount - 1]
                    : null;
                if (magnitudeTrigger is null && countTrigger is null) continue;

                recorded += await PersistConditionMetAsync(occurrence.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Earthquake condition tracking failed for occurrence {OccurrenceId}", occurrence.Id);
            }
        }

        return new ConditionPassResult(recorded, failed);
    }

    /// <summary>
    /// Persists an early determination under the occurrence row lock. Overlapping market cycles share no advisory lock
    /// once the close pass has finished, so this is what keeps the first recorded trigger stable.
    /// </summary>
    private async Task<int> PersistConditionMetAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            var occurrence = await LoadOccurrenceForUpdateAsync(occurrenceId, cancellationToken);
            var now = clock.GetUtcNow().ToUniversalTime();
            if (occurrence is null ||
                occurrence.Status == NaturalOccurrenceStatus.Resolved ||
                now < occurrence.PeriodStart ||
                now >= occurrence.PeriodEnd ||
                (occurrence.MagnitudeConditionMetAt is not null && occurrence.CountConditionMetAt is not null))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return 0;
            }

            var observations = await LoadPeriodObservationsAsync(occurrence.CountryCode, occurrence.GeoVersion,
                occurrence.MinimumMagnitude, occurrence.PeriodStart, occurrence.PeriodEnd, cancellationToken);
            var recorded = 0;
            if (occurrence.MagnitudeConditionMetAt is null)
            {
                var magnitudeTrigger = observations.FirstOrDefault(x => x.Magnitude >= occurrence.CalculatedMagnitude);
                if (magnitudeTrigger is not null)
                {
                    occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude,
                        magnitudeTrigger.OccurredAt, magnitudeTrigger.ExternalId, now);
                    recorded++;
                }
            }

            if (occurrence.CountConditionMetAt is null && observations.Count >= occurrence.CalculatedCount)
            {
                var countTrigger = observations[occurrence.CalculatedCount - 1];
                occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.EarthquakeCount, countTrigger.OccurredAt,
                    null, now);
                recorded++;
            }

            if (recorded > 0) await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return recorded;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private Task<List<PeriodObservation>> LoadPeriodObservationsAsync(
        string countryCode,
        string geoVersion,
        decimal minimumMagnitude,
        DateTimeOffset periodStart,
        DateTimeOffset periodEnd,
        CancellationToken cancellationToken) =>
        db.NaturalEarthquakeObservations.AsNoTracking()
            .Where(x => x.Provider == catalogue.Name && x.CountryCode == countryCode &&
                        x.WithdrawnAt == null && x.GeoVersion == geoVersion && x.Magnitude >= minimumMagnitude &&
                        x.OccurredAt >= periodStart && x.OccurredAt < periodEnd)
            .OrderBy(x => x.OccurredAt).ThenBy(x => x.ExternalId)
            .Select(x => new PeriodObservation(x.ExternalId, x.OccurredAt, x.Magnitude))
            .ToListAsync(cancellationToken);

    private static string HashEvidenceEvents(IEnumerable<NaturalEarthquakeReading> ordered)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var row in ordered)
        {
            // USGS ids cannot contain separators. UTC and G29 survive JSONB key reordering and decimal rescaling.
            var record = string.Join('|', row.ExternalId, row.OccurredAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                row.Magnitude.ToString("G29", CultureInfo.InvariantCulture), row.Latitude.ToString("G29", CultureInfo.InvariantCulture),
                row.Longitude.ToString("G29", CultureInfo.InvariantCulture)) + "\n";
            digest.AppendData(Encoding.UTF8.GetBytes(record));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private sealed record PeriodObservation(string ExternalId, DateTimeOffset OccurredAt, decimal Magnitude);

    // ---------------------------------------------------------------- resolution

    private sealed record ResolutionPassResult(int Resolved, int Stalled, int Retried, int Failed);

    private async Task<ResolutionPassResult> ResolveDueOccurrencesAsync(
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var due = await (from occurrence in db.NaturalEarthquakeOccurrences.AsNoTracking()
                         where occurrence.Provider == catalogue.Name &&
                               occurrence.Status != NaturalOccurrenceStatus.Resolved &&
                               occurrence.PeriodEnd <= now &&
                               (occurrence.NextAttemptAt == null || occurrence.NextAttemptAt <= now) &&
                               db.NaturalEarthquakeMarkets.Count(link => link.OccurrenceId == occurrence.Id) == 2 &&
                               !db.NaturalEarthquakeMarkets.Any(link => link.OccurrenceId == occurrence.Id &&
                                   db.Markets.Any(market => market.Id == link.MarketId &&
                                       (market.Status != MarketStatus.Closed ||
                                        market.ExpectedResolutionAt == null || market.ExpectedResolutionAt > now)))
                         orderby occurrence.LastAttemptAt, occurrence.PeriodStart, occurrence.CountryCode
                         select new { occurrence.Id, occurrence.PeriodStart, occurrence.PeriodEnd, occurrence.MinimumMagnitude })
            .Take(settings.MaximumOccurrencesPerCycle).ToListAsync(cancellationToken);
        if (due.Count == 0) return new ResolutionPassResult(0, 0, 0, 0);

        var adminId = await NaturalMarketOperations.FindAutomationAdminAsync(db, cancellationToken);
        var resolved = 0;
        var stalled = 0;
        var retried = 0;
        var failed = 0;
        // One confirmed re-read of the complete period serves every country of that month.
        foreach (var group in due.GroupBy(occurrence => (occurrence.PeriodStart, occurrence.PeriodEnd, occurrence.MinimumMagnitude)))
        {
            NaturalEarthquakeFetchResult fetch;
            if (adminId.HasValue)
            {
                fetch = await FetchConfirmedWindowAsync(group.Key.PeriodStart, group.Key.PeriodEnd,
                    group.Key.MinimumMagnitude, cancellationToken);
            }
            else
            {
                fetch = NaturalEarthquakeFetchResult.Retryable(
                    "A seeded, active administrator is required for automated resolution.");
            }
            // A count or a maximum is an aggregate: a row that could not be read may be a quake of this window, and
            // resolving without it could select the wrong winner. Malformed provider data is retryable, never a result.
            if (fetch is { IsAvailable: true, UnreadableRows: > 0 })
                fetch = NaturalEarthquakeFetchResult.Retryable(
                    $"The confirmed catalogue returned {fetch.UnreadableRows} row(s) that could not be read.");

            foreach (var occurrence in group)
            {
                try
                {
                    if (!fetch.IsAvailable)
                    {
                        var retry = await ScheduleRetryAsync(occurrence.Id,
                            fetch.RetryableError ?? "The confirmed catalogue window is unavailable.", settings, cancellationToken);
                        if (retry.Scheduled) retried++;
                        if (retry.Stalled) stalled++;
                        if (!adminId.HasValue) failed++;
                        continue;
                    }

                    var outcome = await PersistResolutionAsync(occurrence.Id, adminId!.Value, fetch, settings, cancellationToken);
                    if (outcome == ResolutionOutcome.Created) resolved++;
                    else if (outcome == ResolutionOutcome.Stalled) stalled++;
                    else if (outcome == ResolutionOutcome.Retry) retried++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    db.ChangeTracker.Clear();
                    logger.LogError(exception, "Earthquake resolution failed for occurrence {OccurrenceId}", occurrence.Id);
                    var retry = await ScheduleRetryAsync(occurrence.Id, exception.Message, settings, cancellationToken);
                    if (retry.Scheduled) retried++;
                    if (retry.Stalled) stalled++;
                }
            }
        }

        return new ResolutionPassResult(resolved, stalled, retried, failed);
    }

    internal enum ResolutionOutcome { Created, Retry, AlreadyDone, Stalled }

    /// <summary>
    /// Resolves both markets of one occurrence in a single transaction, so an occurrence can never be left with one
    /// question paying out and the other still open.
    /// </summary>
    internal async Task<Guid> ReviewContradictionAsync(Guid occurrenceId, GroupReviewCommand command, CancellationToken ct)
    {
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleOrDefaultAsync(o => o.Id == occurrenceId, ct);
        if (occurrence?.Status == NaturalOccurrenceStatus.Resolved && occurrence.PredictionEventId is Guid resolvedEvent)
        {
            await command.LoadConfirmedReplayAsync(db, resolvedEvent, ct);
            return command.Review!.Id;
        }
        if (occurrence?.Status != NaturalOccurrenceStatus.Stalled || occurrence.PeriodEnd > clock.GetUtcNow() ||
            !(occurrence.MagnitudeConditionMetAt.HasValue || occurrence.CountConditionMetAt.HasValue))
            throw new DomainException("group_review_closed");
        var fetch = await FetchConfirmedWindowAsync(occurrence.PeriodStart, occurrence.PeriodEnd, occurrence.MinimumMagnitude, ct);
        if (!fetch.IsAvailable || fetch.UnreadableRows != 0) throw new DomainException("group_review_catalogue_unavailable");
        await PersistResolutionAsync(occurrenceId, command.Actor, fetch, NaturalEarthquakeSettings.Read(configuration), ct, command);
        return command.Review?.Id ?? throw new DomainException("group_review_closed");
    }

    private async Task<ResolutionOutcome> PersistResolutionAsync(
        Guid occurrenceId,
        Guid adminId,
        NaturalEarthquakeFetchResult fetch,
        NaturalEarthquakeSettings settings,
        CancellationToken cancellationToken, GroupReviewCommand? manual = null)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            if (manual is not null) await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            var occurrence = await LoadOccurrenceForUpdateAsync(occurrenceId, cancellationToken);
            if (occurrence is null || occurrence.Status == NaturalOccurrenceStatus.Resolved)
            {
                if (manual is not null && occurrence?.PredictionEventId is Guid resolvedEvent)
                    await manual.LoadConfirmedReplayAsync(db, resolvedEvent, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            if (manual is not null && occurrence.Status != NaturalOccurrenceStatus.Stalled)
                throw new DomainException("group_review_closed");
            var now = clock.GetUtcNow().ToUniversalTime();
            // A concurrent pass may have scheduled the retry while this transaction waited for the row lock.
            if (manual is null && occurrence.NextAttemptAt is { } nextAttemptAt && nextAttemptAt > now)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.AlreadyDone;
            }

            if (now < occurrence.PeriodEnd)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ResolutionOutcome.Retry;
            }

            // A published market names the boundary dataset that decides which quakes belong to its country. If the
            // running binary ships a different one, the question can no longer be answered as published.
            if (!string.Equals(occurrence.GeoVersion, locator.GeoVersion, StringComparison.Ordinal))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    $"The occurrence was published against boundary dataset {occurrence.GeoVersion} but this instance ships {locator.GeoVersion}; an administrator must reconcile it.",
                    settings, now, cancellationToken);

            if (!await AdminActors.IsActivePlatformAdminAsync(db, adminId, cancellationToken))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The configured automation actor is no longer an active administrator.", settings, now, cancellationToken);

            var links = await db.NaturalEarthquakeMarkets.Where(x => x.OccurrenceId == occurrence.Id)
                .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
            if (links.Count != NaturalEarthquakePlanner.Kinds.Count ||
                links.Select(link => link.Kind).Distinct().Count() != NaturalEarthquakePlanner.Kinds.Count)
                throw new DomainException("An earthquake occurrence must own exactly one market per question.");

            var markets = new List<Market>(links.Count);
            foreach (var link in links)
            {
                await MarketTransactionLock.AcquireAsync(db, link.MarketId, cancellationToken);
                markets.Add(await MarketTransactionLock.LoadMarketAsync(db, link.MarketId, cancellationToken)
                    ?? throw new DomainException("An earthquake market was not found."));
            }

            if (markets.Any(market => market.Status != MarketStatus.Closed))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    $"Both markets must be closed before resolution; current statuses: {string.Join(", ", markets.Select(market => market.Status))}.",
                    settings, now, cancellationToken);
            if (markets.Any(market => market.ExpectedResolutionAt is null || now < market.ExpectedResolutionAt.Value))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The published resolution boundary has not elapsed for every market.", settings, now, cancellationToken);
            if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId), cancellationToken))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "An existing resolution for one of the markets requires administrator review.", settings, now, cancellationToken);

            if (occurrence.PredictionEventId is not Guid eventId || markets.Any(m =>
                m.EventId != eventId || m.Template != MarketTemplate.NaturalEarthquake ||
                m.SourceSymbol != NaturalEarthquakePlanner.OccurrenceKey(occurrence.CountryCode, occurrence.PeriodStart) ||
                !string.Equals(m.SourceProvider, occurrence.Provider, StringComparison.OrdinalIgnoreCase)) ||
                !await db.Events.AnyAsync(e => e.Id == eventId && e.Grouping == MarketGrouping.Independent, cancellationToken))
                throw new DomainException("group_review_closed");
            var method = ValidateResolutionProviderIdentity(occurrence.Provider, catalogue.Name);
            if (fetch.Readings!.Any(reading => reading.Magnitude is < -2m or > 12m))
                return manual is not null ? throw new DomainException("group_review_closed") : await ScheduleRetryInTransactionAsync(occurrence, transaction,
                    "The catalogue returned an out-of-range magnitude.", settings, now, cancellationToken);
            var readings = fetch.Readings!
                .Where(reading => reading.Magnitude >= occurrence.MinimumMagnitude &&
                                  reading.OccurredAt >= occurrence.PeriodStart && reading.OccurredAt < occurrence.PeriodEnd &&
                                  string.Equals(locator.Locate(reading.Latitude, reading.Longitude), occurrence.CountryCode,
                                      StringComparison.Ordinal))
                .GroupBy(reading => reading.ExternalId, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(reading => reading.OccurredAt)
                .ThenBy(reading => reading.ExternalId, StringComparer.Ordinal)
                .ToArray();
            // A month with no measurable quake has a maximum magnitude of zero, which is a valid No.
            var observedMaximum = readings.Length == 0 ? 0m : readings.Max(reading => reading.Magnitude);
            var observedCount = readings.Length;
            var magnitudeYes = NaturalEarthquakeResolver.MagnitudeYes(observedMaximum, occurrence.CalculatedMagnitude);
            var countYes = NaturalEarthquakeResolver.CountYes(observedCount, occurrence.CalculatedCount);

            // A published "condition already met" cannot be silently reversed by a later catalogue revision.
            var contradiction = occurrence.MagnitudeConditionMetAt.HasValue && !magnitudeYes
                ? $"the magnitude condition was recorded as met at {occurrence.MagnitudeConditionMetAt:O} but the confirmed period reports a maximum of {observedMaximum}"
                : occurrence.CountConditionMetAt.HasValue && !countYes
                    ? $"the count condition was recorded as met at {occurrence.CountConditionMetAt:O} but the confirmed period reports {observedCount.ToString(System.Globalization.CultureInfo.InvariantCulture)} event(s)"
                    : null;
            if (manual is not null && contradiction is null) throw new DomainException("group_review_changed");
            if (manual is null && contradiction is not null)
            {
                var error = $"The catalogue contradicts a published determination: {contradiction}.";
                var delay = settings.RetryDelay;
                var repeated = occurrence.LastError == error;
                if (repeated && occurrence.LastAttemptAt is { } last && occurrence.NextAttemptAt is { } next)
                {
                    var cap = Math.Max(delay.TotalSeconds, TimeSpan.FromHours(6).TotalSeconds);
                    delay = TimeSpan.FromSeconds(Math.Clamp((next - last).TotalSeconds * 2, delay.TotalSeconds, cap));
                }
                occurrence.MarkAwaitingObservation(now);
                occurrence.ScheduleRetry(error, now.Add(delay), now);
                occurrence.MarkStalled(now);
                if (!repeated)
                    logger.LogCritical("Earthquake occurrence {OccurrenceId} requires administrator review: {Contradiction}.",
                        occurrence.Id, contradiction);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return ResolutionOutcome.Stalled;
            }

            var resolutionMarketIds = markets.Select(x => x.Id).ToArray();
            var groupOutcomes = await db.Outcomes.Where(x => resolutionMarketIds.Contains(x.MarketId))
                .OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
            now = clock.GetUtcNow().ToUniversalTime();
            var eventsJson = JsonSerializer.Serialize(readings.Select(reading => new
                {
                    reading.ExternalId, reading.OccurredAt, reading.Magnitude, reading.Latitude, reading.Longitude
                }).ToArray());
            var evidenceJson = JsonSerializer.Serialize(new
            {
                Family = "natural-earthquake",
                occurrence.Provider,
                occurrence.CountryCode,
                occurrence.PeriodStart,
                occurrence.PeriodEnd,
                occurrence.GeoVersion,
                occurrence.MinimumMagnitude,
                occurrence.CalculatedMagnitude,
                occurrence.CalculatedCount,
                MagnitudeThresholdSource = occurrence.MagnitudeThresholdSource.ToString(),
                CountThresholdSource = occurrence.CountThresholdSource.ToString(),
                occurrence.MagnitudeRawProbabilityBps,
                occurrence.MagnitudeBaseProbabilityBps,
                occurrence.CountRawProbabilityBps,
                occurrence.CountBaseProbabilityBps,
                ObservedMaximumMagnitude = observedMaximum,
                ObservedCount = observedCount,
                MagnitudeResult = magnitudeYes,
                CountResult = countYes,
                occurrence.MagnitudeConditionMetAt,
                occurrence.MagnitudeTriggerEventId,
                occurrence.CountConditionMetAt,
                OccurrenceId = occurrence.Id,
                Siblings = links.Select(l => new { l.MarketId, Kind = l.Kind.ToString(),
                    Outcomes = groupOutcomes.Where(o => o.MarketId == l.MarketId).OrderBy(o => o.Id).Select(o => new { o.Id, o.Slug }) }),
                EventsHashFormat = "usgs-events-v1",
                EventsSha256 = HashEvidenceEvents(readings),
                PrimarySourceUrl = fetch.SourceUrl,
                VerificationSourceUrl = fetch.VerificationSourceUrl,
                Confirmations = 2,
            });

            var evidence = System.Text.Json.Nodes.JsonNode.Parse(evidenceJson)!.AsObject();
            if (manual is not null)
            {
                var review = await manual.StageAsync(db, eventId, null, fetch.SourceUrl ?? "", evidenceJson, now, cancellationToken);
                if (!manual.IsConfirmation)
                {
                    await db.SaveChangesAsync(cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return ResolutionOutcome.Stalled;
                }
                review.Confirm(manual.Actor, now);
                evidence["GroupReviewId"] = review.Id;
                evidence["ProposedBy"] = review.ProposedBy;
                evidence["ConfirmedBy"] = manual.Actor;
                evidence["Reason"] = review.Reason;
            }
            else
            {
                // The revised full catalogue can again support the published early YES. Retire any stale draft.
                var pending = await db.Set<GroupResolutionReview>().SingleOrDefaultAsync(r => r.EventId == eventId &&
                    r.ConfirmedAt == null && r.SupersededAt == null, cancellationToken);
                pending?.Supersede(now);
            }
            evidence["ResolvedAt"] = now;
            evidenceJson = evidence.ToJsonString();
            occurrence.RecordFinalObservation(observedMaximum, observedCount, fetch.SourceUrl, fetch.VerificationSourceUrl, now);

            foreach (var link in links)
            {
                var market = markets.Single(candidate => candidate.Id == link.MarketId);
                var outcomes = groupOutcomes.Where(x => x.MarketId == market.Id).ToList();
                if (outcomes.Count != 2 || outcomes.All(x => x.Slug != "yes") || outcomes.All(x => x.Slug != "no"))
                    throw new DomainException("An earthquake market must expose exactly the yes and no outcomes.");
                var yes = link.Kind == NaturalEarthquakeMarketKind.MaximumMagnitude ? magnitudeYes : countYes;
                var winner = outcomes.Single(x => x.Slug == (yes ? "yes" : "no"));
                var resolution = MarketResolution.Propose(market.Id, manual is null ? method : ResolutionMethod.Manual, winner.Id,
                    manual?.Review?.ProposedBy ?? adminId, evidenceJson, fetch.SourceUrl, manual?.Review?.ProposedAt ?? now);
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
                        Automated = manual is null,
                        Family = "natural-earthquake",
                        Kind = link.Kind.ToString(),
                        WinningOutcomeSlug = winner.Slug,
                        ObservedMaximumMagnitude = observedMaximum,
                        ObservedCount = observedCount,
                        Status = market.Status.ToString()
                    }), now));
            }

            var fullEvidence = System.Text.Json.Nodes.JsonNode.Parse(evidenceJson)!.AsObject();
            fullEvidence["Events"] = System.Text.Json.Nodes.JsonNode.Parse(eventsJson);
            occurrence.MarkResolved(magnitudeYes, countYes, fullEvidence.ToJsonString(), now);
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
        if (marketIdentity is not ("usgs" or "mock") ||
            !string.Equals(marketIdentity, configuredIdentity, StringComparison.Ordinal))
            throw new DomainException(
                "Earthquake provider identity must exactly match the market source; mock data is valid only for an explicitly mock market.");
        return marketIdentity == "usgs" ? ResolutionMethod.UsgsEarthquake : ResolutionMethod.MockUsgsEarthquake;
    }

    private sealed record RetryScheduleResult(bool Scheduled, bool Stalled);

    private async Task<RetryScheduleResult> ScheduleRetryAsync(
        Guid occurrenceId,
        string error,
        NaturalEarthquakeSettings settings,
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
            occurrence.ScheduleRetry(error, now.Add(settings.RetryDelay), now);
            var stalled = false;
            if (now >= occurrence.PeriodEnd.Add(settings.FinalSettlementDelay).Add(settings.StallAfter) &&
                occurrence.Status != NaturalOccurrenceStatus.Stalled)
            {
                occurrence.MarkStalled(now);
                stalled = true;
                logger.LogWarning(
                    "Earthquake occurrence {OccurrenceId} ({Country} {Period:yyyy-MM}) has no confirmed full-period reading after the stall boundary; it stays on retry and is never voided automatically.",
                    occurrence.Id, occurrence.CountryCode, occurrence.PeriodStart);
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
        NaturalEarthquakeOccurrence occurrence,
        IDbContextTransaction? transaction,
        string error,
        NaturalEarthquakeSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        occurrence.MarkAwaitingObservation(now);
        occurrence.ScheduleRetry(error, now.Add(settings.RetryDelay), now);
        if (now >= occurrence.PeriodEnd.Add(settings.FinalSettlementDelay).Add(settings.StallAfter) &&
            occurrence.Status != NaturalOccurrenceStatus.Stalled)
        {
            occurrence.MarkStalled(now);
            logger.LogWarning(
                "Earthquake occurrence {OccurrenceId} ({Country} {Period:yyyy-MM}) is still unresolved after the stall boundary; it stays on retry and is never voided automatically.",
                occurrence.Id, occurrence.CountryCode, occurrence.PeriodStart);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return ResolutionOutcome.Stalled;
        }

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return ResolutionOutcome.Retry;
    }

    private string ProviderLabel() => catalogue.Name == "usgs"
        ? "USGS Earthquake Catalog (earthquake.usgs.gov)"
        : $"{catalogue.Name} (тестовый источник)";

    private Task<NaturalEarthquakeOccurrence?> LoadOccurrenceForUpdateAsync(Guid occurrenceId, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.NaturalEarthquakeOccurrences.FromSqlInterpolated(
                    $"SELECT * FROM natural_earthquake_occurrences WHERE \"Id\" = {occurrenceId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.NaturalEarthquakeOccurrences.SingleOrDefaultAsync(x => x.Id == occurrenceId, cancellationToken);
}
