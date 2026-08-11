using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketHistoryQueryServiceTests
{
    [Fact]
    public async Task History_uses_pre_range_baseline_and_deterministic_price_time_ohlc_for_every_outcome()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("history-ohlc");
        var market = Market.Create(Guid.NewGuid(), "history-market", "History market", "Public history rules",
            MarketTemplate.ManualBinary, now.AddHours(-2), now.AddHours(1), now.AddHours(-3));
        var yes = market.AddOutcome("yes", "Yes", 4_000, 0);
        var no = market.AddOutcome("no", "No", 6_000, 1);
        market.Open(now.AddHours(-2));

        var baselineMaker = Sell(market, yes, 3_000, 1, 1, now.AddHours(-2));
        var baselineTaker = Buy(market, yes, 3_000, 1, 2, now.AddHours(-2));
        var lowerMaker = Sell(market, yes, 4_000, 1, 3, now.AddHours(-1));
        var upperMaker = Sell(market, yes, 4_500, 1, 4, now.AddHours(-1));
        var sharedTaker = Buy(market, yes, 5_000, 2, 5, now.AddHours(-1));
        var baselineFill = Fill.Create(baselineMaker, baselineTaker, 1, now.AddHours(-1).AddSeconds(-1));
        // Same timestamp and random fill IDs: taker BUY price priority (4,000 then 4,500) defines open/close.
        var lowerFill = Fill.Create(lowerMaker, sharedTaker, 1, now.AddMinutes(-58));
        var upperFill = Fill.Create(upperMaker, sharedTaker, 1, now.AddMinutes(-58), 1);
        db.Markets.Add(market);
        db.Orders.AddRange(baselineMaker, baselineTaker, lowerMaker, upperMaker, sharedTaker);
        db.Fills.AddRange(baselineFill, upperFill, lowerFill);
        await db.SaveChangesAsync();

        var result = await new EfMarketHistoryQueryService(db, new FixedTimeProvider(now))
            .GetHistoryAsync(market.Id, MarketHistoryRange.OneHour);

        Assert.NotNull(result);
        Assert.Equal("1h", result!.Range);
        Assert.Equal(60, result.BucketSeconds);
        Assert.Equal(now, result.AsOf);
        Assert.False(result.Truncated);
        Assert.Equal(2, result.Outcomes.Count);
        var yesHistory = Assert.Single(result.Outcomes, item => item.OutcomeId == yes.Id);
        var noHistory = Assert.Single(result.Outcomes, item => item.OutcomeId == no.Id);
        Assert.Equal(4_000, yesHistory.InitialPriceAtoms);
        Assert.Equal(3_000, yesHistory.Points[0].ClosePriceAtoms);
        Assert.True(yesHistory.Points[0].IsBaseline);
        Assert.Equal(6_000, noHistory.Points[0].ClosePriceAtoms);
        Assert.All(noHistory.Points.Skip(1), point =>
        {
            Assert.Equal(6_000, point.ClosePriceAtoms);
            Assert.Equal(0, point.TradeCount);
        });

        var traded = Assert.Single(yesHistory.Points, point => point.TradeCount == 2);
        Assert.Equal(4_000, traded.OpenPriceAtoms);
        Assert.Equal(4_500, traded.HighPriceAtoms);
        Assert.Equal(4_000, traded.LowPriceAtoms);
        Assert.Equal(4_500, traded.ClosePriceAtoms);
        Assert.Equal(8_500, traded.VolumeAtoms);
        Assert.All(yesHistory.Points.SkipWhile(point => point != traded).Skip(1), point =>
            Assert.Equal(4_500, point.ClosePriceAtoms));
        Assert.Equal(61, yesHistory.Points.Count);
        Assert.Equal(yesHistory.Points.OrderBy(point => point.At), yesHistory.Points);
    }

    [Fact]
    public async Task Draft_is_hidden_and_terminal_history_is_anchored_to_market_close()
    {
        var close = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var observedAt = close.AddDays(10);
        await using var db = CreateDb("history-visibility");
        var draft = BinaryMarket("hidden-history", close.AddHours(-2), close.AddHours(1));
        var closed = BinaryMarket("closed-history", close.AddHours(-2), close.AddHours(6));
        closed.Open(close.AddHours(-2));
        closed.BeginClosing(close);
        closed.CompleteClosing(close);
        closed.BeginResolving(close.AddHours(1));
        closed.BeginSettlement(close.AddHours(2));
        closed.MarkSettled(close.AddHours(3));
        db.Markets.AddRange(draft, closed);
        await db.SaveChangesAsync();
        var service = new EfMarketHistoryQueryService(db, new FixedTimeProvider(observedAt));

        Assert.Null(await service.GetHistoryAsync(draft.Id, MarketHistoryRange.OneDay));
        var result = await service.GetHistoryAsync(closed.Id, MarketHistoryRange.OneDay);

        Assert.NotNull(result);
        Assert.Equal(close, result!.AsOf);
        Assert.All(result.Outcomes, outcome => Assert.Equal(close, outcome.Points[^1].At));
    }

    [Fact]
    public async Task All_range_is_bounded_and_marks_truncation_while_preserving_initial_baselines()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("history-bounded");
        var market = BinaryMarket("long-running-history", now.AddDays(-900), now.AddDays(1));
        market.Open(now.AddDays(-900));
        db.Markets.Add(market);
        await db.SaveChangesAsync();

        var result = await new EfMarketHistoryQueryService(db, new FixedTimeProvider(now))
            .GetHistoryAsync(market.Id, MarketHistoryRange.All);

        Assert.NotNull(result);
        Assert.True(result!.Truncated);
        Assert.Equal(86_400, result.BucketSeconds);
        Assert.All(result.Outcomes, outcome =>
        {
            Assert.Equal(EfMarketHistoryQueryService.MaxPointsPerOutcome, outcome.Points.Count);
            Assert.True(outcome.Points[0].IsBaseline);
            Assert.Equal(outcome.InitialPriceAtoms, outcome.Points[0].ClosePriceAtoms);
        });
    }

    [Fact]
    public void Latest_baseline_per_outcome_query_translates_to_indexable_limit_one_for_postgresql()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_only;Username=postgres;Password=postgres")
            .Options;
        using var db = new PredictionMarketDbContext(options);
        var service = new EfMarketHistoryQueryService(db,
            new FixedTimeProvider(new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero)));

        var sql = service.LatestBeforeStartRow(Guid.NewGuid(), DateTimeOffset.UtcNow).ToQueryString();

        Assert.Contains("fills", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MatchSequence", sql, StringComparison.Ordinal);
        Assert.Contains("ExecutionIndex", sql, StringComparison.Ordinal);
        Assert.Contains("OutcomeId", sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SELECT", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static PredictionMarketDbContext CreateDb(string prefix)
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"{prefix}-{Guid.NewGuid():N}").Options;
        return new PredictionMarketDbContext(options);
    }

    private static Market BinaryMarket(string slug, DateTimeOffset opensAt, DateTimeOffset closesAt)
    {
        var market = Market.Create(Guid.NewGuid(), slug, slug, "History visibility rules", MarketTemplate.ManualBinary,
            opensAt, closesAt, opensAt.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        return market;
    }

    private static Order Sell(Market market, Outcome outcome, int price, long quantity, long sequence, DateTimeOffset at) =>
        Order.Create(Guid.NewGuid(), market.Id, outcome.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, price, quantity, Guid.NewGuid(), sequence, at);

    private static Order Buy(Market market, Outcome outcome, int price, long quantity, long sequence, DateTimeOffset at) =>
        Order.Create(Guid.NewGuid(), market.Id, outcome.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, price, quantity, Guid.NewGuid(), sequence, at);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
