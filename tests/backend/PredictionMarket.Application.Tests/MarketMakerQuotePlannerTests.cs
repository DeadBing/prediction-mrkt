using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class MarketMakerQuotePlannerTests
{
    [Fact]
    public void Fair_vector_is_normalized_and_quotes_respect_inventory_and_cash_limits()
    {
        var outcomes = new[]
        {
            new MarketMakerOutcomeInput(Guid.NewGuid(), 1m, 0, 25),
            new MarketMakerOutcomeInput(Guid.NewGuid(), 1m, 1, 12),
            new MarketMakerOutcomeInput(Guid.NewGuid(), 1m, 2, 0)
        };

        var plan = MarketMakerQuotePlanner.Build(outcomes, spreadAtoms: 200, levels: 3, levelSpacingAtoms: 100,
            quoteSize: 10, maxCashBudgetAtoms: 150_000, availableCashAtoms: 500_000, maxInventoryPerOutcome: 30);

        Assert.Equal(MarketConstants.PayoutAtoms, plan.FairProbabilities.Sum(x => x.ProbabilityBps));
        Assert.True(plan.BidNotionalAtoms <= 150_000);
        foreach (var outcome in outcomes)
        {
            Assert.True(plan.Quotes.Where(x => x.OutcomeId == outcome.OutcomeId && x.Side == OrderSide.Sell).Sum(x => x.Quantity) <= outcome.OwnedQuantity);
            Assert.True(plan.Quotes.Where(x => x.OutcomeId == outcome.OutcomeId && x.Side == OrderSide.Buy).Sum(x => x.Quantity) <= 30 - outcome.OwnedQuantity);
        }
    }

    [Fact]
    public void Default_depth_builds_three_non_crossing_levels_per_side_when_fully_funded()
    {
        var outcomeA = Guid.NewGuid();
        var outcomeB = Guid.NewGuid();
        var plan = MarketMakerQuotePlanner.Build(
            [new(outcomeA, 5_000m, 0, 100), new(outcomeB, 5_000m, 1, 100)],
            spreadAtoms: 200, levels: 3, levelSpacingAtoms: 100, quoteSize: 10,
            maxCashBudgetAtoms: 10_000_000, availableCashAtoms: 10_000_000, maxInventoryPerOutcome: 1_000);

        Assert.Equal(12, plan.Quotes.Count);
        foreach (var outcomeId in new[] { outcomeA, outcomeB })
        {
            var bids = plan.Quotes.Where(x => x.OutcomeId == outcomeId && x.Side == OrderSide.Buy).ToArray();
            var asks = plan.Quotes.Where(x => x.OutcomeId == outcomeId && x.Side == OrderSide.Sell).ToArray();
            Assert.Equal(3, bids.Length);
            Assert.Equal(3, asks.Length);
            Assert.True(bids.Max(x => x.PriceAtoms) < asks.Min(x => x.PriceAtoms));
        }
    }

    [Fact]
    public void Quote_prices_stay_inside_contract_bounds_near_probability_edges()
    {
        var plan = MarketMakerQuotePlanner.Build(
            [new(Guid.NewGuid(), 1m, 0, 100), new(Guid.NewGuid(), 9_999m, 1, 100)],
            spreadAtoms: 200, levels: 3, levelSpacingAtoms: 100, quoteSize: 10,
            maxCashBudgetAtoms: 10_000_000, availableCashAtoms: 10_000_000, maxInventoryPerOutcome: 1_000);

        Assert.NotEmpty(plan.Quotes);
        Assert.All(plan.Quotes, quote =>
            Assert.Equal((long)quote.PriceAtoms * quote.Quantity,
                MarketConstants.ValidateOrderNotional(quote.PriceAtoms, quote.Quantity, OrderSource.MarketMaker)));
        Assert.All(plan.Quotes.GroupBy(x => x.OutcomeId), quotes =>
            Assert.True(quotes.Where(x => x.Side == OrderSide.Buy).Max(x => x.PriceAtoms) <
                        quotes.Where(x => x.Side == OrderSide.Sell).Min(x => x.PriceAtoms)));
    }
}
