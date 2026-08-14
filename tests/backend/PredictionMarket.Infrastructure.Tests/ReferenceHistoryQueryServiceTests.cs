using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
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

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddMinutes(30))).GetAsync(
            market.Id, "15m", start.AddHours(-1), start.AddMinutes(30), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("twelvedata", result!.Provider);
        Assert.Equal("EUR-USD", result.Symbol);
        Assert.Equal([start, start.AddMinutes(15)], result.Points.Select(x => x.At));
        Assert.Equal([1.10m, 1.11m], result.Points.Select(x => x.Close));
        Assert.Empty(result.Ticks);
        Assert.Equal(start.AddMinutes(30), result.AsOf);
    }

    [Fact]
    public async Task Returns_display_ticks_without_turning_them_into_ohlc_points()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-ticks-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "eur-usd-ticks", "EUR/USD", "Immutable rules",
            MarketTemplate.PriceDirection, start, start.AddHours(1), start, start.AddMinutes(42));
        market.ConfigureTwelveData("EUR-USD", "1h", start.AddHours(1), 1.1m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(start);
        db.Markets.Add(market);
        db.QuoteCandles.Add(Candle("EUR-USD", start, 1.10m));
        db.QuoteDisplayTicks.AddRange(
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddMinutes(1), 1.101m),
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddMinutes(2), 1.102m),
            QuoteDisplayTick.Create("twelvedata", "XAU-USD", start.AddMinutes(1), 3_350m),
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddHours(-1), 1.09m));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start, start.AddHours(1), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal([start], result!.Points.Select(x => x.At));
        Assert.Equal([1.10m], result.Points.Select(x => x.Close));
        Assert.Equal(
            [start.AddMinutes(1), start.AddMinutes(2)],
            result.Ticks.Select(x => x.At));
        Assert.Equal([1.101m, 1.102m], result.Ticks.Select(x => x.Price));
        Assert.Equal(start.AddMinutes(15), result.AsOf);
    }

    [Fact]
    public async Task Tick_only_history_uses_the_last_display_tick_as_as_of()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-tick-only-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "eur-usd-tick-only", "EUR/USD", "Immutable rules",
            MarketTemplate.PriceDirection, start, start.AddHours(1), start, start.AddMinutes(42));
        market.ConfigureTwelveData("EUR-USD", "1h", start.AddHours(1), 1.1m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(start);
        db.Markets.Add(market);
        db.QuoteDisplayTicks.Add(QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddMinutes(8), 1.104m));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start, start.AddHours(1), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Empty(result!.Points);
        Assert.Equal(1.104m, Assert.Single(result.Ticks).Price);
        Assert.Equal(start.AddMinutes(8), result.AsOf);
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

        Assert.Null(await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start, start.AddHours(1), CancellationToken.None));
    }

    [Fact]
    public async Task Display_ticks_older_than_retention_are_not_returned_even_inside_the_requested_range()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-retention-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = OpenTwelveDataMarket(start, "eur-usd-retention");
        db.Markets.Add(market);
        db.QuoteDisplayTicks.AddRange(
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddHours(-27), 1.08m),
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddMinutes(3), 1.103m));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start.AddHours(-30), start.AddHours(1), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(1.103m, Assert.Single(result!.Ticks).Price);
    }

    [Fact]
    public async Task Raw_tick_window_keeps_only_the_newest_max_ticks()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-cap-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var market = OpenTwelveDataMarket(start, "eur-usd-cap", start.AddHours(2));
        db.Markets.Add(market);
        db.QuoteDisplayTicks.AddRange(Enumerable.Range(0, ReferenceHistoryPolicy.MaxTicks + 8).Select(index =>
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddSeconds(index), 1.10m + index / 10000m)));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start, start.AddHours(2), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(ReferenceHistoryPolicy.MaxTicks, result!.Ticks.Count);
        Assert.Equal(start.AddSeconds(8), result.Ticks[0].At);
        Assert.Equal(start.AddSeconds(ReferenceHistoryPolicy.MaxTicks + 7), result.Ticks[^1].At);
    }

    [Fact]
    public async Task Longer_ranges_downsample_display_ticks_to_the_last_price_in_each_bucket()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"reference-history-sample-{Guid.NewGuid():N}").Options);
        var start = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = OpenTwelveDataMarket(start, "eur-usd-sample", start.AddHours(6));
        db.Markets.Add(market);
        db.QuoteDisplayTicks.AddRange(Enumerable.Range(0, 6).Select(index =>
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", start.AddMinutes(index), 1.17m + index)));
        await db.SaveChangesAsync();

        var result = await new EfReferenceHistoryQueryService(db, ClockAt(start.AddHours(1))).GetAsync(
            market.Id, "15m", start, start.AddHours(6), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal([1.17m + 4, 1.17m + 5], result!.Ticks.Select(x => x.Price));
    }

    private static Market OpenTwelveDataMarket(DateTimeOffset start, string slug, DateTimeOffset? closesAt = null)
    {
        var close = closesAt ?? start.AddHours(1);
        var market = Market.Create(Guid.NewGuid(), slug, "EUR/USD", "Immutable rules",
            MarketTemplate.PriceDirection, start, close, start, start.AddMinutes(42));
        market.ConfigureTwelveData("EUR-USD", "1h", close, 1.1m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(start);
        return market;
    }

    private static TimeProvider ClockAt(DateTimeOffset utcNow) => new FixedUtcTimeProvider(utcNow);

    private sealed class FixedUtcTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static QuoteCandle Candle(string symbol, DateTimeOffset start, decimal price) =>
        QuoteCandle.Create("twelvedata", symbol, "15m", start, start.AddMinutes(15),
            price, price + 0.01m, price - 0.01m, price, null, "websocket", start.AddMinutes(15));
}
