using PredictionMarket.Application.Automation;

namespace PredictionMarket.Application.Tests;

public sealed class AutomatedEventIdentityTests
{
    private static readonly DateTimeOffset HourStart = new(2026, 8, 13, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Each_hourly_window_owns_its_own_event()
    {
        var btc = HourlyWindowPlanner.LiveEventSlug("BTC-USDT", HourStart);
        var eth = HourlyWindowPlanner.LiveEventSlug("ETH-USDT", HourStart);
        var nextHour = HourlyWindowPlanner.LiveEventSlug("BTC-USDT", HourStart.AddHours(1));

        Assert.Equal("crypto-hourly-btc-usdt-20260813-1400", btc);
        Assert.NotEqual(btc, eth);
        Assert.NotEqual(btc, nextHour);
        Assert.All(new[] { btc, eth, nextHour }, slug => Assert.True(slug.Length <= 100));
    }

    [Fact]
    public void The_per_window_event_slug_cannot_collide_with_the_retained_daily_container()
    {
        var daily = HourlyWindowPlanner.DailyEventSlug(HourStart);
        var window = HourlyWindowPlanner.LiveEventSlug("BTC-USDT", HourStart);

        Assert.Equal("crypto-hourly-20260813", daily);
        Assert.NotEqual(daily, window);
        Assert.StartsWith("crypto-hourly-", window, StringComparison.Ordinal);
    }

    [Fact]
    public void An_hourly_series_relates_every_window_of_one_symbol()
    {
        Assert.Equal("crypto-hourly:BTC-USDT", HourlyWindowPlanner.SeriesKey("btc-usdt"));
        Assert.Equal(HourlyWindowPlanner.SeriesKey("BTC-USDT"), HourlyWindowPlanner.SeriesKey(" btc-usdt "));
        Assert.NotEqual(HourlyWindowPlanner.SeriesKey("BTC-USDT"), HourlyWindowPlanner.SeriesKey("ETH-USDT"));
    }

    [Fact]
    public void Each_instrument_period_and_window_owns_its_own_automated_event()
    {
        var hour = AutomatedMarketWindowPlanner.EventSlug("EUR-USD", AutomatedMarketPeriod.Hour, HourStart);
        var day = AutomatedMarketWindowPlanner.EventSlug("EUR-USD", AutomatedMarketPeriod.Day, HourStart);
        var other = AutomatedMarketWindowPlanner.EventSlug("XAU-USD", AutomatedMarketPeriod.Hour, HourStart);

        Assert.Equal("automatic-1h-eur-usd-20260813-140000", hour);
        Assert.NotEqual(hour, day);
        Assert.NotEqual(hour, other);
        Assert.All(new[] { hour, day, other }, slug => Assert.True(slug.Length <= 100));
    }

    [Fact]
    public void An_automated_series_relates_every_window_of_one_instrument_and_period()
    {
        Assert.Equal("automatic:1h:EUR-USD", AutomatedMarketWindowPlanner.SeriesKey("eur-usd", AutomatedMarketPeriod.Hour));
        Assert.NotEqual(
            AutomatedMarketWindowPlanner.SeriesKey("EUR-USD", AutomatedMarketPeriod.Hour),
            AutomatedMarketWindowPlanner.SeriesKey("EUR-USD", AutomatedMarketPeriod.Day));
    }

    [Fact]
    public void Every_automated_period_produces_a_distinct_event_slug_and_series()
    {
        var slugs = AutomatedMarketWindowPlanner.Periods
            .Select(period => AutomatedMarketWindowPlanner.EventSlug("EUR-USD", period, HourStart)).ToArray();
        var series = AutomatedMarketWindowPlanner.Periods
            .Select(period => AutomatedMarketWindowPlanner.SeriesKey("EUR-USD", period)).ToArray();

        Assert.Equal(slugs.Length, slugs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(series.Length, series.Distinct(StringComparer.Ordinal).Count());
    }
}
