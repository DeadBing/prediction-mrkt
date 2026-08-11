using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Domain.Tests;

public sealed class ResolutionChallengeWindowTests
{
    [Fact]
    public void Confirmed_resolution_becomes_settlement_eligible_exactly_five_minutes_after_confirmation()
    {
        var proposedAt = new DateTimeOffset(2026, 8, 11, 10, 0, 0, TimeSpan.Zero);
        var confirmedAt = proposedAt.AddMinutes(2);
        var firstOutcomeId = Guid.NewGuid();
        var secondOutcomeId = Guid.NewGuid();
        var resolution = MarketResolution.Propose(Guid.NewGuid(), ResolutionMethod.Manual, firstOutcomeId, Guid.NewGuid(),
            "{\"source\":\"official\"}", "https://example.test/evidence", proposedAt);
        resolution.AddPayout(firstOutcomeId, MarketConstants.PayoutAtoms);
        resolution.AddPayout(secondOutcomeId, 0);
        resolution.Confirm(confirmedAt);
        var eligibleAt = confirmedAt.AddMinutes(5);

        Assert.Equal(TimeSpan.FromMinutes(5), MarketResolution.SettlementChallengeWindow);
        Assert.Equal(eligibleAt, resolution.GetSettlementEligibleAt());
        Assert.False(resolution.IsSettlementEligibleAt(eligibleAt.AddTicks(-1)));
        Assert.Throws<DomainException>(() => resolution.EnsureSettlementEligibleAt(eligibleAt.AddTicks(-1)));
        Assert.True(resolution.IsSettlementEligibleAt(eligibleAt));
        resolution.EnsureSettlementEligibleAt(eligibleAt);
    }
}
