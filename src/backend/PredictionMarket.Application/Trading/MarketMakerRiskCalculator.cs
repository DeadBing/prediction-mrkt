using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

public sealed record MarketMakerRiskOrder(Guid OutcomeId, OrderSide Side, int PriceAtoms, long Quantity);
public sealed record MarketMakerOutcomeRisk(Guid OutcomeId, long TerminalAtoms, long ProfitLossAtoms);
public sealed record MarketMakerRisk(long WorstLossAtoms, IReadOnlyList<MarketMakerOutcomeRisk> Outcomes);

public static class MarketMakerRiskCalculator
{
    // Cash includes reservations; inventory includes reserved tokens. Each resting order can fill
    // independently, so count only its adverse contribution for each possible winning outcome.
    public static MarketMakerRisk Calculate(long fundedAtoms, long cashAtoms, IReadOnlyDictionary<Guid, long> quantities,
        IEnumerable<MarketMakerRiskOrder> orders)
    {
        var resting = orders.ToArray();
        var outcomes = quantities.Select(position =>
        {
            var terminal = checked(cashAtoms + position.Value * MarketConstants.PayoutAtoms);
            foreach (var order in resting)
                terminal = checked(terminal + Math.Min(0, UnitChange(position.Key, order)) * order.Quantity);
            return new MarketMakerOutcomeRisk(position.Key, terminal, checked(terminal - fundedAtoms));
        }).ToArray();
        if (outcomes.Length < 2) throw new DomainException("MM risk requires all market outcomes.");
        return new MarketMakerRisk(Math.Max(0, checked(-outcomes.Min(x => x.ProfitLossAtoms))), outcomes);
    }

    public static long AllowedQuantity(MarketMakerRisk risk, long maxLossAtoms, MarketMakerRiskOrder order)
    {
        var allowed = order.Quantity;
        foreach (var outcome in risk.Outcomes)
        {
            var headroom = checked(outcome.ProfitLossAtoms + maxLossAtoms);
            if (headroom < 0) return 0;
            var cost = -Math.Min(0, UnitChange(outcome.OutcomeId, order));
            if (cost > 0) allowed = Math.Min(allowed, headroom / cost);
        }
        return allowed;
    }

    public static MarketMakerRisk ApplyExecution(MarketMakerRisk risk, MarketMakerRiskOrder execution)
    {
        var outcomes = risk.Outcomes.Select(outcome =>
        {
            var change = checked(UnitChange(outcome.OutcomeId, execution) * execution.Quantity);
            return outcome with { TerminalAtoms = checked(outcome.TerminalAtoms + change),
                ProfitLossAtoms = checked(outcome.ProfitLossAtoms + change) };
        }).ToArray();
        return new MarketMakerRisk(Math.Max(0, checked(-outcomes.Min(x => x.ProfitLossAtoms))), outcomes);
    }

    private static long UnitChange(Guid winner, MarketMakerRiskOrder order)
    {
        long payout = winner == order.OutcomeId ? MarketConstants.PayoutAtoms : 0;
        return order.Side == OrderSide.Buy ? payout - order.PriceAtoms : order.PriceAtoms - payout;
    }
}
