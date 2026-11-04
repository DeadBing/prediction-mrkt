using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Domain.Tests;

public sealed class TradingFeeTests
{
    [Theory]
    [InlineData(5000, 10, 0.04, 1000)]
    [InlineData(100, 1, 0.04, 4)]
    [InlineData(9900, 1, 0.04, 4)]
    [InlineData(3333, 3, 0.04, 267)]
    [InlineData(5000, 10, 0, 0)]
    public void Formula_rounds_up_once_per_fill(int price, long quantity, decimal rate, long expected) =>
        Assert.Equal(expected, TradingFeeCalculator.Calculate(price, quantity, rate));

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(0.0000001)]
    public void Unsupported_rates_are_rejected(decimal rate) =>
        Assert.Throws<DomainException>(() => TradingFeeCalculator.Calculate(5000, 1, rate));

    [Theory]
    [InlineData(100)]
    [InlineData(3333)]
    [InlineData(5000)]
    [InlineData(9900)]
    public void Reservation_covers_single_contract_fragmentation_and_price_improvement(int limit)
    {
        var maximum = TradingFeeCalculator.MaximumPerContract(limit, 0.123456m, 0.25m);
        for (var price = 100; price <= limit; price++)
            Assert.True(TradingFeeCalculator.Calculate(price, 1, 0.25m) <= maximum);
    }

    [Theory]
    [InlineData(5000, 200, 0.02, 20000)] // 100 VUSD executed => 2 VUSD fee.
    [InlineData(9900, 1, 0.02, 198)]
    [InlineData(100, 1, 0.02, 2)]
    [InlineData(3333, 3, 0.02, 200)]
    [InlineData(5000, 200, 0, 0)]
    public void Simple_fee_is_only_a_percentage_of_executed_notional(int price, long quantity, decimal rate, long fee) =>
        Assert.Equal(fee, TradingFeeCalculator.Calculate(price, quantity, rate, TradingFeeModel.ExecutedNotional));

    [Fact]
    public void Simple_fee_reserve_covers_fragmentation_and_every_price_below_limit()
    {
        const decimal rate = 0.123456m;
        foreach (var limit in new[] { 100, 3333, 5000, 9900 })
        {
            var maximum = TradingFeeCalculator.MaximumPerContract(limit, rate, rate, TradingFeeModel.ExecutedNotional);
            for (var price = 100; price <= limit; price++)
                Assert.True(TradingFeeCalculator.Calculate(price, 1, rate, TradingFeeModel.ExecutedNotional) <= maximum);
        }
    }

    [Fact]
    public void Existing_classic_order_and_new_simple_order_keep_their_own_fees_in_one_fill()
    {
        var legacy = TradingFeeProfile.Create(null, 4, .04m, .01m, null, DateTimeOffset.UnixEpoch);
        var market = Guid.NewGuid(); var outcome = Guid.NewGuid();
        var seller = Order.Create(Guid.NewGuid(), market, outcome, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 5000, 10, Guid.NewGuid(), 1, DateTimeOffset.UnixEpoch);
        var buyer = Order.Create(Guid.NewGuid(), market, outcome, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
            OrderSource.Quick, 5000, 10, Guid.NewGuid(), 2, DateTimeOffset.UnixEpoch);
        var simple = TradingFeeProfile.ForExecutedNotional(market, 3, .02m);
        buyer.SnapshotFees(simple);
        var fill = Fill.Create(seller, buyer, 4, DateTimeOffset.UnixEpoch);
        fill.ApplyFees(legacy, seller, buyer);
        Assert.Equal(400, fill.BuyerFeeAtoms);
        Assert.Equal(100, fill.SellerFeeAtoms);
        Assert.Equal(simple.Id, fill.BuyerFeeProfileId);
        Assert.Equal(legacy.Id, fill.SellerFeeProfileId);
        Assert.Equal(TradingFeeModel.ExecutedNotional, fill.BuyerFeeModel);
        Assert.Equal(TradingFeeModel.ProbabilityWeighted, fill.SellerFeeModel);
        Assert.Throws<DomainException>(() => fill.ApplyFees(legacy, seller, buyer));
        Assert.Throws<DomainException>(() => buyer.SnapshotFees(TradingFeeProfile.ForExecutedNotional(market, 4, .03m)));
        Assert.Equal(.02m, buyer.EffectiveFees(TradingFeeProfile.ForExecutedNotional(market, 5, .5m)).TakerRate);
    }

    [Fact]
    public void Smart_company_side_does_not_pay_itself_a_fee()
    {
        var market = Guid.NewGuid(); var outcome = Guid.NewGuid();
        var maker = Order.Create(Guid.NewGuid(), market, outcome, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.MarketMaker, 9900, 1, Guid.NewGuid(), 1, DateTimeOffset.UnixEpoch);
        var buyer = Order.Create(Guid.NewGuid(), market, outcome, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
            OrderSource.Quick, 9900, 1, Guid.NewGuid(), 2, DateTimeOffset.UnixEpoch);
        var simple = TradingFeeProfile.ForExecutedNotional(market, 1, .02m);
        maker.SnapshotFees(simple); buyer.SnapshotFees(simple);
        var fill = Fill.Create(maker, buyer, 1, DateTimeOffset.UnixEpoch);
        fill.ApplyFees(TradingFeeProfile.Default(), maker, buyer);
        Assert.Equal(198, fill.BuyerFeeAtoms);
        Assert.Equal(0, fill.SellerFeeAtoms);
        Assert.Equal(-98, MarketConstants.PayoutAtoms - fill.GrossAtoms - fill.BuyerFeeAtoms);
    }

    [Fact]
    public void Simple_profile_identity_is_stable_and_changes_with_market_revision_or_rate()
    {
        var market = Guid.NewGuid();
        var original = TradingFeeProfile.ForExecutedNotional(market, 1, .02m);
        Assert.Equal(original.Id, TradingFeeProfile.ForExecutedNotional(market, 1, .020000m).Id);
        Assert.NotEqual(original.Id, TradingFeeProfile.ForExecutedNotional(market, 2, .02m).Id);
        Assert.NotEqual(original.Id, TradingFeeProfile.ForExecutedNotional(market, 1, .03m).Id);
        Assert.NotEqual(original.Id, TradingFeeProfile.ForExecutedNotional(Guid.NewGuid(), 1, .02m).Id);
    }
}
