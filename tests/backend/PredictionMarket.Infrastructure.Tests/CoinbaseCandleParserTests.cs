using PredictionMarket.Infrastructure.Automation;
using System.Net;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class CoinbaseCandleParserTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parser_selects_only_the_exact_requested_window()
    {
        var timestamp = Start.ToUnixTimeSeconds();
        var json = $"[[{timestamp - 3600},90,101,95,100,8],[{timestamp},99,105,100,104,12.5],[{timestamp + 3600},100,110,104,108,9]]";

        var result = CoinbaseCandleParser.ParseExact(json, "btc-usd", Start, Start.AddHours(1), "https://example.test/candles");

        Assert.True(result.IsAvailable);
        Assert.Equal(100m, result.Candle!.Open);
        Assert.Equal(104m, result.Candle.Close);
        Assert.Equal(Start, result.Candle.WindowStart);
    }

    [Fact]
    public void Missing_or_incomplete_exact_window_is_retryable()
    {
        var timestamp = Start.ToUnixTimeSeconds();
        var missing = CoinbaseCandleParser.ParseExact($"[[{timestamp - 3600},90,101,95,100,8]]", "BTC-USD", Start, Start.AddHours(1));
        var incomplete = CoinbaseCandleParser.ParseExact($"[[{timestamp},99,105,100]]", "BTC-USD", Start, Start.AddHours(1));

        Assert.False(missing.IsAvailable);
        Assert.Contains("exact", missing.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(incomplete.IsAvailable);
        Assert.Contains("incomplete", incomplete.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mock_provider_is_deterministic_for_the_same_symbol_and_window()
    {
        var provider = new MockReferencePriceProvider();

        var first = await provider.FetchHourlyAsync("ETH-USD", Start, Start.AddHours(1));
        var second = await provider.FetchHourlyAsync("ETH-USD", Start, Start.AddHours(1));

        Assert.True(first.IsAvailable);
        Assert.Equal(first.Candle, second.Candle);
        Assert.Equal("mock", first.Candle!.Provider);
    }

    [Fact]
    public async Task Coinbase_provider_requests_granularity_and_the_exact_encoded_window()
    {
        var timestamp = Start.ToUnixTimeSeconds();
        var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"[[{timestamp},99,105,100,104,12.5]]")
        });
        var provider = new CoinbaseReferencePriceProvider(new HttpClient(handler) { BaseAddress = new Uri("https://exchange.test/") });

        var result = await provider.FetchHourlyAsync("BTC-USD", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Contains("/products/BTC-USD/candles", handler.RequestUri!.AbsolutePath);
        Assert.Contains("granularity=3600", handler.RequestUri.Query);
        Assert.Contains(Uri.EscapeDataString(Start.ToString("O")), handler.RequestUri.Query);
        Assert.Contains(Uri.EscapeDataString(Start.AddHours(1).ToString("O")), handler.RequestUri.Query);
    }

    private sealed class RecordingHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(response);
        }
    }
}
