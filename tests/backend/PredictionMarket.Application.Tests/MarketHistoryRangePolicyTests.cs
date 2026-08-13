using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Application.Tests;

public sealed class MarketHistoryRangePolicyTests
{
    [Theory]
    [InlineData("1h", MarketHistoryRange.OneHour, 60)]
    [InlineData("1d", MarketHistoryRange.OneDay, 300)]
    [InlineData("1w", MarketHistoryRange.OneWeek, 3_600)]
    [InlineData("1mo", MarketHistoryRange.OneMonth, 21_600)]
    [InlineData("all", MarketHistoryRange.All, 86_400)]
    [InlineData("1H", MarketHistoryRange.OneHour, 60)]
    [InlineData("1D", MarketHistoryRange.OneDay, 300)]
    [InlineData("1Mo", MarketHistoryRange.OneMonth, 21_600)]
    [InlineData("ALL", MarketHistoryRange.All, 86_400)]
    [InlineData("  1d  ", MarketHistoryRange.OneDay, 300)]
    public void Whitelisted_ranges_have_stable_bucket_sizes(
        string input,
        MarketHistoryRange expected,
        int expectedBucketSeconds)
    {
        Assert.True(MarketHistoryRangePolicy.TryParse(input, out var parsed));
        Assert.Equal(expected, parsed);
        Assert.Equal(expectedBucketSeconds, MarketHistoryRangePolicy.Get(parsed).BucketSeconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("24h")]
    [InlineData("year")]
    [InlineData("1 h")]
    public void Unknown_ranges_are_rejected(string input) =>
        Assert.False(MarketHistoryRangePolicy.TryParse(input, out _));
}
