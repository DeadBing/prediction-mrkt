using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Settlement;

public sealed record SettlementHolding(Guid AccountId, Guid OutcomeId, long Quantity);
public sealed record SettlementPlan(
    IReadOnlyDictionary<Guid, long> AccountPayouts,
    IReadOnlyDictionary<Guid, long> OutcomeSupply,
    long TotalPayoutAtoms,
    int PositionsToBurn);

public static class SettlementCalculator
{
    public static SettlementPlan Build(
        long outstandingSets,
        long lockedCollateralAtoms,
        IReadOnlyDictionary<Guid, int> payoutAtomsByOutcome,
        IEnumerable<SettlementHolding> holdings)
    {
        if (outstandingSets < 0 || lockedCollateralAtoms < 0) throw new DomainException("Collateral state cannot be negative.");
        if (payoutAtomsByOutcome.Count is < MarketConstants.MinOutcomes or > MarketConstants.MaxOutcomes ||
            payoutAtomsByOutcome.Values.Any(x => x < 0) || payoutAtomsByOutcome.Values.Sum() != MarketConstants.PayoutAtoms)
            throw new DomainException("Settlement payout vector must contain 2 to 10 outcomes and sum to 10,000 atoms.");

        var rows = holdings.Where(x => x.Quantity > 0).ToArray();
        if (rows.Any(x => !payoutAtomsByOutcome.ContainsKey(x.OutcomeId))) throw new DomainException("A position references an outcome outside the payout vector.");

        var supply = payoutAtomsByOutcome.Keys.ToDictionary(
            outcomeId => outcomeId,
            outcomeId => rows.Where(x => x.OutcomeId == outcomeId).Sum(x => checked(x.Quantity)));
        if (supply.Values.Any(quantity => quantity != outstandingSets)) throw new DomainException("Outcome token supply does not equal outstanding complete sets.");
        if (lockedCollateralAtoms != checked(outstandingSets * MarketConstants.PayoutAtoms)) throw new DomainException("Collateral is not fully backed by outstanding complete sets.");

        var accountPayouts = rows.GroupBy(x => x.AccountId).ToDictionary(
            group => group.Key,
            group => group.Sum(row => checked(row.Quantity * payoutAtomsByOutcome[row.OutcomeId])));
        var total = accountPayouts.Values.Sum(x => checked(x));
        if (total != lockedCollateralAtoms) throw new DomainException("Holder payouts do not reconcile with market collateral.");
        return new SettlementPlan(accountPayouts, supply, total, rows.Length);
    }
}
