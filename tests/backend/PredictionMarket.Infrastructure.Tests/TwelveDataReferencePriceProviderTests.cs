using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TwelveDataReferencePriceProviderTests
{
    private const string Secret = "testkey12345678";
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<DateTimeOffset, DateTimeOffset> ExactPeriodWindows => new()
    {
        { Start, Start.AddHours(1) },
        { new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 8, 14, 0, 0, 0, TimeSpan.Zero) },
        { new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero) },
        { new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) }
    };

    [Theory]
    [MemberData(nameof(ExactPeriodWindows))]
    public void Aggregate_supports_every_market_period_from_contiguous_15m_bars(
        DateTimeOffset start, DateTimeOffset end)
    {
        var count = checked((int)((end - start).TotalMinutes / 15));
        var bars = Enumerable.Range(0, count).Select(index => new TwelveDataBar(
            "EUR-USD",
            start.AddMinutes(15 * index),
            start.AddMinutes(15 * (index + 1)),
            100m + index,
            102m + index,
            99m + index,
            101m + index,
            1m)).ToArray();

        var aggregate = TwelveDataReferencePriceProvider.Aggregate(
            "EUR-USD", start, end, bars);

        Assert.Equal(start, aggregate.WindowStart);
        Assert.Equal(end, aggregate.WindowEnd);
        Assert.Equal(100m, aggregate.Open);
        Assert.Equal(100m + count, aggregate.Close);
        Assert.Equal(99m, aggregate.Low);
        Assert.Equal(101m + count, aggregate.High);
        Assert.Equal(count, aggregate.Volume);
    }

    [Fact]
    public async Task Final_uses_complete_stored_series_and_matching_delayed_rest_observation()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonHour());
        var provider = CreateProvider(db, handler);

        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100m, result.Candle!.Open);
        Assert.Equal(104m, result.Candle.Close);
        Assert.Equal(99m, result.Candle.Low);
        Assert.Equal(105m, result.Candle.High);
        Assert.StartsWith("quote-store://twelvedata/", result.Candle.SourceUrl, StringComparison.Ordinal);
        Assert.StartsWith("https://api.twelvedata.com/time_series?", result.Candle.VerificationSourceUrl,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Candle.VerificationSourceUrl!, StringComparison.Ordinal);
        Assert.Equal("apikey", handler.Authorization?.Scheme);
        Assert.Equal(Secret, handler.Authorization?.Parameter);
        Assert.DoesNotContain("apikey", handler.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Final_is_retryable_when_rest_cannot_confirm_the_sparse_stored_series()
    {
        await using var db = CreateDb();
        SeedHour(db, skipIndex: 2);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => "{\"status\":\"error\",\"message\":\"not available\"}");
        var provider = CreateProvider(db, handler);

        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("stability observation is unavailable", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Gap_recovery_persists_exact_rest_bar_then_requires_a_later_stability_pass()
    {
        await using var db = CreateDb();
        SeedHour(db, skipIndex: 2);
        await db.SaveChangesAsync();
        var request = 0;
        var handler = new RecordingHandler(_ => request++ == 0 ? JsonBars(2, 1) : JsonHour());
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var provider = CreateProvider(db, handler, clock);

        var recovery = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(recovery.IsAvailable);
        Assert.Contains("Recovered 1", recovery.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, await db.QuoteCandles.CountAsync());

        clock.Advance(TimeSpan.FromSeconds(3));
        var verified = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(verified.IsAvailable);
        Assert.Equal(104m, verified.Candle!.Close);
    }

    [Fact]
    public async Task Final_is_retryable_when_stored_and_rest_ohlc_differ()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));
        var provider = CreateProvider(db, handler);

        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("do not match", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Final_uses_last_available_session_close_across_weekend_or_holiday_gaps()
    {
        var dayStart = new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero);
        var end = dayStart.AddDays(1);
        await using var db = CreateDb();
        db.QuoteCandles.AddRange(
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", dayStart, dayStart.AddMinutes(15),
                1.10m, 1.12m, 1.09m, 1.11m, null, "websocket", end.AddMinutes(1)),
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", dayStart.AddHours(20).AddMinutes(45),
                dayStart.AddHours(21), 1.20m, 1.23m, 1.19m, 1.22m, null, "websocket", end.AddMinutes(1)));
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonSparse(
            (dayStart, 1.10m, 1.12m, 1.09m, 1.11m),
            (dayStart.AddHours(20).AddMinutes(45), 1.20m, 1.23m, 1.19m, 1.22m)));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(end.AddMinutes(3)));

        var result = await provider.FetchFinalAsync("EUR-USD", "1d", dayStart, end);

        Assert.True(result.IsAvailable);
        Assert.Equal(dayStart, result.Candle!.WindowStart);
        Assert.Equal(end, result.Candle.WindowEnd);
        Assert.Equal(1.10m, result.Candle.Open);
        Assert.Equal(1.22m, result.Candle.Close);
        Assert.Equal(1.23m, result.Candle.High);
        Assert.Equal(1.09m, result.Candle.Low);
        var daily = await db.QuoteCandles.AsNoTracking().SingleAsync(candle => candle.Interval == "1d");
        Assert.Equal("verified-session-15m", daily.Source);
        Assert.Equal(1.10m, daily.Open);
        Assert.Equal(1.22m, daily.Close);
        Assert.Null(daily.Volume);
    }

    [Fact]
    public async Task Final_rejects_a_different_session_timestamp_set_even_when_aggregate_ohlc_matches()
    {
        await using var db = CreateDb();
        db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", "EUR-USD", "15m",
            Start, Start.AddMinutes(15), 1m, 2m, 0.5m, 1.5m, null, "websocket", Start.AddHours(2)));
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonSparse(
            (Start.AddMinutes(15), 1m, 2m, 0.5m, 1.5m)));
        var clock = new MutableTimeProvider(Start.AddHours(3));
        var provider = CreateProvider(db, handler, clock);

        var recovery = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.Contains("Recovered 1", recovery.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(result.IsAvailable);
        Assert.Contains("timestamps or OHLC", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Period_start_uses_first_live_tick_without_waiting_for_15m_close_or_rest()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", Start.AddSeconds(1), 100.25m,
            null, null, null, "Forex", null, "Forex", "USD", "EUR", "USD"));
        var subscriptions = ActiveSubscriptions(Start, "EUR-USD");
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)), liveQuotes,
            subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.25m, result.Candle!.Open);
        Assert.StartsWith("quote-live://twelvedata/", result.Candle.SourceUrl, StringComparison.Ordinal);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task Period_start_rejects_a_late_live_tick_when_the_websocket_did_not_cover_the_boundary()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", Start.AddMinutes(2), 100.25m,
            null, null, null, "Forex", null, "Forex", "USD", "EUR", "USD"));
        var subscriptions = ActiveSubscriptions(Start.AddMinutes(2), "EUR-USD");
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)), liveQuotes,
            subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Active_subscription_without_a_boundary_tick_uses_the_closed_exact_minute_fallback()
    {
        await using var db = CreateDb();
        var subscriptions = ActiveSubscriptions(Start, "EUR-USD");
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)),
            subscriptions: subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Period_start_waits_for_exact_first_minute_before_rest_fallback()
    {
        await using var db = CreateDb();
        var subscriptions = FailedSubscriptions("GBP-USD");
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddSeconds(59)),
            subscriptions: subscriptions);

        var result = await provider.FetchPeriodStartAsync("GBP-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("after the first 1m candle closes", result.RetryableError!,
            StringComparison.OrdinalIgnoreCase);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task Failed_subscription_uses_exact_first_minute_open_as_period_start()
    {
        await using var db = CreateDb();
        var handler = new RecordingHandler(_ => JsonMinute("GBP/USD", 1.31m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)),
            subscriptions: FailedSubscriptions("GBP-USD"));

        var result = await provider.FetchPeriodStartAsync("GBP-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(1.31m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Contains("end_date=2026-08-13%2012%3A00%3A00", handler.RequestUri!.Query,
            StringComparison.Ordinal);
        Assert.Equal("apikey", handler.Authorization?.Scheme);
    }

    [Fact]
    public async Task Failed_symbol_minute_batch_is_reused_across_periods_with_the_same_boundary()
    {
        var boundary = new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb();
        var handler = new RecordingHandler(_ => JsonMinute("GBP/USD", 1.31m, boundary));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(boundary.AddMinutes(2)),
            subscriptions: FailedSubscriptions("GBP-USD"));

        var hour = await provider.FetchPeriodStartAsync("GBP-USD", "1h", boundary, boundary.AddHours(1));
        var day = await provider.FetchPeriodStartAsync("GBP-USD", "1d", boundary, boundary.AddDays(1));

        Assert.True(hour.IsAvailable);
        Assert.True(day.IsAvailable);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Rest_client_redacts_secret_from_failures_and_never_puts_it_in_uri()
    {
        var options = Options(apiKeyRequired: true);
        var handler = new RecordingHandler(_ => throw new HttpRequestException($"provider echoed {Secret}"));
        var client = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(TimeProvider.System));

        var result = await client.FetchExact15MinutesAsync(["EUR-USD"], Start, Start.AddMinutes(15));

        Assert.Contains("[redacted]", result.Data.Errors["EUR-USD"], StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Data.Errors["EUR-USD"], StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.EvidenceSource, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, handler.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.Equal(Secret, handler.Authorization?.Parameter);
    }

    [Fact]
    public async Task Rest_client_stops_a_chunked_year_request_after_the_first_provider_error()
    {
        var options = Options(apiKeyRequired: true);
        var handler = new RecordingHandler(_ => "{\"status\":\"error\",\"message\":\"not available\"}");
        var client = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress }, options,
            new TwelveDataCreditLimiter(TimeProvider.System));

        var result = await client.FetchExact15MinutesAsync(
            TwelveDataSymbols.SupportedInternalSymbols, Start, Start.AddYears(1));

        Assert.Equal(8, result.Data.Errors.Count);
        Assert.All(result.Data.Errors.Values,
            error => Assert.Contains("not available", error, StringComparison.Ordinal));
        Assert.Contains("outputsize=5000", result.EvidenceSource, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Configuration_requires_secret_only_when_forex_automation_is_enabled()
    {
        var empty = new ConfigurationBuilder().Build();

        Assert.NotNull(TwelveDataRestOptions.Read(empty, apiKeyRequired: false));
        var error = Assert.Throws<InvalidOperationException>(() =>
            TwelveDataRestOptions.Read(empty, apiKeyRequired: true));
        Assert.Contains("TwelveData:ApiKey", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Secret, Options(apiKeyRequired: true).ApiKey);
    }

    [Fact]
    public async Task Router_preserves_legacy_default_and_returns_retryable_for_unknown_identity()
    {
        await using var db = CreateDb();
        var options = Options(apiKeyRequired: true);
        var rest = new TwelveDataRestClient(
            new HttpClient(new RecordingHandler(_ => JsonHour())) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(TimeProvider.System));
        var binance = new BinanceReferencePriceProvider(
            new HttpClient(new RecordingHandler(_ => "[]")) { BaseAddress = new Uri("https://primary.test/") },
            new HttpClient(new RecordingHandler(_ => "[]")) { BaseAddress = new Uri("https://verification.test/") });
        var mock = new MockReferencePriceProvider();
        var router = new ReferencePriceProviderRouter(mock, binance,
            new TwelveDataReferencePriceProvider(db, rest, options, TimeProvider.System,
                new TwelveDataLiveQuoteStore(), new TwelveDataSubscriptionState()), mock);

        var legacy = await router.FetchHourlyAsync("BTC-USDT", Start, Start.AddHours(1));
        var unknown = await ((IReferencePriceProviderRouter)router).FetchFinalAsync(
            "other", "EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.Equal("mock", router.Name);
        Assert.True(legacy.IsAvailable);
        Assert.False(unknown.IsAvailable);
        Assert.Contains("Unknown", unknown.RetryableError!, StringComparison.Ordinal);
    }

    private static TwelveDataReferencePriceProvider CreateProvider(PredictionMarketDbContext db,
        RecordingHandler handler, TimeProvider? clock = null, TwelveDataLiveQuoteStore? liveQuotes = null,
        TwelveDataSubscriptionState? subscriptions = null)
    {
        var options = Options(apiKeyRequired: true);
        clock ??= new FixedTimeProvider(Start.AddHours(2));
        var rest = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(clock));
        return new TwelveDataReferencePriceProvider(db, rest, options, clock,
            liveQuotes ?? new TwelveDataLiveQuoteStore(), subscriptions ?? new TwelveDataSubscriptionState());
    }

    private static TwelveDataRestOptions Options(bool apiKeyRequired) =>
        TwelveDataRestOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["TwelveData:ApiKey"] = Secret,
                ["TwelveData:StabilityDelaySeconds"] = "2"
            }).Build(), apiKeyRequired);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"twelve-provider-{Guid.NewGuid()}").Options);

    private static void SeedHour(PredictionMarketDbContext db, int? skipIndex = null)
    {
        for (var index = 0; index < 4; index++)
        {
            if (skipIndex == index) continue;
            db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", "EUR-USD", "15m",
                Start.AddMinutes(index * 15), Start.AddMinutes((index + 1) * 15),
                100m + index, 102m + index, 99m + index, 101m + index, 1m,
                "websocket", Start.AddHours(1).AddMinutes(1)));
        }
    }

    private static TwelveDataSubscriptionState FailedSubscriptions(params string[] failedSymbols)
    {
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(failedSymbols);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("error", [], failedSymbols.Select(symbol =>
            new TwelveDataSubscriptionFailure(symbol, TwelveDataSymbols.ToProvider(symbol), "403", "not available"))
            .ToArray()));
        return subscriptions;
    }

    private static TwelveDataSubscriptionState ActiveSubscriptions(DateTimeOffset startedAt, params string[] symbols)
    {
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(symbols);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("ok", symbols.Select(symbol =>
            new TwelveDataSubscriptionSuccess(symbol, TwelveDataSymbols.ToProvider(symbol))).ToArray(), []),
            startedAt);
        return subscriptions;
    }

    private static string JsonMinute(string providerSymbol, decimal open, DateTimeOffset? start = null)
    {
        var timestamp = start ?? Start;
        return FormattableString.Invariant(
            $"{{\"meta\":{{\"symbol\":\"{providerSymbol}\",\"interval\":\"1min\",\"timezone\":\"UTC\"}},\"values\":[{{\"datetime\":\"{timestamp:yyyy-MM-dd HH:mm:ss}\",\"open\":\"{open}\",\"high\":\"{open + 0.01m}\",\"low\":\"{open - 0.01m}\",\"close\":\"{open}\"}}],\"status\":\"ok\"}}");
    }

    private static string JsonHour(decimal finalClose = 104m)
        => JsonBars(0, 4, finalClose);

    private static string JsonBars(int startIndex, int count, decimal finalClose = 104m)
    {
        var values = Enumerable.Range(startIndex, count).Select(index =>
        {
            var close = index == 3 ? finalClose : 101m + index;
            var high = index == 3 ? Math.Max(105m, close) : 102m + index;
            return FormattableString.Invariant(
                $"{{\"datetime\":\"{Start.AddMinutes(index * 15):yyyy-MM-dd HH:mm:ss}\",\"open\":\"{100m + index}\",\"high\":\"{high}\",\"low\":\"{99m + index}\",\"close\":\"{close}\",\"volume\":\"1\"}}");
        });
        return $"{{\"meta\":{{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"}},\"values\":[{string.Join(',', values)}],\"status\":\"ok\"}}";
    }

    private static string JsonSparse(params (DateTimeOffset Start, decimal Open, decimal High, decimal Low,
        decimal Close)[] bars)
    {
        var values = bars.Select(bar => FormattableString.Invariant(
            $"{{\"datetime\":\"{bar.Start:yyyy-MM-dd HH:mm:ss}\",\"open\":\"{bar.Open}\",\"high\":\"{bar.High}\",\"low\":\"{bar.Low}\",\"close\":\"{bar.Close}\"}}"));
        return $"{{\"meta\":{{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"}},\"values\":[{string.Join(',', values)}],\"status\":\"ok\"}}";
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            var content = response(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content)
            });
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan value) => now += value;
    }
}
