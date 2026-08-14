using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Application.Tests;

public sealed class QuoteCandleRetentionPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Defaults_keep_fifteen_minutes_through_a_full_utc_month()
    {
        var settings = QuoteCandleRetentionPolicy.Defaults;

        Assert.True(settings.Enabled);
        Assert.Equal(40, settings.FifteenMinuteDays);
        Assert.True(settings.FifteenMinuteDays >= QuoteCandleRetentionPolicy.MinFifteenMinuteDays);
        Assert.Equal(0, settings.MonthlyDays);
        Assert.Null(QuoteCandleRetentionPolicy.Cutoff("1mo", Now, settings));
        Assert.Equal(Now.AddDays(-40), QuoteCandleRetentionPolicy.Cutoff("15m", Now, settings));
        Assert.Equal(Now.AddDays(-400), QuoteCandleRetentionPolicy.Cutoff("1d", Now, settings));
    }

    [Fact]
    public void Normalize_clamps_short_fifteen_minute_retention_so_month_rollups_can_finish()
    {
        var settings = QuoteCandleRetentionPolicy.Normalize(
            true, fifteenMinuteDays: 1, hourDays: 1, fourHourDays: 1, dailyDays: 1, monthlyDays: 1,
            batchSize: 1, maxBatchesPerCycle: 0, maxRollupWindowsPerCycle: 0);

        Assert.Equal(QuoteCandleRetentionPolicy.MinFifteenMinuteDays, settings.FifteenMinuteDays);
        Assert.Equal(QuoteCandleRetentionPolicy.MinHourDays, settings.HourDays);
        Assert.Equal(QuoteCandleRetentionPolicy.MinFourHourDays, settings.FourHourDays);
        Assert.Equal(QuoteCandleRetentionPolicy.DefaultDailyDays, settings.DailyDays);
        Assert.Equal(QuoteCandleRetentionPolicy.DefaultDailyDays, settings.MonthlyDays);
        Assert.Equal(50, settings.BatchSize);
        Assert.Equal(1, settings.MaxBatchesPerCycle);
        Assert.Equal(1, settings.MaxRollupWindowsPerCycle);
    }

    [Fact]
    public void Zero_daily_or_monthly_days_mean_keep_forever()
    {
        var settings = QuoteCandleRetentionPolicy.Normalize(
            true, 40, 90, 400, dailyDays: 0, monthlyDays: 0, 500, 100, 200);

        Assert.Null(QuoteCandleRetentionPolicy.Cutoff("1d", Now, settings));
        Assert.Null(QuoteCandleRetentionPolicy.Cutoff("1mo", Now, settings));
        Assert.False(QuoteCandleRetentionPolicy.IsExpired("1d", Now.AddYears(-3), Now, settings));
    }

    [Fact]
    public void Cutoff_requires_utc_and_rejects_unknown_intervals()
    {
        var settings = QuoteCandleRetentionPolicy.Defaults;
        Assert.Throws<ArgumentException>(() =>
            QuoteCandleRetentionPolicy.Cutoff("15m", Now.ToOffset(TimeSpan.FromHours(3)), settings));
        Assert.Throws<ArgumentException>(() => QuoteCandleRetentionPolicy.Cutoff("1y", Now, settings));
    }

    [Theory]
    [InlineData("15m", 40, true)]
    [InlineData("15m", 39, false)]
    [InlineData("1h", 90, true)]
    [InlineData("1h", 89, false)]
    public void Expiry_uses_window_end_strictly_before_the_cutoff(
        string interval, int ageDays, bool expired)
    {
        var settings = QuoteCandleRetentionPolicy.Defaults;
        var windowEnd = Now.AddDays(-ageDays);

        Assert.Equal(expired, QuoteCandleRetentionPolicy.IsExpired(interval, windowEnd, Now, settings));
    }
}
