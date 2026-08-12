using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Domain.Tests;

public sealed class ResolutionCorrectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Correction_requires_a_second_admin_and_restarts_challenge_window()
    {
        var proposer = Guid.NewGuid();
        var confirmer = Guid.NewGuid();
        var winner = Guid.NewGuid();
        var correction = CreateCorrection(proposer, winner);
        correction.AddPayout(winner, MarketConstants.PayoutAtoms);
        correction.AddPayout(Guid.NewGuid(), 0);

        Assert.Throws<DomainException>(() => correction.Confirm(proposer, Now.AddMinutes(1)));
        correction.Confirm(confirmer, Now.AddMinutes(1));

        Assert.Equal(ResolutionCorrectionStatus.Confirmed, correction.Status);
        Assert.Equal(confirmer, correction.ConfirmedByUserId);
        Assert.Equal(Now.AddMinutes(6), correction.GetSettlementEligibleAt());
    }

    [Fact]
    public void Compensation_is_positive_only_and_recorded_once()
    {
        var payment = ResolutionCompensationPayment.Create(Guid.NewGuid(), Guid.NewGuid(), 80_000, 30_000, Now);
        Assert.Equal(50_000, payment.PaidAtoms);
        Assert.Throws<DomainException>(() => ResolutionCompensationPayment.Create(
            Guid.NewGuid(), Guid.NewGuid(), 30_000, 30_000, Now));

        var winner = Guid.NewGuid();
        var correction = CreateCorrection(Guid.NewGuid(), winner);
        correction.AddPayout(winner, 10_000);
        correction.AddPayout(Guid.NewGuid(), 0);
        correction.Confirm(Guid.NewGuid(), Now.AddMinutes(1));
        correction.RecordCompensation(50_000, Guid.NewGuid(), Now.AddMinutes(2));

        Assert.Equal(50_000, correction.CompensationAtoms);
        Assert.Throws<DomainException>(() => correction.RecordCompensation(0, null, Now.AddMinutes(3)));
    }

    [Theory]
    [InlineData("{garbage}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Correction_rejects_malformed_or_non_object_evidence(string evidenceJson)
    {
        Assert.Throws<DomainException>(() => ResolutionCorrection.Propose(
            Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 2,
            ResolutionCorrectionKind.Correction, ResolutionMethod.Manual, Guid.NewGuid(), Guid.NewGuid(),
            "Published evidence changed after the initial result",
            evidenceJson, null, Now));
    }

    private static ResolutionCorrection CreateCorrection(Guid proposer, Guid winner) =>
        ResolutionCorrection.Propose(
            Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 2,
            ResolutionCorrectionKind.Correction, ResolutionMethod.Manual, winner, proposer,
            "Published evidence changed after the initial result",
            "{\"source\":\"official\"}", "https://example.com/evidence", Now);
}
