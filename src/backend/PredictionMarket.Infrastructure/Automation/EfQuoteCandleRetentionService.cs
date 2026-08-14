using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Best-effort rollup of closed 15-minute history, then bounded deletes of expired display/recovery
/// quote candles. Resolution evidence, fills, journals, and accepted REST pairs are out of scope.
/// </summary>
public sealed class EfQuoteCandleRetentionService(
    PredictionMarketDbContext db,
    IConfiguration configuration,
    TimeProvider clock) : IQuoteCandleRetentionService
{
    public async Task<QuoteCandleRetentionResult> RunCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings(configuration);
        if (!settings.Enabled)
            return new QuoteCandleRetentionResult(false, false, 0, 0, false);

        if (!await CycleAdvisoryLock.TryAcquireAsync(db, QuoteCandleRetentionPolicy.AdvisoryLockName, cancellationToken))
            return new QuoteCandleRetentionResult(true, false, 0, 0, false);

        try
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var plan = await PlanAsync(settings, now, cancellationToken);
            var rollups = await PersistRollupsAsync(plan.Attempted, now, cancellationToken);
            var deleted = await DeleteReleasedFifteenAsync(plan.Releasable, settings, now, cancellationToken);
            foreach (var interval in QuoteCandleRetentionPolicy.StoredIntervals.Where(interval => interval != "15m"))
                deleted += await DeleteExpiredAsync(interval, settings, now, cancellationToken);

            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
            return new QuoteCandleRetentionResult(true, true, rollups, deleted, plan.FifteenMinuteDeleteDeferred);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(db, QuoteCandleRetentionPolicy.AdvisoryLockName);
        }
    }

    internal static QuoteCandleRetentionSettings ReadSettings(IConfiguration configuration) =>
        QuoteCandleRetentionPolicy.Normalize(
            configuration.GetValue("QuoteHistory:RetentionEnabled", true),
            configuration.GetValue("QuoteHistory:FifteenMinuteRetentionDays",
                QuoteCandleRetentionPolicy.DefaultFifteenMinuteDays),
            configuration.GetValue("QuoteHistory:HourRetentionDays", QuoteCandleRetentionPolicy.DefaultHourDays),
            configuration.GetValue("QuoteHistory:FourHourRetentionDays",
                QuoteCandleRetentionPolicy.DefaultFourHourDays),
            configuration.GetValue("QuoteHistory:DailyRetentionDays", QuoteCandleRetentionPolicy.DefaultDailyDays),
            configuration.GetValue("QuoteHistory:MonthlyRetentionDays",
                QuoteCandleRetentionPolicy.DefaultMonthlyDays),
            configuration.GetValue("QuoteHistory:RetentionBatchSize", QuoteCandleRetentionPolicy.DefaultBatchSize),
            configuration.GetValue("QuoteHistory:RetentionMaxBatchesPerCycle",
                QuoteCandleRetentionPolicy.DefaultMaxBatchesPerCycle),
            configuration.GetValue("QuoteHistory:RetentionMaxRollupWindowsPerCycle",
                QuoteCandleRetentionPolicy.DefaultMaxRollupWindowsPerCycle));

    private async Task<RetentionPlan> PlanAsync(
        QuoteCandleRetentionSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = QuoteCandleRetentionPolicy.Cutoff("15m", now, settings);
        if (cutoff is null) return RetentionPlan.Empty;

        var expired = await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Interval == "15m" && candle.WindowEnd < cutoff.Value)
            .OrderBy(candle => candle.WindowStart)
            .Select(candle => new ExpiredFifteen(candle.Provider, candle.Symbol, candle.WindowStart))
            .Take(QuoteCandleRetentionPolicy.DiscoveryRowLimit + 1)
            .ToListAsync(cancellationToken);
        if (expired.Count == 0) return RetentionPlan.Empty;

        var discoverySaturated = expired.Count > QuoteCandleRetentionPolicy.DiscoveryRowLimit;
        if (discoverySaturated)
            expired.RemoveAt(expired.Count - 1);

        var durable = DistinctClosedTargets(expired, QuoteCandleRetentionPolicy.DurableRollupIntervals, now);
        var fine = DistinctClosedTargets(expired, QuoteCandleRetentionPolicy.FineRollupIntervals, now);
        var attemptedDurable = durable.Take(settings.MaxRollupWindowsPerCycle).ToArray();
        var attemptedFine = fine.Take(Math.Max(0, settings.MaxRollupWindowsPerCycle - attemptedDurable.Length))
            .ToArray();
        var existing = await ExistingDurableWindowsAsync(expired, now, cancellationToken);
        var releasable = attemptedDurable.Concat(existing).ToHashSet();
        return new RetentionPlan(
            attemptedDurable.Concat(attemptedFine).ToArray(),
            releasable,
            discoverySaturated || durable.Count > attemptedDurable.Length);
    }

    private async Task<int> PersistRollupsAsync(
        IReadOnlyList<RollupTarget> attempted, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var inserted = 0;
        foreach (var target in attempted)
        {
            var inputs = await db.QuoteCandles.AsNoTracking()
                .Where(candle => candle.Provider == target.Provider && candle.Symbol == target.Symbol &&
                                 candle.Interval == "15m" && candle.WindowStart >= target.Start &&
                                 candle.WindowStart < target.End)
                .OrderBy(candle => candle.WindowStart)
                .ToListAsync(cancellationToken);
            var rollup = QuoteCandleRollup.Build(target.Interval, target.Start, inputs, now);
            if (rollup is null) continue;
            inserted += await QuoteCandlePersistence.PersistAsync(db, [rollup], cancellationToken);
        }

        return inserted;
    }

    private async Task<HashSet<RollupTarget>> ExistingDurableWindowsAsync(
        IReadOnlyCollection<ExpiredFifteen> expired, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var providers = expired.Select(row => row.Provider).Distinct().ToArray();
        var symbols = expired.Select(row => row.Symbol).Distinct().ToArray();
        var existing = await db.QuoteCandles.AsNoTracking()
            .Where(candle => (candle.Interval == "1d" || candle.Interval == "1mo") &&
                             providers.Contains(candle.Provider) && symbols.Contains(candle.Symbol))
            .Select(candle => new { candle.Provider, candle.Symbol, candle.Interval, candle.WindowStart, candle.WindowEnd })
            .ToListAsync(cancellationToken);
        var needed = DistinctClosedTargets(expired, QuoteCandleRetentionPolicy.DurableRollupIntervals, now)
            .ToHashSet();
        return existing
            .Select(row => new RollupTarget(row.Provider, row.Symbol, row.Interval, row.WindowStart, row.WindowEnd))
            .Where(needed.Contains)
            .ToHashSet();
    }

    private static List<RollupTarget> DistinctClosedTargets(
        IReadOnlyCollection<ExpiredFifteen> expired,
        IReadOnlyList<string> intervals,
        DateTimeOffset now)
    {
        var rank = QuoteCandleRetentionPolicy.DurableRollupIntervals
            .Concat(QuoteCandleRetentionPolicy.FineRollupIntervals)
            .Select((interval, index) => (interval, index))
            .ToDictionary(item => item.interval, item => item.index, StringComparer.Ordinal);
        var targets = new HashSet<RollupTarget>();
        foreach (var row in expired)
        {
            foreach (var interval in intervals)
            {
                var start = QuoteCandleRollup.WindowStartFor(interval, row.WindowStart);
                var end = QuoteCandle.WindowEndFor(interval, start);
                if (end <= now)
                    targets.Add(new RollupTarget(row.Provider, row.Symbol, interval, start, end));
            }
        }

        return targets
            .OrderBy(target => rank[target.Interval])
            .ThenBy(target => target.Start)
            .ThenBy(target => target.Symbol, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<int> DeleteReleasedFifteenAsync(
        IReadOnlyCollection<RollupTarget> releasable,
        QuoteCandleRetentionSettings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var cutoff = QuoteCandleRetentionPolicy.Cutoff("15m", now, settings);
        if (cutoff is null || releasable.Count == 0) return 0;

        var total = 0;
        foreach (var window in releasable.OrderBy(target => target.Start))
        {
            total += await DeleteFifteenInWindowAsync(window, cutoff.Value, settings, cancellationToken);
            if (total >= settings.BatchSize * settings.MaxBatchesPerCycle)
                return total;
        }

        return total;
    }

    private async Task<int> DeleteFifteenInWindowAsync(
        RollupTarget window, DateTimeOffset cutoff, QuoteCandleRetentionSettings settings,
        CancellationToken cancellationToken)
    {
        var total = 0;
        for (var batch = 0; batch < settings.MaxBatchesPerCycle; batch++)
        {
            int deleted;
            if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                deleted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM quote_candles
                    WHERE ctid IN (
                        SELECT ctid FROM quote_candles
                        WHERE "Provider" = {window.Provider}
                          AND "Symbol" = {window.Symbol}
                          AND "Interval" = '15m'
                          AND "WindowStart" >= {window.Start}
                          AND "WindowStart" < {window.End}
                          AND "WindowEnd" < {cutoff}
                        ORDER BY "WindowEnd"
                        LIMIT {settings.BatchSize}
                    )
                    """, cancellationToken);
            }
            else
            {
                var expired = await db.QuoteCandles
                    .Where(candle => candle.Provider == window.Provider && candle.Symbol == window.Symbol &&
                                     candle.Interval == "15m" && candle.WindowStart >= window.Start &&
                                     candle.WindowStart < window.End && candle.WindowEnd < cutoff)
                    .OrderBy(candle => candle.WindowEnd)
                    .Take(settings.BatchSize)
                    .ToListAsync(cancellationToken);
                if (expired.Count == 0) return total;
                db.QuoteCandles.RemoveRange(expired);
                await db.SaveChangesAsync(cancellationToken);
                deleted = expired.Count;
            }

            total += deleted;
            if (deleted < settings.BatchSize)
                return total;
        }

        return total;
    }

    private async Task<int> DeleteExpiredAsync(
        string interval, QuoteCandleRetentionSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = QuoteCandleRetentionPolicy.Cutoff(interval, now, settings);
        if (cutoff is null) return 0;

        var total = 0;
        for (var batch = 0; batch < settings.MaxBatchesPerCycle; batch++)
        {
            int deleted;
            if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                deleted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM quote_candles
                    WHERE ctid IN (
                        SELECT ctid FROM quote_candles
                        WHERE "Interval" = {interval} AND "WindowEnd" < {cutoff.Value}
                        ORDER BY "WindowEnd"
                        LIMIT {settings.BatchSize}
                    )
                    """, cancellationToken);
            }
            else
            {
                var expired = await db.QuoteCandles
                    .Where(candle => candle.Interval == interval && candle.WindowEnd < cutoff.Value)
                    .OrderBy(candle => candle.WindowEnd)
                    .Take(settings.BatchSize)
                    .ToListAsync(cancellationToken);
                if (expired.Count == 0) return total;
                db.QuoteCandles.RemoveRange(expired);
                await db.SaveChangesAsync(cancellationToken);
                deleted = expired.Count;
            }

            total += deleted;
            if (deleted < settings.BatchSize)
                return total;
        }

        return total;
    }

    private sealed record RetentionPlan(
        IReadOnlyList<RollupTarget> Attempted,
        HashSet<RollupTarget> Releasable,
        bool FifteenMinuteDeleteDeferred)
    {
        public static RetentionPlan Empty { get; } = new([], [], false);
    }

    private readonly record struct ExpiredFifteen(string Provider, string Symbol, DateTimeOffset WindowStart);

    private readonly record struct RollupTarget(
        string Provider, string Symbol, string Interval, DateTimeOffset Start, DateTimeOffset End);
}
