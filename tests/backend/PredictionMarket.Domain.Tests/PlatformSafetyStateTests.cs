using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Safety;

namespace PredictionMarket.Domain.Tests;

public sealed class PlatformSafetyStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reconciliation_drift_stops_once_and_recovery_requires_a_reason()
    {
        var marketId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var state = PlatformSafetyState.CreateOperational(Now);

        Assert.True(state.StopForReconciliationDrift(marketId, ["Collateral differs."], Now.AddMinutes(1)));
        Assert.False(state.StopForReconciliationDrift(Guid.NewGuid(), ["Another drift."], Now.AddMinutes(2)));
        Assert.True(state.IsStopped);
        Assert.Equal(marketId, state.TriggerMarketId);
        Assert.Contains("Collateral differs", state.StopReason);
        Assert.Throws<DomainException>(() => state.Recover(actorId, "no", Now.AddMinutes(3)));

        state.Recover(actorId, "Verified all collateral projections", Now.AddMinutes(4));

        Assert.False(state.IsStopped);
        Assert.Equal(actorId, state.RecoveredByUserId);
        Assert.Equal("Verified all collateral projections", state.RecoveryReason);
    }
}
