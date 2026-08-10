using PredictionMarket.Application.Settlement;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class SettlementCalculatorTests
{
    [Fact]
    public void Winning_outcome_pays_current_holders_and_reconciles_exact_collateral()
    {
        var yes = Guid.NewGuid(); var no = Guid.NewGuid(); var other = Guid.NewGuid();
        var alice = Guid.NewGuid(); var bob = Guid.NewGuid();
        var payouts = new Dictionary<Guid, int> { [yes] = 10_000, [no] = 0, [other] = 0 };
        var holdings = new[]
        {
            new SettlementHolding(alice, yes, 1), new SettlementHolding(alice, no, 2), new SettlementHolding(alice, other, 1),
            new SettlementHolding(bob, yes, 1), new SettlementHolding(bob, other, 1)
        };

        var plan = SettlementCalculator.Build(2, 20_000, payouts, holdings);

        Assert.Equal(10_000, plan.AccountPayouts[alice]);
        Assert.Equal(10_000, plan.AccountPayouts[bob]);
        Assert.Equal(20_000, plan.TotalPayoutAtoms);
        Assert.All(plan.OutcomeSupply.Values, quantity => Assert.Equal(2, quantity));
    }

    [Fact]
    public void Void_vector_distributes_one_complete_set_without_rounding_leak()
    {
        var outcomes = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var accounts = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var payouts = new Dictionary<Guid, int> { [outcomes[0]] = 3_334, [outcomes[1]] = 3_333, [outcomes[2]] = 3_333 };
        var holdings = outcomes.Select((outcome, index) => new SettlementHolding(accounts[index], outcome, 1));

        var plan = SettlementCalculator.Build(1, 10_000, payouts, holdings);

        Assert.Equal(10_000, plan.TotalPayoutAtoms);
        Assert.Equal(3_334, plan.AccountPayouts[accounts[0]]);
    }

    [Fact]
    public void Supply_mismatch_blocks_settlement_before_any_payment()
    {
        var yes = Guid.NewGuid(); var no = Guid.NewGuid();
        var payouts = new Dictionary<Guid, int> { [yes] = 10_000, [no] = 0 };
        var holdings = new[] { new SettlementHolding(Guid.NewGuid(), yes, 2), new SettlementHolding(Guid.NewGuid(), no, 1) };

        Assert.Throws<DomainException>(() => SettlementCalculator.Build(2, 20_000, payouts, holdings));
    }
}
