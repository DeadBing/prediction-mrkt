using PredictionMarket.Application.Markets;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

public sealed record MarketMakerOutcomeInput(Guid OutcomeId, decimal FairWeight, int SortOrder, long OwnedQuantity);
public sealed record MarketMakerQuote(Guid OutcomeId, OrderSide Side, int Level, int PriceAtoms, long Quantity);
public sealed record MarketMakerQuotePlan(IReadOnlyList<NormalizedProbability> FairProbabilities, IReadOnlyList<MarketMakerQuote> Quotes, long BidNotionalAtoms);

public static class MarketMakerQuotePlanner
{
    public static MarketMakerQuotePlan Build(
        IReadOnlyCollection<MarketMakerOutcomeInput> outcomes,
        int spreadAtoms,
        int levels,
        int levelSpacingAtoms,
        long quoteSize,
        long maxCashBudgetAtoms,
        long availableCashAtoms,
        long maxInventoryPerOutcome)
    {
        if (outcomes.Count is < MarketConstants.MinOutcomes or > MarketConstants.MaxOutcomes) throw new DomainException("MM requires 2 to 10 outcomes.");
        if (spreadAtoms < 2 || levels < 1 || levelSpacingAtoms < 1 || quoteSize <= 0 || maxCashBudgetAtoms <= 0 || maxInventoryPerOutcome <= 0)
            throw new DomainException("MM quote parameters are invalid.");
        var fair = ProbabilityNormalizer.Normalize(outcomes.Select(x => new OutcomeWeight(x.OutcomeId, x.FairWeight, x.SortOrder)));
        var fairByOutcome = fair.ToDictionary(x => x.OutcomeId, x => x.ProbabilityBps);
        var quotes = new List<MarketMakerQuote>();
        var askCapacity = outcomes.ToDictionary(x => x.OutcomeId, x => Math.Min(x.OwnedQuantity, checked(quoteSize * levels)));
        var bidCapacity = outcomes.ToDictionary(x => x.OutcomeId, x => Math.Max(0, maxInventoryPerOutcome - x.OwnedQuantity));
        var cashRemaining = Math.Min(availableCashAtoms, maxCashBudgetAtoms);
        long bidNotional = 0;
        var usedPrices = new HashSet<(Guid, OrderSide, int)>();

        for (var level = 0; level < levels; level++)
        {
            foreach (var outcome in outcomes.OrderBy(x => x.SortOrder))
            {
                var center = fairByOutcome[outcome.OutcomeId];
                var bidPrice = Math.Clamp(center - spreadAtoms / 2 - level * levelSpacingAtoms,
                    MarketConstants.MinContractPriceAtoms, MarketConstants.MaxContractPriceAtoms);
                var askPrice = Math.Clamp(center + (spreadAtoms + 1) / 2 + level * levelSpacingAtoms,
                    MarketConstants.MinContractPriceAtoms, MarketConstants.MaxContractPriceAtoms);
                if (bidPrice >= askPrice) continue;

                if (bidCapacity[outcome.OutcomeId] > 0 && cashRemaining >= bidPrice && usedPrices.Add((outcome.OutcomeId, OrderSide.Buy, bidPrice)))
                {
                    var quantity = Math.Min(quoteSize, bidCapacity[outcome.OutcomeId]);
                    quantity = Math.Min(quantity, cashRemaining / bidPrice);
                    if (quantity > 0)
                    {
                        var notional = checked(quantity * bidPrice); quotes.Add(new MarketMakerQuote(outcome.OutcomeId, OrderSide.Buy, level, bidPrice, quantity));
                        bidCapacity[outcome.OutcomeId] -= quantity; cashRemaining -= notional; bidNotional = checked(bidNotional + notional);
                    }
                }

                if (askCapacity[outcome.OutcomeId] > 0 && usedPrices.Add((outcome.OutcomeId, OrderSide.Sell, askPrice)))
                {
                    var quantity = Math.Min(quoteSize, askCapacity[outcome.OutcomeId]);
                    quotes.Add(new MarketMakerQuote(outcome.OutcomeId, OrderSide.Sell, level, askPrice, quantity));
                    askCapacity[outcome.OutcomeId] -= quantity;
                }
            }
        }
        return new MarketMakerQuotePlan(fair, quotes, bidNotional);
    }
}
