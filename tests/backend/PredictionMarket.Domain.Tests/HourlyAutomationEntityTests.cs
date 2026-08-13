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
        var job = HourlyMarketJob.Create("hourly:BTC-USDT:20260810T110000Z", Guid.NewGuid(), Guid.NewGuid(), "BTC-USDT",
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

        Assert.Throws<DomainException>(() => ReferenceCandle.Create(Guid.NewGuid(), Guid.NewGuid(), "binance", "BTC-USDT",
            start, start.AddHours(1), low: 101, high: 105, open: 100, close: 104, volume: 10, "{}", null, start.AddHours(1)));
    }

    [Fact]
    public void Rest_observation_normalizes_and_preserves_immutable_evidence()
    {
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var observedAt = start.AddHours(1).AddMinutes(2);

        var observation = TwelveDataRestObservation.Create(" eur-usd ", "1H", start, start.AddHours(1),
            new string('A', 64), 4, 1.1m, 1.2m, 1.0m, 1.15m, 0m,
            " https://api.twelvedata.com/time_series ", observedAt);

        Assert.Equal("EUR-USD", observation.Symbol);
        Assert.Equal("1h", observation.Interval);
        Assert.Equal(new string('a', 64), observation.SeriesFingerprint);
        Assert.Equal(4, observation.CandleCount);
        Assert.Equal((1.1m, 1.2m, 1.0m, 1.15m, 0m),
            (observation.Open, observation.High, observation.Low, observation.Close, observation.Volume));
        Assert.Equal("https://api.twelvedata.com/time_series", observation.EvidenceSource);
        Assert.Equal(observedAt, observation.ObservedAt);
    }

    [Theory]
    [InlineData("short", 4, 1.1, 1.2, 1.0, 1.15, 0, "https://example.test")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaag", 4, 1.1, 1.2, 1.0, 1.15, 0, "https://example.test")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 0, 1.1, 1.2, 1.0, 1.15, 0, "https://example.test")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 4, 1.1, 1.0, 1.0, 1.15, 0, "https://example.test")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 4, 1.1, 1.2, 1.0, 1.15, -1, "https://example.test")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 4, 1.1, 1.2, 1.0, 1.15, 0, "")]
    public void Rest_observation_rejects_invalid_evidence(string fingerprint, int count, double open,
        double high, double low, double close, double volume, string evidenceSource)
    {
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

        Assert.Throws<DomainException>(() => TwelveDataRestObservation.Create("EUR-USD", "1h", start,
            start.AddHours(1), fingerprint, count, (decimal)open, (decimal)high, (decimal)low, (decimal)close,
            (decimal)volume, evidenceSource, start.AddHours(1)));
    }

    [Fact]
    public void Rest_observation_rejects_a_non_exact_window()
    {
        var start = new DateTimeOffset(2026, 8, 13, 12, 1, 0, TimeSpan.Zero);

        Assert.Throws<DomainException>(() => TwelveDataRestObservation.Create("EUR-USD", "1h", start,
            start.AddHours(1), new string('a', 64), 4, 1.1m, 1.2m, 1.0m, 1.15m, 0m,
            "https://example.test", start.AddHours(1)));
    }

    [Fact]
    public void Price_direction_market_records_expected_candle_end()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usd-1100", "BTC hourly", "Rules", MarketTemplate.PriceDirection,
            now, now.AddHours(1), now);

        market.ConfigureBinance("BTC-USDT", "1h", now.AddHours(2), 118_500m);

        Assert.Equal(now.AddHours(2), market.ExpectedResolutionAt);
        Assert.Equal("binance", market.SourceProvider);
        Assert.Equal("BTC-USDT", market.SourceSymbol);
        Assert.Equal("1h", market.SourceInterval);
        Assert.Equal(118_500m, market.StrikePrice);
    }

    [Fact]
    public void Mock_source_must_be_explicit_in_market_metadata()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-mock", "BTC mock hourly", "Test rules",
            MarketTemplate.PriceDirection, now, now.AddHours(1), now);

        market.ConfigureMock("BTC-USDT", "1h", now.AddHours(2));

        Assert.Equal("mock", market.SourceProvider);
    }

    [Theory]
    [InlineData("BTC-USD", "1h")]
    [InlineData("BTC-USDT", "ONE_HOUR")]
    public void Price_direction_market_rejects_unsupported_binance_source(string symbol, string interval)
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-source", "BTC/USDT hourly", "Rules",
            MarketTemplate.PriceDirection, now, now.AddHours(1), now);

        Assert.Throws<DomainException>(() => market.ConfigureBinance(symbol, interval, now.AddHours(2)));
    }

    [Fact]
    public void New_twelve_data_market_rejects_a_legacy_symbol()
    {
        var now = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "legacy-forex-source", "Legacy Forex", "Rules",
            MarketTemplate.PriceDirection, now, now.AddHours(1), now);

        Assert.Throws<DomainException>(() =>
            market.ConfigureTwelveData("GBP-USD", "1h", now.AddHours(1), 1.25m));
    }

    [Fact]
    public void Strike_price_must_be_positive_and_is_stored_on_the_draft_market()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-strike", "BTC/USDT hourly", "Rules",
            MarketTemplate.PriceDirection, now, now.AddMinutes(42), now);

        Assert.Throws<DomainException>(() => market.ConfigureBinance("BTC-USDT", "1h", now.AddHours(1), 0m));
        market.ConfigureBinance("BTC-USDT", "1h", now.AddHours(1), 118_500.12m);
        Assert.Equal(118_500.12m, market.StrikePrice);
    }

    [Fact]
    public void Expected_resolution_may_equal_market_close()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-close", "BTC/USDT hourly", "Rules",
            MarketTemplate.PriceDirection, now, now.AddHours(1), now, now.AddMinutes(42));

        market.ConfigureBinance("BTC-USDT", "1h", now.AddHours(1), 118_500m);

        Assert.Equal(now.AddHours(1), market.ExpectedResolutionAt);
        Assert.Equal(now.AddMinutes(42), market.TradingClosesAt);
    }

    [Fact]
    public void Unopened_forward_market_can_be_abandoned_before_it_opens()
    {
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-abandon", "BTC/USDT hourly", "Rules",
            MarketTemplate.PriceDirection, now.AddHours(2), now.AddHours(3), now);
        market.ConfigureBinance("BTC-USDT", "1h", now.AddHours(3), 118_500m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Schedule(now);

        market.AbandonUnopened(now);

        Assert.Equal(MarketStatus.Cancelled, market.Status);
        Assert.Equal(market.OpensAt, market.TradingEndedAt);
    }
}
