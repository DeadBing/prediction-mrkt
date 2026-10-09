using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Application.Tests;

public sealed class OrderMatchingEngineTests
{
    private readonly OrderMatchingEngine _engine = new();
    private readonly Guid _market = Guid.NewGuid();
    private readonly Guid _outcome = Guid.NewGuid();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    [Fact]
    public void Buy_taker_matches_lowest_price_then_time_at_maker_price()
    {
        var firstAccount = Guid.NewGuid();
        var secondAccount = Guid.NewGuid();
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 5, 10);
        var expensive = NewOrder(firstAccount, OrderSide.Sell, 4_500, 3, 1);
        var cheap = NewOrder(secondAccount, OrderSide.Sell, 4_000, 3, 2);

        var result = _engine.Match(taker, [expensive, cheap], _now);

        Assert.Collection(result.Fills,
            fill => { Assert.Equal(4_000, fill.PriceAtoms); Assert.Equal(3, fill.Quantity); },
            fill => { Assert.Equal(4_500, fill.PriceAtoms); Assert.Equal(2, fill.Quantity); });
        Assert.Equal(OrderStatus.Filled, taker.Status);
        Assert.Equal(OrderStatus.PartiallyFilled, expensive.Status);
    }

    [Fact]
    public void Ioc_cancels_unfilled_remainder()
    {
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 5, 10, OrderTimeInForce.ImmediateOrCancel);
        var maker = NewOrder(Guid.NewGuid(), OrderSide.Sell, 4_500, 2, 1);

        var result = _engine.Match(taker, [maker], _now);

        Assert.Single(result.Fills);
        Assert.Equal(2, taker.FilledQuantity);
        Assert.Equal(3, taker.RemainingQuantity);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
    }

    [Fact]
    public void Self_trade_cancels_taker_without_fill()
    {
        var account = Guid.NewGuid();
        var taker = NewOrder(account, OrderSide.Buy, 5_000, 2, 10);
        var ownAsk = NewOrder(account, OrderSide.Sell, 4_500, 2, 1);

        var result = _engine.Match(taker, [ownAsk], _now);

        Assert.True(result.SelfTradePrevented);
        Assert.Empty(result.Fills);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
        Assert.Equal(OrderStatus.Open, ownAsk.Status);
    }

    [Fact]
    public void Complementary_buys_mint_two_legs_at_one_vusd_and_improve_only_late_taker()
    {
        var yes = Guid.NewGuid();
        var no = Guid.NewGuid();
        var maker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_200, 3, 1, outcome: yes);
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 3, 2, outcome: no);

        var result = _engine.MatchBinaryBuy(taker, [], [maker], _now);

        var execution = Assert.Single(result.CompleteSetExecutions);
        Assert.Empty(result.TradeFills);
        Assert.Equal(5_200, execution.MakerFill.PriceAtoms);
        Assert.Equal(4_800, execution.TakerFill.PriceAtoms);
        Assert.Equal(30_000, execution.MakerFill.GrossAtoms + execution.TakerFill.GrossAtoms);
        Assert.Equal(execution.MakerFill.ExecutionGroupId, execution.TakerFill.ExecutionGroupId);
        Assert.Equal([0, 1], result.Fills.Select(fill => fill.ExecutionIndex));
        Assert.All(result.Fills, fill =>
        {
            Assert.Equal(FillKind.CompleteSetMint, fill.Kind);
            Assert.Null(fill.SellOrderId);
            Assert.Null(fill.SellerAccountId);
        });
        Assert.Equal(OrderStatus.Filled, maker.Status);
        Assert.Equal(OrderStatus.Filled, taker.Status);
    }

    [Fact]
    public void Unified_buy_queue_uses_better_implied_price_before_direct_ask()
    {
        var yes = Guid.NewGuid();
        var no = Guid.NewGuid();
        var complementaryBid = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_500, 1, 2, outcome: yes);
        var directAsk = NewOrder(Guid.NewGuid(), OrderSide.Sell, 4_900, 1, 1, outcome: no);
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 2, 3, outcome: no);

        var result = _engine.MatchBinaryBuy(taker, [directAsk], [complementaryBid], _now);

        var mint = Assert.Single(result.CompleteSetExecutions);
        var trade = Assert.Single(result.TradeFills);
        Assert.Equal(4_500, mint.TakerFill.PriceAtoms);
        Assert.Equal(4_900, trade.PriceAtoms);
        Assert.True(mint.TakerFill.ExecutionIndex < trade.ExecutionIndex);
        Assert.Equal(OrderStatus.Filled, taker.Status);
    }

    [Fact]
    public void Complementary_multi_level_ioc_mints_partial_quantity_then_cancels_remainder()
    {
        var yes = Guid.NewGuid();
        var no = Guid.NewGuid();
        var best = NewOrder(Guid.NewGuid(), OrderSide.Buy, 6_000, 2, 1, outcome: yes);
        var next = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_500, 2, 2, outcome: yes);
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 5, 3,
            OrderTimeInForce.ImmediateOrCancel, no);

        var result = _engine.MatchBinaryBuy(taker, [], [next, best], _now);

        Assert.Equal([4_000, 4_500], result.CompleteSetExecutions.Select(x => x.TakerFill.PriceAtoms));
        Assert.Equal([2L, 2L], result.CompleteSetExecutions.Select(x => x.Quantity));
        Assert.Equal(4, taker.FilledQuantity);
        Assert.Equal(1, taker.RemainingQuantity);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
    }

    [Fact]
    public void Complementary_self_trade_cancels_taker_without_mint()
    {
        var account = Guid.NewGuid();
        var maker = NewOrder(account, OrderSide.Buy, 5_500, 2, 1, outcome: Guid.NewGuid());
        var taker = NewOrder(account, OrderSide.Buy, 5_000, 2, 2, outcome: Guid.NewGuid());

        var result = _engine.MatchBinaryBuy(taker, [], [maker], _now);

        Assert.True(result.SelfTradePrevented);
        Assert.Empty(result.Fills);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
        Assert.Equal(OrderStatus.Open, maker.Status);
    }

    [Fact]
    public void Mm_quantity_gate_preserves_price_time_and_leaves_gtc_remainder_in_the_book()
    {
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_100, 10, 10);
        var participant = NewOrder(Guid.NewGuid(), OrderSide.Sell, 5_000, 2, 1);
        var mm = Order.Create(Guid.NewGuid(), _market, _outcome, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.MarketMaker, 5_000, 10, Guid.NewGuid(), 2, _now);
        var laterParticipant = NewOrder(Guid.NewGuid(), OrderSide.Sell, 5_100, 1, 3);

        var result = _engine.Match(taker, [laterParticipant, mm, participant], _now,
            (maker, price, quantity) => maker.Source == OrderSource.MarketMaker ? Math.Min(3, quantity) : quantity);

        Assert.Equal([participant.Id, mm.Id, laterParticipant.Id], result.Fills.Select(x => x.SellOrderId));
        Assert.Equal([2L, 3L, 1L], result.Fills.Select(x => x.Quantity));
        Assert.Equal([5_000, 5_000, 5_100], result.Fills.Select(x => x.PriceAtoms));
        Assert.Equal(OrderStatus.PartiallyFilled, taker.Status);
        Assert.Equal(4, taker.RemainingQuantity);
        Assert.Equal(7, mm.RemainingQuantity);
    }

    [Fact]
    public void Blocked_mm_does_not_block_participant_or_complementary_liquidity()
    {
        var opposite = Guid.NewGuid();
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_100, 4, 10);
        var mm = Order.Create(Guid.NewGuid(), _market, _outcome, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.MarketMaker, 4_800, 4, Guid.NewGuid(), 1, _now);
        var direct = NewOrder(Guid.NewGuid(), OrderSide.Sell, 5_000, 1, 2);
        var complementary = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_100, 2, 3, outcome: opposite);
        var prices = new List<int>();

        var result = _engine.MatchBinaryBuy(taker, [direct, mm], [complementary], _now, (maker, price, quantity) =>
        {
            prices.Add(price);
            return maker.Source == OrderSource.MarketMaker ? 0 : quantity;
        });

        Assert.Equal([4_800, 4_900, 5_000], prices);
        Assert.Equal(2, Assert.Single(result.CompleteSetExecutions).Quantity);
        Assert.Equal(1, Assert.Single(result.TradeFills).Quantity);
        Assert.Equal(OrderStatus.Open, mm.Status);
        Assert.Equal(3, taker.FilledQuantity);
        Assert.Equal(1, taker.RemainingQuantity);
        Assert.Equal(OrderStatus.PartiallyFilled, taker.Status);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(100, 2)]
    public void Execution_gate_cannot_fill_negative_or_excess_quantity(long permitted, long expected)
    {
        var taker = NewOrder(Guid.NewGuid(), OrderSide.Buy, 5_000, 2, 2);
        var maker = NewOrder(Guid.NewGuid(), OrderSide.Sell, 4_500, 2, 1);

        var result = _engine.Match(taker, [maker], _now, (_, _, _) => permitted);

        Assert.Equal(expected, result.Fills.Sum(x => x.Quantity));
        Assert.Equal(2 - expected, taker.RemainingQuantity);
        Assert.Equal(2 - expected, maker.RemainingQuantity);
    }

    private Order NewOrder(Guid account, OrderSide side, int price, long quantity, long sequence,
        OrderTimeInForce tif = OrderTimeInForce.GoodTillCancelled, Guid? outcome = null) =>
        Order.Create(account, _market, outcome ?? _outcome, side, tif, OrderSource.Limit, price, quantity, Guid.NewGuid(), sequence, _now.AddSeconds(-sequence));
}
