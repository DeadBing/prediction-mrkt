using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class HourlyAutomationTests
{
    [Fact]
    public void Planner_returns_the_next_four_exact_utc_windows()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 34, 56, TimeSpan.FromHours(4));

        var windows = HourlyWindowPlanner.NextUtcWindows(now, 4);

        Assert.Equal(4, windows.Count);
        Assert.Equal(new DateTimeOffset(2026, 8, 10, 9, 0, 0, TimeSpan.Zero), windows[0].ObservationStart);
        Assert.Equal(windows[0].ObservationStart.AddHours(-1), windows[0].MarketOpensAt);
        Assert.Equal(windows[0].ObservationStart.AddHours(1), windows[0].ObservationEnd);
        Assert.Equal(windows[0].ObservationStart.AddHours(3), windows[3].ObservationStart);
    }

    [Theory]
    [InlineData(100, 101, HourlyCandleDecision.Up)]
    [InlineData(101, 100, HourlyCandleDecision.Down)]
    [InlineData(100, 100, HourlyCandleDecision.Void)]
    public void Candle_direction_has_an_explicit_equal_price_void(decimal open, decimal close, HourlyCandleDecision expected)
    {
        Assert.Equal(expected, HourlyCandleResolver.Decide(open, close));
    }

    [Fact]
    public void Automation_keys_are_stable_and_product_ids_are_sanitized()
    {
        var start = new DateTimeOffset(2026, 8, 10, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal("hourly:BTC-USD:20260810T090000Z", HourlyWindowPlanner.AutomationKey(" btc-usd ", start));
        Assert.Throws<DomainException>(() => HourlyWindowPlanner.NormalizeProductId("BTC-USD/../ETH"));
        Assert.Throws<DomainException>(() => HourlyWindowPlanner.NormalizeProductId("BTC--USD"));
    }
}
