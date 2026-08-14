namespace PredictionMarket.Application.Abstractions;

/// <summary>
/// Display/recovery quote-candle retention. This is not economic history: fills, journals,
/// <c>reference_candles</c>, and accepted Twelve Data REST confirmation pairs stay forever.
/// </summary>
public sealed record QuoteCandleRetentionSettings(
    bool Enabled,
    int FifteenMinuteDays,
    int HourDays,
    int FourHourDays,
    int DailyDays,
    int MonthlyDays,
    int BatchSize,
    int MaxBatchesPerCycle,
    int MaxRollupWindowsPerCycle);

public sealed record QuoteCandleRetentionResult(
    bool Enabled,
    bool LockAcquired,
    int RollupsInserted,
    int CandlesDeleted,
    bool FifteenMinuteDeleteDeferred);

public interface IQuoteCandleRetentionService
{
    Task<QuoteCandleRetentionResult> RunCycleAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Bounded retention for server-owned <c>quote_candles</c>. Fine 15-minute rows are kept long enough
/// to finish a UTC month rollup and the visible 15-minute chart; coarser rows follow the public
/// 400-day history range. A zero day count means "keep this interval".
/// </summary>
public static class QuoteCandleRetentionPolicy
{
    public const int DefaultFifteenMinuteDays = 40;
    public const int MinFifteenMinuteDays = 32;
    public const int MaxFifteenMinuteDays = 400;
    public const int DefaultHourDays = 90;
    public const int MinHourDays = 40;
    public const int MaxHourDays = 400;
    public const int DefaultFourHourDays = 400;
    public const int MinFourHourDays = 90;
    public const int MaxFourHourDays = 400;
    public const int DefaultDailyDays = 400;
    public const int MaxKeepForeverDays = 4_000;
    public const int DefaultMonthlyDays = 0;
    public const int DefaultBatchSize = 500;
    public const int DefaultMaxBatchesPerCycle = 100;
    public const int DefaultMaxRollupWindowsPerCycle = 200;
    public const int DiscoveryRowLimit = 50_000;
    public const string AdvisoryLockName = "prediction-market:quote-candle-retention:v1";

    public static readonly QuoteCandleRetentionSettings Defaults = Normalize(
        enabled: true,
        fifteenMinuteDays: DefaultFifteenMinuteDays,
        hourDays: DefaultHourDays,
        fourHourDays: DefaultFourHourDays,
        dailyDays: DefaultDailyDays,
        monthlyDays: DefaultMonthlyDays,
        batchSize: DefaultBatchSize,
        maxBatchesPerCycle: DefaultMaxBatchesPerCycle,
        maxRollupWindowsPerCycle: DefaultMaxRollupWindowsPerCycle);

    public static readonly IReadOnlyList<string> DurableRollupIntervals = ["1mo", "1d"];
    public static readonly IReadOnlyList<string> FineRollupIntervals = ["4h", "1h"];
    public static readonly IReadOnlyList<string> StoredIntervals = ["15m", "1h", "4h", "1d", "1mo"];

    public static QuoteCandleRetentionSettings Normalize(
        bool enabled,
        int fifteenMinuteDays,
        int hourDays,
        int fourHourDays,
        int dailyDays,
        int monthlyDays,
        int batchSize,
        int maxBatchesPerCycle,
        int maxRollupWindowsPerCycle) =>
        new(
            enabled,
            Math.Clamp(fifteenMinuteDays, MinFifteenMinuteDays, MaxFifteenMinuteDays),
            Math.Clamp(hourDays, MinHourDays, MaxHourDays),
            Math.Clamp(fourHourDays, MinFourHourDays, MaxFourHourDays),
            dailyDays <= 0 ? 0 : Math.Clamp(dailyDays, DefaultDailyDays, MaxKeepForeverDays),
            monthlyDays <= 0 ? 0 : Math.Clamp(monthlyDays, DefaultDailyDays, MaxKeepForeverDays),
            Math.Clamp(batchSize, 50, 1_000),
            Math.Clamp(maxBatchesPerCycle, 1, 200),
            Math.Clamp(maxRollupWindowsPerCycle, 1, 800));

    public static DateTimeOffset? Cutoff(string interval, DateTimeOffset now, QuoteCandleRetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (now.Offset != TimeSpan.Zero)
            throw new ArgumentException("Quote candle retention cutoffs must use UTC.", nameof(now));

        var days = interval switch
        {
            "15m" => settings.FifteenMinuteDays,
            "1h" => settings.HourDays,
            "4h" => settings.FourHourDays,
            "1d" => settings.DailyDays,
            "1mo" => settings.MonthlyDays,
            _ => throw new ArgumentException("Unknown quote candle interval.", nameof(interval))
        };
        return days <= 0 ? null : now - TimeSpan.FromDays(days);
    }

    public static bool IsExpired(string interval, DateTimeOffset windowEnd, DateTimeOffset now,
        QuoteCandleRetentionSettings settings)
    {
        var cutoff = Cutoff(interval, now, settings);
        return cutoff is { } limit && windowEnd < limit;
    }
}
