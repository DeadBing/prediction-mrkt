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

    private Order NewOrder(Guid account, OrderSide side, int price, long quantity, long sequence,
        OrderTimeInForce tif = OrderTimeInForce.GoodTillCancelled) =>
        Order.Create(account, _market, _outcome, side, tif, OrderSource.Limit, price, quantity, Guid.NewGuid(), sequence, _now.AddSeconds(-sequence));
}
