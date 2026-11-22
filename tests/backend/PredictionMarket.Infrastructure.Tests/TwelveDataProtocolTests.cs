using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TwelveDataProtocolTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("EUR-USD", "EUR/USD")]
    [InlineData("GBP-USD", "GBP/USD")]
    [InlineData("USD-JPY", "USD/JPY")]
    [InlineData("AUD-USD", "AUD/USD")]
    [InlineData("XAU-USD", "XAU/USD")]
    [InlineData("XAG-USD", "XAG/USD")]
    [InlineData("WTI-USD", "WTI/USD")]
    [InlineData("XBR-USD", "XBR/USD")]
    public void Known_symbols_map_strictly_in_both_directions_for_existing_market_identity(
        string internalSymbol, string providerSymbol)
    {
        Assert.Equal(providerSymbol, TwelveDataSymbols.ToProvider(internalSymbol));
        Assert.Equal(internalSymbol, TwelveDataSymbols.FromProvider(providerSymbol));
    }

    [Fact]
    public void Production_allowlist_contains_only_eur_usd_and_xau_usd()
    {
        Assert.Equal(["EUR-USD", "XAU-USD"], TwelveDataSymbols.SupportedInternalSymbols);
        Assert.True(TwelveDataSymbols.IsSupportedInternalSymbol("EUR-USD"));
        Assert.True(TwelveDataSymbols.IsSupportedInternalSymbol("XAU-USD"));
        Assert.False(TwelveDataSymbols.IsSupportedInternalSymbol("GBP-USD"));
    }

    [Fact]
    public void Symbols_reject_aliases_and_case_variants()
    {
        Assert.Throws<ArgumentException>(() => TwelveDataSymbols.ToProvider("eur-usd"));
        Assert.Throws<ArgumentException>(() => TwelveDataSymbols.ToProvider("XTI-USD"));
        Assert.Throws<ArgumentException>(() => TwelveDataSymbols.FromProvider("XAUUSD"));
    }

    [Fact]
    public void Time_series_uri_is_credential_free_and_exact()
    {
        var uri = TwelveDataEndpoints.CreateTimeSeriesUri(new Uri("https://api.twelvedata.com/"),
            ["EUR-USD", "XAU-USD"], Start, Start.AddMinutes(30));

        Assert.Equal("/time_series", uri.AbsolutePath);
        Assert.Contains("symbol=EUR%2FUSD%2CXAU%2FUSD", uri.Query);
        Assert.Contains("interval=15min", uri.Query);
        Assert.Contains("start_date=2026-08-13%2012%3A00%3A00", uri.Query);
        Assert.Contains("end_date=2026-08-13%2012%3A15%3A00", uri.Query);
        Assert.Contains("timezone=UTC", uri.Query);
        Assert.Contains("outputsize=2", uri.Query);
        Assert.DoesNotContain("key", uri.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Minute_time_series_uri_requests_only_the_exact_completed_boundary_candle()
    {
        var uri = TwelveDataEndpoints.CreateMinuteTimeSeriesUri(new Uri("https://api.twelvedata.com/"),
            ["EUR-USD", "XAU-USD"], Start, Start.AddMinutes(1));

        Assert.Contains("symbol=EUR%2FUSD%2CXAU%2FUSD", uri.Query);
        Assert.Contains("interval=1min", uri.Query);
        Assert.Contains("start_date=2026-08-13%2012%3A00%3A00", uri.Query);
        Assert.Contains("end_date=2026-08-13%2012%3A00%3A00", uri.Query);
        Assert.Contains("timezone=UTC", uri.Query);
        Assert.Contains("outputsize=1", uri.Query);
        Assert.DoesNotContain("key", uri.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Public_websocket_and_rest_protocols_reject_legacy_symbols()
    {
        Assert.Throws<ArgumentException>(() => TwelveDataEndpoints.CreateTimeSeriesUri(
            new Uri("https://api.twelvedata.com/"), ["GBP-USD"], Start, Start.AddMinutes(15)));
        Assert.Throws<ArgumentException>(() => TwelveDataTimeSeriesParser.ParseAvailable15Minutes(
            "{}", ["GBP-USD"], Start, Start.AddMinutes(15)));
        Assert.Throws<ArgumentException>(() => TwelveDataWebSocketActions.Subscribe(["GBP-USD"]));
        Assert.False(TwelveDataWebSocketParser.Parse(
            "{\"event\":\"price\",\"symbol\":\"GBP/USD\",\"timestamp\":1786622400,\"price\":1}").IsSuccess);
    }

    [Fact]
    public void Endpoints_reject_credentials_redirectable_hosts_and_non_tls()
    {
        Assert.Throws<ArgumentException>(() => TwelveDataEndpoints.ValidateRestBaseAddress(
            new Uri("https://api.twelvedata.com/?apikey=secret")));
        Assert.Throws<ArgumentException>(() => TwelveDataEndpoints.ValidateRestBaseAddress(
            new Uri("http://api.twelvedata.com/")));
        Assert.Throws<ArgumentException>(() => TwelveDataEndpoints.ValidateRestBaseAddress(
            new Uri("https://api.twelvedata.com.example/")));
        Assert.Equal("wss", TwelveDataEndpoints.ValidateWebSocketBaseAddress(
            new Uri("wss://ws.twelvedata.com/v1/quotes/price")).Scheme);
    }

    [Fact]
    public void WebSocket_price_parses_decimal_timestamp_and_optional_fields()
    {
        var result = TwelveDataWebSocketParser.Parse("""
            {"event":"price","symbol":"EUR/USD","timestamp":1786622400,"price":"1.1734",
             "bid":1.1733,"ask":"1.1735","day_volume":null,"exchange":"Forex","mic_code":"FOREX",
             "type":"Forex","currency":"USD","base":"EUR","quote":"USD"}
            """);

        Assert.True(result.IsSuccess);
        var price = Assert.IsType<TwelveDataPriceEvent>(result.Message);
        Assert.Equal("EUR-USD", price.Symbol);
        Assert.Equal(1.1734m, price.Price);
        Assert.Equal(1.1733m, price.Bid);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1786622400), price.Timestamp);
        Assert.Null(price.DayVolume);
    }

    [Theory]
    [InlineData("{\"event\":\"price\",\"symbol\":\"XAUUSD\",\"timestamp\":1786622400,\"price\":1}", null)]
    [InlineData("{\"event\":\"price\",\"symbol\":\"GBP/USD\",\"timestamp\":1786622400,\"price\":1}", null)]
    [InlineData("{\"event\":\"price\",\"symbol\":\"XAU/USD\",\"timestamp\":1.5,\"price\":1}", "XAU-USD")]
    [InlineData("{\"event\":\"price\",\"symbol\":\"XAU/USD\",\"timestamp\":1786622400,\"price\":0}", "XAU-USD")]
    [InlineData("{\"event\":\"price\",\"symbol\":\"XAU/USD\",\"timestamp\":1786622400,\"price\":1,\"bid\":\"bad\"}", "XAU-USD")]
    [InlineData("{\"event\":\"price\",\"symbol\":\"XAU/USD\",\"timestamp\":1786622400,\"price\":1,\"exchange\":42}", "XAU-USD")]
    public void WebSocket_price_rejects_unsupported_or_malformed_data(
        string json,
        string? expectedMalformedPriceSymbol)
    {
        var result = TwelveDataWebSocketParser.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.NotNull(result.Error);
        Assert.Equal(expectedMalformedPriceSymbol, result.MalformedPriceSymbol);
    }

    [Fact]
    public void WebSocket_subscription_preserves_partial_failures()
    {
        var result = TwelveDataWebSocketParser.Parse("""
            {"event":"subscribe-status","status":"ok",
             "success":[{"symbol":"EUR/USD","type":"Forex"}],
             "fails":[{"symbol":"XAU/USD","code":404,"message":"not available on plan"}]}
            """);

        var status = Assert.IsType<TwelveDataSubscribeStatusEvent>(result.Message);
        Assert.Equal("EUR-USD", Assert.Single(status.Successes).Symbol);
        var failure = Assert.Single(status.Failures);
        Assert.Equal("XAU-USD", failure.Symbol);
        Assert.Equal("404", failure.Code);
        Assert.Equal("not available on plan", failure.Message);
    }

    [Fact]
    public void WebSocket_subscription_accepts_provider_null_for_an_empty_failure_list()
    {
        // Twelve Data uses null, rather than [], when every requested symbol was accepted. Rejecting this real
        // provider shape leaves every subscription pending forever even though the stream is healthy.
        var result = TwelveDataWebSocketParser.Parse("""
            {"event":"subscribe-status","status":"ok",
             "success":[
               {"symbol":"EUR/USD","exchange":"PHYSICAL CURRENCY","type":"PHYSICAL_CURRENCY"},
               {"symbol":"XAU/USD","exchange":"COMMODITY","type":"PRECIOUS_METAL"}],
             "fails":null}
            """);

        var status = Assert.IsType<TwelveDataSubscribeStatusEvent>(result.Message);
        Assert.Equal(["EUR-USD", "XAU-USD"], status.Successes.Select(x => x.Symbol));
        Assert.Empty(status.Failures);
    }

    [Fact]
    public void WebSocket_subscription_accepts_provider_null_for_an_empty_success_list()
    {
        var result = TwelveDataWebSocketParser.Parse("""
            {"event":"subscribe-status","status":"failed","success":null,
             "fails":[{"symbol":"XAU/USD","code":403,"message":"not available on plan"}]}
            """);

        var status = Assert.IsType<TwelveDataSubscribeStatusEvent>(result.Message);
        Assert.Empty(status.Successes);
        Assert.Equal("XAU-USD", Assert.Single(status.Failures).Symbol);
    }

    [Fact]
    public void WebSocket_subscription_accepts_provider_symbol_only_failures()
    {
        var result = TwelveDataWebSocketParser.Parse("""
             {"event":"subscribe-status","status":"warning",
             "success":[{"symbol":"EUR/USD"}],"fails":[{"symbol":"XAU/USD"}]}
            """);

        var status = Assert.IsType<TwelveDataSubscribeStatusEvent>(result.Message);
        Assert.Equal("warning", status.Status);
        Assert.Equal("XAU-USD", Assert.Single(status.Failures).Symbol);
    }

    [Fact]
    public void A_symbol_outside_the_allowlist_does_not_discard_the_acknowledgement()
    {
        // The provider echoes the whole session subscription set. Discarding the acknowledgement because of a symbol
        // this platform does not track would also discard the REST-fallback bookkeeping for the ones it does.
        var result = TwelveDataWebSocketParser.Parse(
            """
            {"event":"subscribe-status","status":"ok",
             "success":[{"symbol":"EUR/USD","type":"Forex"},{"symbol":"GBP/USD","type":"Forex"},{"symbol":"XAU/USD","type":"Forex"}],
             "fails":[{"symbol":"WTI/USD","code":404,"message":"not available on plan"}]}
            """);

        var status = Assert.IsType<TwelveDataSubscribeStatusEvent>(result.Message);
        Assert.Equal(["EUR-USD", "XAU-USD"], status.Successes.Select(x => x.Symbol));
        Assert.Empty(status.Failures);
    }

    [Fact]
    public void A_structurally_broken_subscription_entry_is_still_invalid()
    {
        var missingSymbol = TwelveDataWebSocketParser.Parse(
            """
            {"event":"subscribe-status","status":"ok","success":[{"type":"Forex"}],"fails":[]}
            """);
        Assert.Null(missingSymbol.Message);

        var brokenFailure = TwelveDataWebSocketParser.Parse(
            """
            {"event":"subscribe-status","status":"ok","success":[],"fails":[12345]}
            """);
        Assert.Null(brokenFailure.Message);
    }

    [Fact]
    public void WebSocket_heartbeat_and_error_are_distinguished()
    {
        var heartbeat = TwelveDataWebSocketParser.Parse(
            "{\"event\":\"heartbeat\",\"status\":\"ok\",\"timestamp\":1786622400}");
        var error = TwelveDataWebSocketParser.Parse(
            "{\"event\":\"error\",\"code\":401,\"message\":\"unauthorized\"}");

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1786622400),
            Assert.IsType<TwelveDataHeartbeatEvent>(heartbeat.Message).Timestamp);
        Assert.Equal("401", Assert.IsType<TwelveDataErrorEvent>(error.Message).Code);
    }

    [Fact]
    public void Single_time_series_accepts_provider_metadata_without_timezone_and_nullable_or_missing_volume()
    {
        var result = TwelveDataTimeSeriesParser.ParseExact15Minutes("""
            {"meta":{"symbol":"EUR/USD","interval":"15min","currency_base":"Euro","currency_quote":"US Dollar","type":"Physical Currency"},"values":[
              {"datetime":"2026-08-13 12:15:00","open":"1.1","high":"1.3","low":"1.0","close":"1.2","volume":null},
              {"datetime":"2026-08-13 12:00:00","open":"1.0","high":"1.2","low":"0.9","close":"1.1"}
            ],"status":"ok"}
            """, ["EUR-USD"], Start, Start.AddMinutes(30));

        Assert.True(result.IsComplete);
        var bars = result.Series["EUR-USD"];
        Assert.Equal([Start, Start.AddMinutes(15)], bars.Select(x => x.Start));
        Assert.All(bars, x => Assert.Null(x.Volume));
        Assert.Equal(Start.AddMinutes(30), bars[^1].End);
    }

    [Fact]
    public void Batch_time_series_keeps_valid_symbols_and_reports_provider_errors_per_symbol()
    {
        var result = TwelveDataTimeSeriesParser.ParseExact15Minutes("""
            {"EUR/USD":{"meta":{"symbol":"EUR/USD","interval":"15min","timezone":"UTC"},"values":[
               {"datetime":"2026-08-13 12:00:00","open":"1","high":"1.2","low":"0.9","close":"1.1","volume":"10"}
             ],"status":"ok"},
             "XAU/USD":{"status":"error","code":404,"message":"not available on plan"}}
            """, ["EUR-USD", "XAU-USD"], Start, Start.AddMinutes(15));

        Assert.Single(result.Series);
        Assert.Equal(10m, Assert.Single(result.Series["EUR-USD"]).Volume);
        Assert.Equal("not available on plan", result.Errors["XAU-USD"]);
    }

    [Fact]
    public void Exact_minute_batch_keeps_valid_boundary_bar_and_per_symbol_error()
    {
        var result = TwelveDataTimeSeriesParser.ParseExactMinutes("""
            {"EUR/USD":{"meta":{"symbol":"EUR/USD","interval":"1min"},"values":[
               {"datetime":"2026-08-13 12:00:00","open":"1.31","high":"1.32","low":"1.30","close":"1.315"}
             ],"status":"ok"},
             "XAU/USD":{"status":"error","code":403,"message":"not available on plan"}}
            """, ["EUR-USD", "XAU-USD"], Start, Start.AddMinutes(1));

        var bar = Assert.Single(result.Series["EUR-USD"]);
        Assert.Equal(Start, bar.Start);
        Assert.Equal(Start.AddMinutes(1), bar.End);
        Assert.Equal(1.31m, bar.Open);
        Assert.Null(bar.Volume);
        Assert.Equal("not available on plan", result.Errors["XAU-USD"]);
    }

    [Theory]
    [InlineData("{\"meta\":{\"symbol\":\"XAU/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"},\"values\":[]}", "metadata")]
    [InlineData("{\"meta\":{\"symbol\":\"XAU/USD\",\"interval\":\"1min\",\"timezone\":\"UTC\"},\"values\":[]}", "every exact")]
    [InlineData("{\"meta\":{\"symbol\":\"XAU/USD\",\"interval\":\"1min\",\"timezone\":\"Europe/London\"},\"values\":[]}", "metadata")]
    public void Exact_minute_rejects_wrong_metadata_or_incomplete_window(string json, string errorPart)
    {
        var result = TwelveDataTimeSeriesParser.ParseExactMinutes(
            json, ["XAU-USD"], Start, Start.AddMinutes(1));

        Assert.Empty(result.Series);
        Assert.Contains(errorPart, result.Errors["XAU-USD"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Available_time_series_accepts_aligned_session_gaps_and_provider_confirmed_empty_windows()
    {
        var result = TwelveDataTimeSeriesParser.ParseAvailable15Minutes("""
            {"EUR/USD":{"meta":{"symbol":"EUR/USD","interval":"15min","timezone":"UTC"},"values":[
               {"datetime":"2026-08-13 12:00:00","open":"1","high":"1.2","low":"0.9","close":"1.1"},
               {"datetime":"2026-08-13 12:45:00","open":"1.1","high":"1.3","low":"1","close":"1.2"}
             ],"status":"ok"},
             "XAU/USD":{"meta":{"symbol":"XAU/USD","interval":"15min","timezone":"UTC"},"values":[],"status":"ok"}}
            """, ["EUR-USD", "XAU-USD"], Start, Start.AddHours(1));

        Assert.True(result.IsComplete);
        Assert.Equal([Start, Start.AddMinutes(45)], result.Series["EUR-USD"].Select(bar => bar.Start));
        Assert.Empty(result.Series["XAU-USD"]);
    }

    [Fact]
    public void Available_time_series_does_not_treat_provider_errors_as_closed_sessions()
    {
        var result = TwelveDataTimeSeriesParser.ParseAvailable15Minutes(
            "{\"status\":\"error\",\"code\":429,\"message\":\"rate limited\"}",
            ["EUR-USD"], Start, Start.AddHours(1));

        Assert.Empty(result.Series);
        Assert.Contains("rate limited", result.Errors["EUR-USD"], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{\"meta\":{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"},\"values\":[]}", "every exact")]
    [InlineData("{\"meta\":{\"symbol\":\"EUR/USD\",\"interval\":\"1h\",\"timezone\":\"UTC\"},\"values\":[]}", "metadata")]
    [InlineData("{\"meta\":{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"},\"values\":[{\"datetime\":\"2026-08-13 12:00:00\",\"open\":\"1\",\"high\":\"0.8\",\"low\":\"0.9\",\"close\":\"1.1\"}]}", "inconsistent")]
    [InlineData("{\"meta\":{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"},\"values\":[{\"datetime\":\"2026-08-13T16:00:00+04:00\",\"open\":\"1\",\"high\":\"1.2\",\"low\":\"0.9\",\"close\":\"1.1\"}]}", "malformed")]
    public void Time_series_rejects_wrong_interval_inconsistent_or_non_utc_candles(string json, string errorPart)
    {
        var result = TwelveDataTimeSeriesParser.ParseExact15Minutes(json, ["EUR-USD"], Start, Start.AddMinutes(15));

        Assert.Empty(result.Series);
        Assert.Contains(errorPart, result.Errors["EUR-USD"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Time_series_rejects_duplicates_and_malformed_volume()
    {
        const string candle = "{\"datetime\":\"2026-08-13 12:00:00\",\"open\":\"1\",\"high\":\"1.2\",\"low\":\"0.9\",\"close\":\"1.1\",\"volume\":\"bad\"}";
        var result = TwelveDataTimeSeriesParser.ParseExact15Minutes(
            $"{{\"meta\":{{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"}},\"values\":[{candle}]}}",
            ["EUR-USD"], Start, Start.AddMinutes(15));

        Assert.Contains("malformed", result.Errors["EUR-USD"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Credit_limiter_resets_at_the_next_utc_minute_with_testable_clock()
    {
        var clock = new MutableTimeProvider(Start);
        var limiter = new TwelveDataCreditLimiter(clock);

        Assert.True(limiter.TryAcquire(8, out var firstRetry));
        Assert.Equal(TimeSpan.Zero, firstRetry);
        Assert.False(limiter.TryAcquire(1, out var retry));
        Assert.Equal(TimeSpan.FromMinutes(1), retry);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryAcquire(1, out _));
    }

    [Fact]
    public async Task Refused_daily_background_reservations_leave_the_minute_capacity_for_a_market()
    {
        var clock = new MutableTimeProvider(Start);
        var limiter = new TwelveDataCreditLimiter(clock, creditsPerMinute: 4, creditsPerDay: 12);
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await limiter.TryAcquireAsync(3, background: false)).Acquired);
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        for (var i = 0; i < 3; i++)
            Assert.False((await limiter.TryAcquireAsync(1, background: true)).Acquired);
        Assert.True((await limiter.TryAcquireAsync(3, background: false)).Acquired);
    }

    [Fact]
    public void Background_recovery_reserves_minute_and_daily_capacity_for_market_critical_requests()
    {
        var clock = new MutableTimeProvider(Start);
        var minute = new TwelveDataCreditLimiter(clock);

        Assert.True(minute.TryAcquireBackground(7, out _));
        Assert.False(minute.TryAcquireBackground(1, out _));
        Assert.True(minute.TryAcquire(1, out _));

        var daily = new TwelveDataCreditLimiter(clock, creditsPerMinute: 8, creditsPerDay: 8);
        Assert.True(daily.TryAcquireBackground(6, out _));
        Assert.False(daily.TryAcquireBackground(1, out _));
        Assert.True(daily.TryAcquire(2, out _));
    }
}
