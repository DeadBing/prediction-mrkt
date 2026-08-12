using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class HourlyAutomationTests
{
    [Fact]
    public void Current_window_opens_at_period_start_and_closes_trading_at_70_percent()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 1, 0, TimeSpan.FromHours(4));

        var window = HourlyWindowPlanner.CurrentUtcWindow(now);

        Assert.NotNull(window);
        Assert.Equal(new DateTimeOffset(2026, 8, 10, 8, 0, 0, TimeSpan.Zero), window!.ObservationStart);
        Assert.Equal(window.ObservationStart, window.MarketOpensAt);
        Assert.Equal(window.ObservationStart.AddMinutes(42), window.TradingClosesAt);
        Assert.Equal(window.ObservationStart.AddHours(1), window.ObservationEnd);
    }

    [Fact]
    public void Current_window_is_not_created_after_the_creation_grace()
    {
        var start = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);

        Assert.NotNull(HourlyWindowPlanner.CurrentUtcWindow(start.AddSeconds(179)));
        Assert.Null(HourlyWindowPlanner.CurrentUtcWindow(start.AddSeconds(180)));
        Assert.Null(HourlyWindowPlanner.CurrentUtcWindow(start.AddMinutes(10)));
        Assert.Null(HourlyWindowPlanner.CurrentUtcWindow(start.AddMinutes(42)));
    }

    [Theory]
    [InlineData(60, 42, 0)]
    [InlineData(5, 3, 30)]
    [InlineData(15, 10, 30)]
    public void Trading_closes_after_70_percent_of_any_period(int periodMinutes, int expectedMinutes, int expectedSeconds)
    {
        var start = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddMinutes(periodMinutes);

        var closesAt = HourlyWindowPlanner.TradingClosesAt(start, end);

        Assert.Equal(start.AddMinutes(expectedMinutes).AddSeconds(expectedSeconds), closesAt);
    }

    [Theory]
    [InlineData(100, 101, HourlyCandleDecision.Up)]
    [InlineData(101, 100, HourlyCandleDecision.Down)]
    [InlineData(100, 100, HourlyCandleDecision.Down)]
    public void Equal_or_lower_final_price_resolves_to_not_up(decimal startPrice, decimal finalPrice, HourlyCandleDecision expected)
    {
        Assert.Equal(expected, HourlyCandleResolver.Decide(startPrice, finalPrice));
    }

    [Fact]
    public void Title_uses_the_captured_strike_and_period_duration()
    {
        var title = PriceDirectionMarketCopy.Title("BTC/USDT", 118_500m, TimeSpan.FromHours(1));

        Assert.Equal("Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?", title);
        Assert.Equal("5 минут", PriceDirectionMarketCopy.FormatDurationRu(TimeSpan.FromMinutes(5)));
        Assert.Equal("15 минут", PriceDirectionMarketCopy.FormatDurationRu(TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void Rules_state_that_equal_final_price_is_not_up_and_betting_closes_at_70_percent()
    {
        var rules = PriceDirectionMarketCopy.Rules("BTC/USDT", 118_500m, TimeSpan.FromHours(1));

        Assert.Contains("118 500 USDT", rules, StringComparison.Ordinal);
        Assert.Contains("ниже или равна", rules, StringComparison.Ordinal);
        Assert.Contains("70%", rules, StringComparison.Ordinal);
        Assert.Contains("открытия часовой свечи", rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Automation_keys_are_stable_and_product_ids_are_sanitized()
    {
        var start = new DateTimeOffset(2026, 8, 10, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal("hourly:BTC-USDT:20260810T090000Z", HourlyWindowPlanner.AutomationKey(" btc-usdt ", start));
        Assert.Equal("hourly:live-v2:BTC-USDT:20260810T090000Z", HourlyWindowPlanner.LiveAutomationKey(" btc-usdt ", start));
        Assert.Equal("btc-usdt-20260810-0900", HourlyWindowPlanner.MarketSlug(" btc-usdt ", start));
        Assert.Equal("btc-usdt-20260810-0900-live-v2", HourlyWindowPlanner.LiveMarketSlug(" btc-usdt ", start));
        Assert.Equal("BTC/USDT", HourlyWindowPlanner.DisplaySymbol("btc-usdt"));
        Assert.Throws<DomainException>(() => HourlyWindowPlanner.NormalizeProductId("BTC-USDT/../ETH"));
        Assert.Throws<DomainException>(() => HourlyWindowPlanner.NormalizeProductId("BTC--USDT"));
    }
}
