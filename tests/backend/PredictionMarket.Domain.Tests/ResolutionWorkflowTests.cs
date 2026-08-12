using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Domain.Tests;

public sealed class ResolutionWorkflowTests
{
    private static readonly DateTimeOffset SubmittedAt = new(2026, 8, 12, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, MarketDisputeBond.MinimumAtoms)]
    [InlineData(5_000_000, MarketDisputeBond.MinimumAtoms)]
    [InlineData(5_000_001, 50_001)]
    [InlineData(100_000_000, MarketDisputeBond.MaximumAtoms)]
    [InlineData(long.MaxValue, MarketDisputeBond.MaximumAtoms)]
    public void Bond_is_one_percent_rounded_up_with_floor_and_cap(long exposureAtoms, long expectedAtoms)
    {
        Assert.Equal(expectedAtoms, MarketDisputeBond.Calculate(exposureAtoms));
    }

    [Fact]
    public void Bond_rejects_non_positive_exposure()
    {
        Assert.Throws<DomainException>(() => MarketDisputeBond.Calculate(0));
    }

    [Fact]
    public void Submission_is_allowed_before_but_not_at_the_exact_challenge_deadline()
    {
        var deadline = SubmittedAt.AddMinutes(5);

        var dispute = CreateDispute(deadline.AddTicks(-1), deadline);

        Assert.Equal(MarketDisputeStatus.PendingReview, dispute.Status);
        Assert.Equal(DisputeBondStatus.Reserved, dispute.BondStatus);
        Assert.Throws<DomainException>(() => CreateDispute(deadline, deadline));
    }

    [Fact]
    public void Accepted_dispute_releases_bond_and_is_resolved_only_by_a_new_revision()
    {
        var dispute = CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5));
        var adminId = Guid.NewGuid();

        var decision = dispute.Accept(adminId, "Primary evidence was rechecked", SubmittedAt.AddMinutes(1));

        Assert.Equal(DisputeDecisionKind.Accept, decision.Kind);
        Assert.Equal(adminId, decision.AdminUserId);
        Assert.Equal(MarketDisputeStatus.Accepted, dispute.Status);
        Assert.Equal(DisputeBondStatus.Released, dispute.BondStatus);
        Assert.Same(decision, dispute.Decision);
        Assert.Throws<DomainException>(() => dispute.Resolve(dispute.ResolutionId, SubmittedAt.AddMinutes(2)));

        var replacementResolutionId = Guid.NewGuid();
        dispute.Resolve(replacementResolutionId, SubmittedAt.AddMinutes(2));

        Assert.Equal(MarketDisputeStatus.Resolved, dispute.Status);
        Assert.Equal(replacementResolutionId, dispute.ResolvedByResolutionId);
        Assert.Equal(SubmittedAt.AddMinutes(2), dispute.ResolvedAt);
        Assert.Throws<DomainException>(() => dispute.Resolve(Guid.NewGuid(), SubmittedAt.AddMinutes(3)));
    }

    [Fact]
    public void Rejected_dispute_forfeits_bond_and_cannot_be_decided_or_resolved_again()
    {
        var dispute = CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5));

        var decision = dispute.Reject(Guid.NewGuid(), "Evidence matches the published source", SubmittedAt.AddMinutes(1));

        Assert.Equal(DisputeDecisionKind.Reject, decision.Kind);
        Assert.Equal(MarketDisputeStatus.Rejected, dispute.Status);
        Assert.Equal(DisputeBondStatus.Forfeited, dispute.BondStatus);
        Assert.Throws<DomainException>(() => dispute.Accept(Guid.NewGuid(), "A second decision is invalid", SubmittedAt.AddMinutes(2)));
        Assert.Throws<DomainException>(() => dispute.Resolve(Guid.NewGuid(), SubmittedAt.AddMinutes(2)));
    }

    [Fact]
    public void New_revision_resolves_pending_dispute_and_releases_reserved_bond()
    {
        var dispute = CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5));

        dispute.Resolve(Guid.NewGuid(), SubmittedAt.AddMinutes(1));

        Assert.Equal(MarketDisputeStatus.Resolved, dispute.Status);
        Assert.Equal(DisputeBondStatus.Released, dispute.BondStatus);
    }

    [Fact]
    public void Incident_factories_enforce_trigger_shape_and_resolution_revision()
    {
        var marketId = Guid.NewGuid();
        var baselineResolutionId = Guid.NewGuid();
        var disputeId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var referenceCandleId = Guid.NewGuid();
        var accepted = ResolutionIncident.OpenForAcceptedDispute(
            marketId, baselineResolutionId, disputeId, adminId, "Accepted participant dispute", SubmittedAt);
        var provider = ResolutionIncident.OpenForProviderCorrection(
            marketId, baselineResolutionId, referenceCandleId, "Provider published corrected evidence", SubmittedAt);
        var manual = ResolutionIncident.OpenManually(
            marketId, baselineResolutionId, adminId, "Manual evidence review requested", SubmittedAt);

        Assert.Equal(ResolutionIncidentTrigger.AcceptedDispute, accepted.Trigger);
        Assert.Equal(disputeId, accepted.TriggerDisputeId);
        Assert.Equal(ResolutionIncidentTrigger.ProviderCorrection, provider.Trigger);
        Assert.Equal(referenceCandleId, provider.ObservedReferenceCandleId);
        Assert.Equal(ResolutionIncidentTrigger.Manual, manual.Trigger);
        Assert.Throws<DomainException>(() => accepted.Resolve(baselineResolutionId, SubmittedAt.AddMinutes(1)));

        var replacementResolutionId = Guid.NewGuid();
        accepted.Resolve(replacementResolutionId, SubmittedAt.AddMinutes(1));

        Assert.Equal(ResolutionIncidentStatus.Resolved, accepted.Status);
        Assert.Equal(replacementResolutionId, accepted.ResolvedByResolutionId);
        Assert.Throws<DomainException>(() => accepted.Resolve(Guid.NewGuid(), SubmittedAt.AddMinutes(2)));
    }

    [Fact]
    public void Submission_requires_meaningful_reason_and_server_built_json_snapshot()
    {
        Assert.Throws<DomainException>(() => CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5), reason: "---"));
        Assert.Throws<DomainException>(() => CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5), snapshot: "[]"));
        Assert.Throws<DomainException>(() => CreateDispute(SubmittedAt, SubmittedAt.AddMinutes(5), snapshot: "not-json"));
    }

    private static MarketDispute CreateDispute(
        DateTimeOffset submittedAt,
        DateTimeOffset challengeEndsAt,
        string reason = "The published evidence does not match the source",
        string snapshot = "{\"outcomes\":[{\"quantity\":10}]}") =>
        MarketDispute.Submit(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            reason,
            eligibleQuantityAtClose: 10,
            exposureAtomsAtClose: 10 * MarketConstants.PayoutAtoms,
            snapshot,
            submittedAt,
            challengeEndsAt);
}
