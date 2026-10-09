using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class MarketMakerRiskCalculatorTests
{
    private static readonly Guid Yes = Guid.NewGuid();
    private static readonly Guid No = Guid.NewGuid();

    [Fact]
    public void Complete_sets_are_neutral_and_directional_inventory_has_the_documented_loss()
    {
        var initial = MarketMakerRiskCalculator.Calculate(10_000_000, 8_000_000, new Dictionary<Guid, long> { [Yes] = 200, [No] = 200 }, []);
        Assert.Equal(0, initial.WorstLossAtoms);
        var afterSale = MarketMakerRiskCalculator.Calculate(10_000_000, 8_900_000, new Dictionary<Guid, long> { [Yes] = 50, [No] = 200 }, []);
        Assert.Equal(600_000, afterSale.WorstLossAtoms);
        Assert.Equal(-600_000, afterSale.Outcomes.Single(x => x.OutcomeId == Yes).ProfitLossAtoms);
        Assert.Equal(900_000, afterSale.Outcomes.Single(x => x.OutcomeId == No).ProfitLossAtoms);
    }

    [Fact]
    public void Resting_orders_count_adverse_subsets_without_deducting_reservations_twice()
    {
        var positions = new Dictionary<Guid, long> { [Yes] = 10, [No] = 10 };
        MarketMakerRiskOrder[] orders = [new(Yes, OrderSide.Buy, 4_000, 3), new(Yes, OrderSide.Sell, 6_000, 4), new(No, OrderSide.Buy, 4_000, 2)];
        var risk = MarketMakerRiskCalculator.Calculate(1_000_000, 900_000, positions, orders);
        Assert.Equal(24_000, risk.WorstLossAtoms);
        // Independently enumerate every possible partial fill and winner, using the resulting economic state.
        for (var yesBuy = 0; yesBuy <= 3; yesBuy++)
        for (var yesSell = 0; yesSell <= 4; yesSell++)
        for (var noBuy = 0; noBuy <= 2; noBuy++)
        {
            var cash = 900_000 - yesBuy * 4_000 + yesSell * 6_000 - noBuy * 4_000;
            Assert.True(cash + (10 + yesBuy - yesSell) * 10_000 >= 1_000_000 - risk.WorstLossAtoms);
            Assert.True(cash + (10 + noBuy) * 10_000 >= 1_000_000 - risk.WorstLossAtoms);
        }
        Assert.Equal(1, MarketMakerRiskCalculator.AllowedQuantity(risk, 30_000, new(Yes, OrderSide.Sell, 6_000, 100)));
        Assert.Equal(0, MarketMakerRiskCalculator.AllowedQuantity(risk, 23_999, new(No, OrderSide.Sell, 6_000, 100)));
    }

    [Fact]
    public void Every_outcome_is_checked_in_a_multi_outcome_market()
    {
        var third = Guid.NewGuid();
        var risk = MarketMakerRiskCalculator.Calculate(1_000_000, 1_000_000,
            new Dictionary<Guid, long> { [Yes] = 0, [No] = 0, [third] = 0 }, [new(Yes, OrderSide.Buy, 3_000, 10), new(No, OrderSide.Buy, 3_000, 10)]);
        Assert.Equal(60_000, risk.WorstLossAtoms);
        Assert.Equal(-60_000, risk.Outcomes.Single(x => x.OutcomeId == third).ProfitLossAtoms);
    }

    [Theory]
    [InlineData(OrderSide.Sell, 6_000, -8_000, 12_000)]
    [InlineData(OrderSide.Buy, 4_000, 12_000, -8_000)]
    public void Execution_simulation_matches_cash_and_inventory_for_every_winner(OrderSide side, int price, long yesPnl, long noPnl)
    {
        var neutral = MarketMakerRiskCalculator.Calculate(100_000, 60_000,
            new Dictionary<Guid, long> { [Yes] = 4, [No] = 4 }, []);

        var result = MarketMakerRiskCalculator.ApplyExecution(neutral, new(Yes, side, price, 2));

        Assert.Equal(8_000, result.WorstLossAtoms);
        Assert.Equal(yesPnl, result.Outcomes.Single(x => x.OutcomeId == Yes).ProfitLossAtoms);
        Assert.Equal(noPnl, result.Outcomes.Single(x => x.OutcomeId == No).ProfitLossAtoms);
        Assert.Equal(0, neutral.WorstLossAtoms);
    }

    [Fact]
    public void Actual_execution_can_reduce_existing_directional_loss_without_profit_offsets()
    {
        var neutral = MarketMakerRiskCalculator.Calculate(100_000, 60_000,
            new Dictionary<Guid, long> { [Yes] = 4, [No] = 4 }, []);
        var directional = MarketMakerRiskCalculator.ApplyExecution(neutral, new(Yes, OrderSide.Sell, 6_000, 2));

        var balanced = MarketMakerRiskCalculator.ApplyExecution(directional, new(No, OrderSide.Sell, 6_000, 2));

        Assert.Equal(8_000, directional.WorstLossAtoms);
        Assert.Equal(0, balanced.WorstLossAtoms);
        Assert.All(balanced.Outcomes, outcome => Assert.Equal(4_000, outcome.ProfitLossAtoms));
    }

    [Theory]
    [InlineData(OrderSide.Sell, 6_000, -8_192, 11_808)]
    [InlineData(OrderSide.Buy, 4_000, 11_808, -8_192)]
    public void Execution_fees_reduce_terminal_cash_for_every_outcome(OrderSide side, int price, long yesPnl, long noPnl)
    {
        var neutral = MarketMakerRiskCalculator.Calculate(100_000, 60_000,
            new Dictionary<Guid, long> { [Yes] = 4, [No] = 4 }, []);
        var execution = new MarketMakerRiskOrder(Yes, side, price, 2, 0.04m);
        var result = MarketMakerRiskCalculator.ApplyExecution(neutral, execution);
        Assert.Equal(8_192, result.WorstLossAtoms);
        Assert.Equal(yesPnl, result.Outcomes.Single(x => x.OutcomeId == Yes).ProfitLossAtoms);
        Assert.Equal(noPnl, result.Outcomes.Single(x => x.OutcomeId == No).ProfitLossAtoms);
        Assert.Equal(1, MarketMakerRiskCalculator.AllowedQuantity(neutral, 8_191, execution));
    }

    [Fact]
    public void Fragmented_order_risk_is_conservative_but_execution_rounds_only_once_per_fill()
    {
        var quantities = new Dictionary<Guid, long> { [Yes] = 0, [No] = 0 };
        var order = new MarketMakerRiskOrder(Yes, OrderSide.Buy, 3_333, 3, 0.0001m);
        var initial = MarketMakerRiskCalculator.Calculate(100_000, 100_000, quantities, []);
        var resting = MarketMakerRiskCalculator.Calculate(100_000, 100_000, quantities, [order]);
        var executed = MarketMakerRiskCalculator.ApplyExecution(initial, order);
        Assert.Equal(10_002, resting.WorstLossAtoms);
        Assert.Equal(10_000, executed.WorstLossAtoms);
    }
}
