using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class HourlyAutomationEntityTests
{
    [Fact]
    public void Job_tracks_retry_resolution_and_completion_idempotently()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var job = HourlyMarketJob.Create("hourly:BTC-USD:20260810T110000Z", Guid.NewGuid(), Guid.NewGuid(), "BTC-USD",
            now.AddHours(1), now.AddHours(2), now);
        job.MarkTrading(now);
        job.MarkAwaitingCandle(now.AddHours(2));
        job.ScheduleRetry("missing", now.AddHours(2).AddMinutes(2), now.AddHours(2));

        Assert.Equal(1, job.Attempts);
        Assert.Equal(HourlyMarketJobStatus.AwaitingCandle, job.Status);

        var resolutionId = Guid.NewGuid();
        job.MarkResolving(resolutionId, now.AddHours(2).AddMinutes(3), true);
        job.MarkCompleted(now.AddHours(2).AddMinutes(4));
        job.MarkCompleted(now.AddHours(2).AddMinutes(5));

        Assert.Equal(2, job.Attempts);
        Assert.Equal(resolutionId, job.ResolutionId);
        Assert.Equal(HourlyMarketJobStatus.Completed, job.Status);
        Assert.Equal(now.AddHours(2).AddMinutes(4), job.CompletedAt);
    }

    [Fact]
    public void Immutable_reference_candle_rejects_inconsistent_ohlc_values()
    {
        var start = new DateTimeOffset(2026, 8, 10, 11, 0, 0, TimeSpan.Zero);

        Assert.Throws<DomainException>(() => ReferenceCandle.Create(Guid.NewGuid(), Guid.NewGuid(), "coinbase", "BTC-USD",
            start, start.AddHours(1), low: 101, high: 105, open: 100, close: 104, volume: 10, "{}", null, start.AddHours(1)));
    }

    [Fact]
    public void Price_direction_market_records_expected_candle_end()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usd-1100", "BTC hourly", "Rules", MarketTemplate.PriceDirection,
            now, now.AddHours(1), now);

        market.ConfigureCoinbase("BTC-USD", "ONE_HOUR", now.AddHours(2));

        Assert.Equal(now.AddHours(2), market.ExpectedResolutionAt);
    }
}
