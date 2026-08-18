using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class AutomatedMarketPeriodTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);

    [Fact]
    public void Planner_returns_every_period_that_has_just_started_and_no_future_periods()
    {
        var start = new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var windows = AutomatedMarketWindowPlanner.CurrentUtcWindows(start);

        Assert.Equal(
            [AutomatedMarketPeriod.Hour, AutomatedMarketPeriod.Day, AutomatedMarketPeriod.Month, AutomatedMarketPeriod.Year],
            windows.Select(window => window.Period));
        Assert.All(windows, window => Assert.Equal(start, window.ObservationStart));
        Assert.All(windows, window => Assert.Equal(start, window.MarketOpensAt));
    }

    [Fact]
    public void Creation_grace_is_half_open_immediately_before_at_and_after_its_deadline()
    {
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

        Assert.NotNull(AutomatedMarketWindowPlanner.CurrentUtcWindow(
            AutomatedMarketPeriod.Hour, start + Grace - TimeSpan.FromTicks(1), Grace));
        Assert.Null(AutomatedMarketWindowPlanner.CurrentUtcWindow(
            AutomatedMarketPeriod.Hour, start + Grace, Grace));
        Assert.Null(AutomatedMarketWindowPlanner.CurrentUtcWindow(
            AutomatedMarketPeriod.Hour, start + Grace + TimeSpan.FromTicks(1), Grace));
    }

    [Fact]
    public void Planner_returns_only_the_period_whose_current_window_is_inside_creation_grace()
    {
        var now = new DateTimeOffset(2026, 8, 13, 16, 1, 0, TimeSpan.FromHours(4));

        var window = Assert.Single(AutomatedMarketWindowPlanner.CurrentUtcWindows(now, Grace));

        Assert.Equal(AutomatedMarketPeriod.Hour, window.Period);
        Assert.Equal(new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero), window.ObservationStart);
        Assert.Equal(window.ObservationStart.AddHours(1), window.ObservationEnd);
    }

    [Fact]
    public void Period_boundaries_are_aligned_to_the_utc_calendar()
    {
        var now = new DateTimeOffset(2026, 8, 13, 16, 37, 45, TimeSpan.FromHours(4));

        Assert.Equal(
            new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero),
            AutomatedMarketWindowPlanner.UtcWindowStart(AutomatedMarketPeriod.Hour, now));
        Assert.Equal(
            new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketWindowPlanner.UtcWindowStart(AutomatedMarketPeriod.Day, now));
        Assert.Equal(
            new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketWindowPlanner.UtcWindowStart(AutomatedMarketPeriod.Month, now));
        Assert.Equal(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketWindowPlanner.UtcWindowStart(AutomatedMarketPeriod.Year, now));
        Assert.Equal(
            new DateTimeOffset(2026, 8, 14, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketWindowPlanner.UtcWindowEnd(
                AutomatedMarketPeriod.Day,
                new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(2026, 1, 31)]
    [InlineData(2026, 2, 28)]
    [InlineData(2026, 4, 30)]
    [InlineData(2028, 2, 29)]
    public void Monthly_windows_use_the_actual_calendar_month(int year, int month, int expectedDays)
    {
        var start = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);

        var window = AutomatedMarketWindowPlanner.CurrentUtcWindow(AutomatedMarketPeriod.Month, start);

        Assert.NotNull(window);
        Assert.Equal(start.AddMonths(1), window!.ObservationEnd);
        Assert.Equal(TimeSpan.FromDays(expectedDays), window.ObservationEnd - window.ObservationStart);
        Assert.Equal(
            start + TimeSpan.FromTicks((window.ObservationEnd - start).Ticks * 7 / 10),
            window.TradingClosesAt);
    }

    [Theory]
    [InlineData(2027, 365)]
    [InlineData(2028, 366)]
    public void Yearly_windows_and_70_percent_use_the_actual_calendar_year(int year, int expectedDays)
    {
        var start = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var window = AutomatedMarketWindowPlanner.CurrentUtcWindow(AutomatedMarketPeriod.Year, start);

        Assert.NotNull(window);
        Assert.Equal(start.AddYears(1), window!.ObservationEnd);
        Assert.Equal(TimeSpan.FromDays(expectedDays), window.ObservationEnd - window.ObservationStart);
        Assert.Equal(
            start + TimeSpan.FromTicks((window.ObservationEnd - start).Ticks * 7 / 10),
            window.TradingClosesAt);
    }

    [Fact]
    public void Period_tokens_and_live_v1_identities_are_stable()
    {
        var start = new DateTimeOffset(2026, 2, 1, 4, 0, 0, TimeSpan.FromHours(4));

        Assert.Equal("1h", AutomatedMarketWindowPlanner.PeriodToken(AutomatedMarketPeriod.Hour));
        Assert.Equal("1d", AutomatedMarketWindowPlanner.PeriodToken(AutomatedMarketPeriod.Day));
        Assert.Equal("1mo", AutomatedMarketWindowPlanner.PeriodToken(AutomatedMarketPeriod.Month));
        Assert.Equal("1y", AutomatedMarketWindowPlanner.PeriodToken(AutomatedMarketPeriod.Year));
        Assert.Equal(
            "automatic:live-v1:1mo:XAU-USD:20260201T000000Z",
            AutomatedMarketWindowPlanner.AutomationKey(" xau-usd ", AutomatedMarketPeriod.Month, start));
        Assert.Equal(
            "xau-usd-1mo-20260201-000000-live-v1",
            AutomatedMarketWindowPlanner.MarketSlug(" xau-usd ", AutomatedMarketPeriod.Month, start));
    }

    [Fact]
    public void Labels_and_titles_are_localized_and_do_not_assume_a_quote_currency()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(new LocalizedMarketText("1 месяц", "1 month"),
            AutomatedMarketWindowPlanner.PeriodLabel(AutomatedMarketPeriod.Month));
        Assert.Equal(
            new LocalizedMarketText(
                "Вырастет ли EUR/USD в течение следующего часа?",
                "Will EUR/USD rise over the next hour?"),
            AutomatedPriceDirectionMarketCopy.Title(" EUR/USD ", AutomatedMarketPeriod.Hour, start));
        Assert.Equal(new LocalizedMarketText("золото", "Gold"),
            AutomatedPriceDirectionMarketCopy.InstrumentDisplay("Gold"));
        Assert.Equal(
            new LocalizedMarketText(
                "Вырастет ли золото к концу 2026 года?",
                "Will Gold rise by the end of 2026?"),
            AutomatedPriceDirectionMarketCopy.Title("Gold", AutomatedMarketPeriod.Year, start));
        Assert.DoesNotContain("USDT", AutomatedPriceDirectionMarketCopy.Title(
            "Gold", AutomatedMarketPeriod.Month, start).En, StringComparison.Ordinal);
    }

    [Fact]
    public void Negative_creation_grace_is_rejected()
    {
        Assert.Throws<DomainException>(() => AutomatedMarketWindowPlanner.CurrentUtcWindow(
            AutomatedMarketPeriod.Hour,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            TimeSpan.FromTicks(-1)));
    }
}
