using System.Text.Json;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class LiveReferenceQuoteRelayTests
{
    private static readonly DateTimeOffset At = new(2026, 8, 13, 12, 0, 1, TimeSpan.Zero);

    [Fact]
    public void Wire_payload_is_exact_camel_case_and_round_trips()
    {
        var payload = LiveReferenceQuoteProtocol.Serialize(
            new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m));

        using var document = JsonDocument.Parse(payload);
        Assert.Equal(["provider", "symbol", "at", "price"],
            document.RootElement.EnumerateObject().Select(x => x.Name));
        Assert.Equal("twelvedata", document.RootElement.GetProperty("provider").GetString());
        Assert.Equal("EUR-USD", document.RootElement.GetProperty("symbol").GetString());
        Assert.EndsWith("Z", document.RootElement.GetProperty("at").GetString());
        Assert.Equal(1.1734m, document.RootElement.GetProperty("price").GetDecimal());

        Assert.True(LiveReferenceQuoteProtocol.TryDeserialize(payload, out var parsed));
        Assert.Equal(new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m), parsed);
    }

    [Theory]
    [InlineData("{\"provider\":\"deriv\",\"symbol\":\"EUR-USD\",\"at\":\"2026-08-13T12:00:01Z\",\"price\":1}")]
    [InlineData("{\"provider\":\"twelvedata\",\"symbol\":\"GBP-USD\",\"at\":\"2026-08-13T12:00:01Z\",\"price\":1}")]
    [InlineData("{\"provider\":\"twelvedata\",\"symbol\":\"EUR-USD\",\"at\":\"2026-08-13T16:00:01+04:00\",\"price\":1}")]
    [InlineData("{\"provider\":\"twelvedata\",\"symbol\":\"EUR-USD\",\"at\":\"2026-08-13T12:00:01Z\",\"price\":0}")]
    [InlineData("{\"Provider\":\"twelvedata\",\"Symbol\":\"EUR-USD\",\"At\":\"2026-08-13T12:00:01Z\",\"Price\":1}")]
    public void Wire_payload_rejects_wrong_identity_symbol_time_price_or_casing(string payload)
    {
        Assert.False(LiveReferenceQuoteProtocol.TryDeserialize(payload, out _));
    }

    [Fact]
    public void Buffer_is_latest_received_wins_and_rejects_strictly_older_ticks_after_flush()
    {
        var buffer = new LiveReferenceQuoteBuffer();
        var first = new LiveReferenceQuote("twelvedata", "XAU-USD", At, 3_350m);
        var sameSecondLater = first with { Price = 3_351m };

        Assert.True(buffer.TryRecord(first));
        Assert.True(buffer.TryRecord(sameSecondLater));
        Assert.Equal(3_351m, Assert.Single(buffer.Drain()).Price);
        Assert.False(buffer.TryRecord(first with { At = At.AddTicks(-1), Price = 3_349m }));

        var newestReceived = sameSecondLater with { Price = 3_352m };
        Assert.True(buffer.TryRecord(newestReceived));
        buffer.Restore([sameSecondLater]);
        Assert.Equal(3_352m, Assert.Single(buffer.Drain()).Price);
    }

    [Fact]
    public void Invalid_quote_never_enters_buffer()
    {
        var buffer = new LiveReferenceQuoteBuffer();

        Assert.False(buffer.TryRecord(new LiveReferenceQuote("twelvedata", "GBP-USD", At, 1m)));
        Assert.False(buffer.TryRecord(new LiveReferenceQuote("deriv", "EUR-USD", At, 1m)));
        Assert.False(buffer.TryRecord(new LiveReferenceQuote("twelvedata", "EUR-USD", At, -1m)));
        Assert.Empty(buffer.Drain());
    }

    [Theory]
    [InlineData(-120_000, true)]
    [InlineData(-120_001, false)]
    [InlineData(5_000, true)]
    [InlineData(5_001, false)]
    public void Freshness_accepts_only_the_closed_receive_time_window(int offsetMilliseconds, bool expected)
    {
        var quote = new LiveReferenceQuote(
            "twelvedata", "EUR-USD", At.AddMilliseconds(offsetMilliseconds), 1.1734m);

        Assert.Equal(expected, LiveReferenceQuoteFreshness.IsCurrent(quote, At));
    }

    [Fact]
    public void Invalid_timestamp_is_rejected_from_every_consumer_and_taints_the_received_bucket()
    {
        var liveQuotes = new TwelveDataLiveQuoteStore();
        var aggregator = new TwelveDataCandleAggregator();
        var relay = new LiveReferenceQuoteBuffer();
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        aggregator.StartSession(start, ["EUR-USD"]);

        for (var minute = 0; minute < 15; minute++)
        {
            var receivedAt = start.AddMinutes(minute).AddSeconds(1);
            var valid = new TwelveDataPriceEvent(
                "EUR-USD", "EUR/USD", receivedAt, 1.17m + minute / 10_000m,
                null, null, null, "Forex", "FOREX", "Forex", "USD", "EUR", "USD");
            Assert.True(TwelveDataLiveQuoteIngestion.TryRecord(
                valid, receivedAt, liveQuotes, aggregator, relay));
        }

        var future = new TwelveDataPriceEvent(
            "EUR-USD", "EUR/USD", start.AddHours(1), 9.99m,
            null, null, null, "Forex", "FOREX", "Forex", "USD", "EUR", "USD");
        Assert.False(TwelveDataLiveQuoteIngestion.TryRecord(
            future, start.AddMinutes(7), liveQuotes, aggregator, relay));

        Assert.True(liveQuotes.TryGetLatest("EUR-USD", out var latest));
        Assert.NotEqual(future, latest);
        Assert.DoesNotContain(relay.Drain(), quote => quote.Price == future.Price);
        var drained = aggregator.DrainClosedWithCompleteness(start.AddMinutes(15));
        Assert.Empty(drained.Candles);
        Assert.Equal(new TwelveDataCandleRecoveryWindow(
            "EUR-USD", start, start.AddMinutes(15)), Assert.Single(drained.RecoveryWindows));
    }

    [Fact]
    public void Malformed_supported_price_taints_only_its_received_bucket()
    {
        var liveQuotes = new TwelveDataLiveQuoteStore();
        var aggregator = new TwelveDataCandleAggregator();
        var relay = new LiveReferenceQuoteBuffer();
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        aggregator.StartSession(start, ["EUR-USD", "XAU-USD"]);

        for (var minute = 0; minute < 15; minute++)
        {
            var receivedAt = start.AddMinutes(minute).AddSeconds(1);
            foreach (var (symbol, providerSymbol, price) in new[]
                     {
                         ("EUR-USD", "EUR/USD", 1.17m + minute / 10_000m),
                         ("XAU-USD", "XAU/USD", 3_350m + minute)
                     })
            {
                var valid = new TwelveDataPriceEvent(
                    symbol, providerSymbol, receivedAt, price,
                    null, null, null, null, null, null, null, null, null);
                Assert.True(TwelveDataLiveQuoteIngestion.TryRecord(
                    valid, receivedAt, liveQuotes, aggregator, relay));
            }
        }

        var malformedSupported = TwelveDataWebSocketParser.Parse(
            """{"event":"price","symbol":"EUR/USD","timestamp":1786622820,"price":1.18,"exchange":42}""");
        Assert.Equal("EUR-USD", malformedSupported.MalformedPriceSymbol);
        Assert.False(TwelveDataLiveQuoteIngestion.TryRecord(
            malformedSupported, start.AddMinutes(7), liveQuotes, aggregator, relay));

        foreach (var symbol in new[] { "GBP/USD", "UNKNOWN" })
        {
            var unsupported = TwelveDataWebSocketParser.Parse(
                $$"""{"event":"price","symbol":"{{symbol}}","timestamp":1786622820,"price":1.18,"exchange":42}""");
            Assert.Null(unsupported.MalformedPriceSymbol);
            Assert.False(TwelveDataLiveQuoteIngestion.TryRecord(
                unsupported, start.AddMinutes(7), liveQuotes, aggregator, relay));
        }

        var drained = aggregator.DrainClosedWithCompleteness(start.AddMinutes(15));
        Assert.Equal("XAU-USD", Assert.Single(drained.Candles).Symbol);
        Assert.Equal(new TwelveDataCandleRecoveryWindow(
            "EUR-USD", start, start.AddMinutes(15)), Assert.Single(drained.RecoveryWindows));
    }
}
