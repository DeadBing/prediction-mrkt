using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class ReferenceHistoryQueryServiceTests
{
    [Fact]
    public async Task Returns_only_server_persisted_complete_market_window_candles()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "eur-usd-reference", "EUR/USD", "Immutable rules",
            MarketTemplate.PriceDirection, start, start.AddHours(1), start, start.AddMinutes(42));
        market.ConfigureTwelveData("EUR-USD", "1h", start.AddHours(1), 1.1m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(start);
        db.Markets.Add(market);
        db.QuoteCandles.AddRange(
            Candle("EUR-USD", start.AddMinutes(-15), 1.09m),
            Candle("EUR-USD", start, 1.10m),
            Candle("EUR-USD", start.AddMinutes(15), 1.11m),
            Candle("GBP-USD", start, 1.30m));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db).GetAsync(
            market.Id, "15m", start.AddHours(-1), start.AddMinutes(30), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("twelvedata", result!.Provider);
        Assert.Equal("EUR-USD", result.Symbol);
        Assert.Equal([start, start.AddMinutes(15)], result.Points.Select(x => x.At));
        Assert.Equal([1.10m, 1.11m], result.Points.Select(x => x.Close));
        Assert.Equal(start.AddMinutes(30), result.AsOf);
    }

    [Fact]
    public async Task Non_twelve_data_market_is_not_exposed_through_reference_history()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-binance-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "btc-usdt-reference", "BTC/USDT", "Immutable rules",
            MarketTemplate.PriceDirection, start, start.AddHours(1), start, start.AddMinutes(42));
        market.ConfigureBinance("BTC-USDT", "1h", start.AddHours(1), 100m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(start);
        db.Markets.Add(market);
        await db.SaveChangesAsync();

        Assert.Null(await new EfReferenceHistoryQueryService(db).GetAsync(
            market.Id, "15m", start, start.AddHours(1), CancellationToken.None));
    }

    private static QuoteCandle Candle(string symbol, DateTimeOffset start, decimal price) =>
        QuoteCandle.Create("twelvedata", symbol, "15m", start, start.AddMinutes(15),
            price, price + 0.01m, price - 0.01m, price, null, "websocket", start.AddMinutes(15));
}
