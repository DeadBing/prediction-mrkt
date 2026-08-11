using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Resolution;

public sealed class MarketResolution
{
    public static TimeSpan SettlementChallengeWindow => TimeSpan.FromMinutes(5);

    private readonly List<ResolutionPayout> _payouts = [];
    private MarketResolution() { }
    private MarketResolution(Guid marketId, ResolutionMethod method, Guid? winningOutcomeId, Guid proposedByUserId, string evidenceJson, string? sourceUrl, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); MarketId = marketId; Method = method; WinningOutcomeId = winningOutcomeId;
        ProposedByUserId = proposedByUserId; EvidenceJson = evidenceJson; SourceUrl = sourceUrl; Status = ResolutionStatus.Proposed; ProposedAt = now;
    }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public ResolutionMethod Method { get; private set; }
    public ResolutionStatus Status { get; private set; }
    public Guid? WinningOutcomeId { get; private set; }
    public Guid ProposedByUserId { get; private set; }
    public string EvidenceJson { get; private set; } = "{}";
    public string? SourceUrl { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public IReadOnlyCollection<ResolutionPayout> Payouts => _payouts;
    public static MarketResolution Propose(Guid marketId, ResolutionMethod method, Guid? winner, Guid adminId, string evidenceJson, string? sourceUrl, DateTimeOffset now) =>
        new(marketId, method, winner, adminId, evidenceJson, sourceUrl, now);
    public void AddPayout(Guid outcomeId, int payoutAtoms)
    {
        if (Status != ResolutionStatus.Proposed || payoutAtoms < 0 || _payouts.Any(x => x.OutcomeId == outcomeId)) throw new DomainException("Invalid resolution payout.");
        _payouts.Add(ResolutionPayout.Create(Id, outcomeId, payoutAtoms));
    }
    public void Confirm(DateTimeOffset now)
    {
        if (Status != ResolutionStatus.Proposed || _payouts.Count < 2 || _payouts.Sum(x => x.PayoutAtoms) != MarketConstants.PayoutAtoms) throw new DomainException("Resolution payout vector must sum to 10,000 atoms.");
        Status = ResolutionStatus.Confirmed; ConfirmedAt = now;
    }

    public DateTimeOffset GetSettlementEligibleAt()
    {
        var challengeStartedAt = ConfirmedAt is { } confirmedAt && confirmedAt > ProposedAt ? confirmedAt : ProposedAt;
        return challengeStartedAt.Add(SettlementChallengeWindow);
    }

    public bool IsSettlementEligibleAt(DateTimeOffset now) =>
        Status == ResolutionStatus.Confirmed && now >= GetSettlementEligibleAt();

    public void EnsureSettlementEligibleAt(DateTimeOffset now)
    {
        if (Status != ResolutionStatus.Confirmed) throw new DomainException("Resolution is not confirmed.");
        if (!IsSettlementEligibleAt(now)) throw new DomainException("Resolution challenge window is still open.");
    }
}

public sealed class ResolutionPayout
{
    private ResolutionPayout() { }
    private ResolutionPayout(Guid resolutionId, Guid outcomeId, int payoutAtoms) { Id = Guid.NewGuid(); ResolutionId = resolutionId; OutcomeId = outcomeId; PayoutAtoms = payoutAtoms; }
    public Guid Id { get; private set; }
    public Guid ResolutionId { get; private set; }
    public Guid OutcomeId { get; private set; }
    public int PayoutAtoms { get; private set; }
    internal static ResolutionPayout Create(Guid resolutionId, Guid outcomeId, int payoutAtoms) => new(resolutionId, outcomeId, payoutAtoms);
}
