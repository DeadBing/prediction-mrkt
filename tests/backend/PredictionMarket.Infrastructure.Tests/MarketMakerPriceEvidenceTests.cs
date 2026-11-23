using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakerPriceEvidenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 10, 15, 1, TimeSpan.Zero);
    private static PredictionMarketDbContext Database() => new(new DbContextOptionsBuilder<PredictionMarketDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Forex_spot_uses_the_latest_valid_tick_and_only_candles_completed_by_its_timestamp()
    {
        await using var db = Database();
        var boundary = Now.AddSeconds(-1);
        for (var i = 0; i <= 64; i++)
        {
            var end = boundary.AddMinutes(-15 * i);
            db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", "EUR-USD", "15m", end.AddMinutes(-15), end,
                1.1m, 1.2m, 1.0m, 1.1m, null, "websocket", Now));
        }
        await db.SaveChangesAsync();
        var store = new TwelveDataLiveQuoteStore();
        store.Record(new("EUR-USD", "EUR/USD", boundary.AddSeconds(-20), 1.11m, null, null, null, null, null, null, null, null, null));
        store.Record(new("EUR-USD", "EUR/USD", boundary.AddSeconds(-1), 1.12m, null, null, null, null, null, null, null, null, null));
        store.Record(new("EUR-USD", "EUR/USD", Now.AddSeconds(2), 1.15m, null, null, null, null, null, null, null, null, null));
        var data = await new MarketMakerPriceData(null!, null!, db, store).FetchAsync("twelvedata", "EUR-USD", Now, default);
        Assert.Equal(1.12m, data.Spot);
        Assert.Equal(boundary.AddSeconds(-1), data.ObservedAt);
        Assert.Equal(boundary.AddMinutes(-15), data.Points[^1].At);
    }

    [Fact]
    public async Task Hourly_up_down_valuation_retries_failed_price_data_and_binds_probabilities_to_published_outcomes()
    {
        await using var db = Database();
        var occurrence = PredictionEvent.Create(Guid.NewGuid(), "hourly-valuation", "BTC", null, Now.AddHours(-2));
        var market = Market.Create(occurrence.Id, "hourly-up-down", "BTC direction", "Close above strike", MarketTemplate.PriceDirection,
            Now.AddMinutes(-15), Now.AddMinutes(45), Now.AddHours(-1));
        market.ConfigureBinance("BTC-USDT", "1h", market.ClosesAt, strikePrice: 99.9m);
        var up = market.AddOutcome("up", "UP", 5000, 0);
        var down = market.AddOutcome("down", "DOWN", 5000, 1);
        market.Schedule(Now.AddHours(-1)); market.Open(Now);
        db.AddRange(occurrence, market); await db.SaveChangesAsync();
        using var factory = new BinanceClient();
        var prices = new MarketMakerPriceData(factory, null!, db, new());
        var values = new EfMarketMakerValuationService(db, new TestClock(), prices, null!, null!, null!, null!, null!);
        Assert.Equal("mm_model_source_unavailable", (await values.PreviewAsync(market.Id)).Error);
        var preview = await values.PreviewAsync(market.Id);
        Assert.True(preview.Available, preview.Error);
        var fair = preview.Valuation!.FairValue;
        Assert.InRange(fair.ProbabilitiesBps[up.Id], 5001, 9900);
        Assert.Equal(10_000, fair.ProbabilitiesBps[up.Id] + fair.ProbabilitiesBps[down.Id]);
        Assert.Equal(2, factory.Attempts);
    }

    private sealed class TestClock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class BinanceClient : HttpMessageHandler, IHttpClientFactory
    {
        public int Attempts { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://binance.test/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (++Attempts == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var minute = Now.AddSeconds(-1);
            var candles = Enumerable.Range(0, 121).Select(i =>
            {
                var start = minute.AddMinutes(i - 121).ToUnixTimeMilliseconds();
                return new object[] { start, "100", "101", "99", (100m + i % 2 / 10m).ToString(CultureInfo.InvariantCulture), 0, start + 59_999 };
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(candles)) });
        }
    }
}
