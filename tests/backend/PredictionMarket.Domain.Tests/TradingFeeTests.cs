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
}
