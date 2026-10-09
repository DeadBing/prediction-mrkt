using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class MarketMakerQuotePlannerTests
{
    [Theory]
    [InlineData(OrderSide.Buy, 5_000, 4_900)]
    [InlineData(OrderSide.Sell, 5_000, 5_100)]
    public void Competitive_participant_depth_suppresses_only_the_available_quantity_once(OrderSide side, int participantPrice, int quotePrice)
    {
        var outcome = Guid.NewGuid();
        var step = side == OrderSide.Buy ? -100 : 100;
        MarketMakerQuote[] quotes = [new(outcome, side, 0, quotePrice, 4), new(outcome, side, 1, quotePrice + step, 4),
            new(outcome, side, 2, quotePrice + 2 * step, 4)];

        var remaining = MarketMakerQuotePlanner.Supplement(quotes, [new(outcome, side, participantPrice, 6)]);

        Assert.Equal([1, 2], remaining.Select(x => x.Level));
        Assert.Equal([2L, 4L], remaining.Select(x => x.Quantity));
        Assert.Equal(6, remaining.Sum(x => x.Quantity));
    }

    [Theory]
    [InlineData(OrderSide.Buy, 4_800, 4_900)]
    [InlineData(OrderSide.Sell, 5_200, 5_100)]
    public void Worse_participant_prices_leave_better_quotes_and_only_replace_competitive_levels(OrderSide side, int participantPrice, int quotePrice)
    {
        var outcome = Guid.NewGuid();
        var step = side == OrderSide.Buy ? -100 : 100;
        MarketMakerQuote[] quotes = [new(outcome, side, 2, quotePrice + 2 * step, 4), new(outcome, side, 0, quotePrice, 4),
            new(outcome, side, 1, quotePrice + step, 4)];

        var remaining = MarketMakerQuotePlanner.Supplement(quotes, [new(outcome, side, participantPrice, 6)]);

        Assert.Equal([0, 2], remaining.OrderBy(x => x.Level).Select(x => x.Level));
        Assert.Equal([4L, 2L], remaining.OrderBy(x => x.Level).Select(x => x.Quantity));
    }

    [Fact]
    public void Noncompetitive_wrong_side_and_other_outcome_orders_do_not_suppress_quotes()
    {
        var outcome = Guid.NewGuid();
        MarketMakerQuote[] quotes = [new(outcome, OrderSide.Buy, 0, 4_900, 4), new(outcome, OrderSide.Sell, 0, 5_100, 4)];

        var remaining = MarketMakerQuotePlanner.Supplement(quotes,
            [new(outcome, OrderSide.Buy, 4_800, 100), new(outcome, OrderSide.Sell, 5_200, 100),
                new(Guid.NewGuid(), OrderSide.Buy, 6_000, 100)]);

        Assert.Equal(quotes, remaining);
    }

    [Fact]
    public void Equal_price_full_participant_depth_leaves_no_mm_quote()
    {
        var outcome = Guid.NewGuid();
        MarketMakerQuote[] quotes = [new(outcome, OrderSide.Sell, 0, 5_100, 4)];

        Assert.Empty(MarketMakerQuotePlanner.Supplement(quotes, [new(outcome, OrderSide.Sell, 5_100, 4)]));
    }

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
