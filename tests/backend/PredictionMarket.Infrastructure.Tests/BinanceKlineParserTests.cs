using System.Net;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class BinanceKlineParserTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parser_accepts_one_exact_utc_hour()
    {
        var result = BinanceKlineParser.ParseExact(ExactKline(), "btc-usdt", Start, Start.AddHours(1),
            "https://api.binance.test/api/v3/klines");

        Assert.True(result.IsAvailable);
        Assert.Equal("binance", result.Candle!.Provider);
        Assert.Equal("BTC-USDT", result.Candle.Symbol);
        Assert.Equal(100m, result.Candle.Open);
        Assert.Equal(104m, result.Candle.Close);
        Assert.Equal(Start, result.Candle.WindowStart);
        Assert.Equal(Start.AddHours(1), result.Candle.WindowEnd);
    }

    [Fact]
    public void Missing_incomplete_or_wrong_window_kline_is_retryable()
    {
        var missing = BinanceKlineParser.ParseExact("[]", "BTC-USDT", Start, Start.AddHours(1));
        var incomplete = BinanceKlineParser.ParseExact($"[[{Start.ToUnixTimeMilliseconds()},\"100\",\"105\"]]",
            "BTC-USDT", Start, Start.AddHours(1));
        var wrongWindow = BinanceKlineParser.ParseExact(ExactKline(openTime: Start.AddHours(-1).ToUnixTimeMilliseconds()),
            "BTC-USDT", Start, Start.AddHours(1));

        Assert.False(missing.IsAvailable);
        Assert.Contains("exactly one", missing.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(incomplete.IsAvailable);
        Assert.Contains("incomplete", incomplete.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(wrongWindow.IsAvailable);
        Assert.Contains("exact", wrongWindow.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parser_rejects_non_hourly_windows_and_unsupported_symbols()
    {
        Assert.Throws<DomainException>(() => BinanceKlineParser.ParseExact(ExactKline(), "BTC-USDT", Start, Start.AddMinutes(30)));
        Assert.Throws<DomainException>(() => BinanceKlineParser.ParseExact(ExactKline(), "BTC-USD", Start, Start.AddHours(1)));
    }

    [Fact]
    public async Task Provider_requires_matching_primary_and_verification_klines()
    {
        var primaryHandler = new RecordingHandler(HttpStatusCode.OK, ExactKline());
        var verificationHandler = new RecordingHandler(HttpStatusCode.OK, ExactKline());
        var provider = CreateProvider(primaryHandler, verificationHandler);

        var result = await provider.FetchHourlyAsync("BTC-USDT", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal("binance", result.Candle!.Provider);
        Assert.Equal("https://primary.binance.test/api/v3/klines", new Uri(result.Candle.SourceUrl!).GetLeftPart(UriPartial.Path));
        Assert.Equal("https://verification.binance.test/api/v3/klines", new Uri(result.Candle.VerificationSourceUrl!).GetLeftPart(UriPartial.Path));
        AssertExactRequest(primaryHandler.RequestUri!);
        AssertExactRequest(verificationHandler.RequestUri!);
    }

    [Fact]
    public async Task Provider_returns_retryable_when_confirmations_differ()
    {
        var provider = CreateProvider(
            new RecordingHandler(HttpStatusCode.OK, ExactKline(close: 104m)),
            new RecordingHandler(HttpStatusCode.OK, ExactKline(close: 103m)));

        var result = await provider.FetchHourlyAsync("ETH-USDT", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("do not match", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Provider_returns_retryable_when_either_confirmation_fails()
    {
        var provider = CreateProvider(
            new RecordingHandler(HttpStatusCode.OK, ExactKline()),
            new RecordingHandler(HttpStatusCode.ServiceUnavailable, "{}"));

        var result = await provider.FetchHourlyAsync("BTC-USDT", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("verification", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("503", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mock_provider_is_deterministic_for_the_same_symbol_and_window()
    {
        var provider = new MockReferencePriceProvider();

        var first = await provider.FetchHourlyAsync("ETH-USDT", Start, Start.AddHours(1));
        var second = await provider.FetchHourlyAsync("ETH-USDT", Start, Start.AddHours(1));

        Assert.True(first.IsAvailable);
        Assert.Equal(first.Candle, second.Candle);
        Assert.Equal("mock", first.Candle!.Provider);
        Assert.NotNull(first.Candle.VerificationSourceUrl);
    }

    [Fact]
    public async Task Period_start_accepts_matching_opens_even_when_live_close_differs()
    {
        var provider = CreateProvider(
            new RecordingHandler(HttpStatusCode.OK, ExactKline(close: 104m, volume: 12.5m)),
            new RecordingHandler(HttpStatusCode.OK, ExactKline(close: 103m, volume: 11m)));

        var result = await provider.FetchPeriodStartAsync("BTC-USDT", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100m, result.Candle!.Open);
        Assert.Equal("/api/v3/klines", new Uri(result.Candle.SourceUrl!).AbsolutePath);
    }

    [Fact]
    public async Task Period_start_returns_retryable_when_opens_differ()
    {
        var provider = CreateProvider(
            new RecordingHandler(HttpStatusCode.OK, ExactKline(open: 100m)),
            new RecordingHandler(HttpStatusCode.OK, ExactKline(open: 100.01m)));

        var result = await provider.FetchPeriodStartAsync("ETH-USDT", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("period-start opens do not match", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mock_period_start_is_deterministic_for_the_same_symbol_and_window()
    {
        var provider = new MockReferencePriceProvider();

        var first = await provider.FetchPeriodStartAsync("BTC-USDT", Start, Start.AddHours(1));
        var second = await provider.FetchPeriodStartAsync("BTC-USDT", Start, Start.AddHours(1));

        Assert.True(first.IsAvailable);
        Assert.Equal(first.Candle, second.Candle);
        Assert.Equal("mock", first.Candle!.Provider);
        Assert.True(first.Candle.Open > 0);
    }

    private static BinanceReferencePriceProvider CreateProvider(RecordingHandler primary, RecordingHandler verification) =>
        new(new HttpClient(primary) { BaseAddress = new Uri("https://primary.binance.test/") },
            new HttpClient(verification) { BaseAddress = new Uri("https://verification.binance.test/") });

    private static void AssertExactRequest(Uri request)
    {
        Assert.Equal("/api/v3/klines", request.AbsolutePath);
        Assert.Contains("symbol=BTCUSDT", request.Query);
        Assert.Contains("interval=1h", request.Query);
        Assert.Contains($"startTime={Start.ToUnixTimeMilliseconds()}", request.Query);
        Assert.Contains($"endTime={Start.AddHours(1).ToUnixTimeMilliseconds() - 1}", request.Query);
        Assert.Contains("timeZone=0", request.Query);
        Assert.Contains("limit=1", request.Query);
    }

    private static string ExactKline(decimal open = 100m, decimal high = 105m, decimal low = 99m, decimal close = 104m,
        decimal volume = 12.5m, long? openTime = null, long? closeTime = null) => FormattableString.Invariant(
        $"[[{openTime ?? Start.ToUnixTimeMilliseconds()},\"{open}\",\"{high}\",\"{low}\",\"{close}\",\"{volume}\",{closeTime ?? Start.AddHours(1).ToUnixTimeMilliseconds() - 1},\"0\",1,\"0\",\"0\",\"0\"]]");

    private sealed class RecordingHandler(HttpStatusCode statusCode, string content) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(statusCode) { Content = new StringContent(content) });
        }
    }
}
