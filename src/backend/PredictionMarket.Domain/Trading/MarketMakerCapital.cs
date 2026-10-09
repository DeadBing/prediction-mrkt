using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public sealed class MarketMakerCapital
{
    private MarketMakerCapital() { }
    public Guid MarketId { get; private set; }
    public Guid AccountId { get; private set; }
    public long FundedAtoms { get; private set; }
    public long MaxLossAtoms { get; private set; }
    public long ReservedRiskAtoms { get; private set; }
    public long Revision { get; private set; }
    public Guid ApprovedProposalId { get; private set; }
    public long ReturnedAtoms { get; private set; }
    public long FinalLossAtoms { get; private set; }
    public DateTimeOffset? ReturnedAt { get; private set; }
    public int PnlBasisVersion { get; private set; }

    public static MarketMakerCapital Create(Guid marketId, Guid accountId) => new() { MarketId = marketId, AccountId = accountId, PnlBasisVersion = 1 };

    public void Approve(Guid proposalId, long fundedAtoms, long maxLossAtoms, long currentRiskAtoms)
    {
        if (ReturnedAt.HasValue || fundedAtoms <= 0 || fundedAtoms < FundedAtoms || maxLossAtoms < 0 || maxLossAtoms > fundedAtoms)
            throw new DomainException("Invalid MM capital allocation.");
        FundedAtoms = fundedAtoms; MaxLossAtoms = maxLossAtoms;
        ReservedRiskAtoms = Math.Max(maxLossAtoms, currentRiskAtoms);
        ApprovedProposalId = proposalId; Revision = checked(Revision + 1);
    }

    public void RecordReturn(long atoms, DateTimeOffset now)
    {
        if (atoms < 0) throw new DomainException("Invalid MM capital return.");
        ReturnedAtoms = checked(ReturnedAtoms + atoms);
        // Later compensation may be swept, but never replenishes the approved pilot loss envelope.
        if (!ReturnedAt.HasValue) FinalLossAtoms = Math.Max(0, FundedAtoms - ReturnedAtoms);
        ReturnedAt ??= now; ReservedRiskAtoms = 0;
    }
}

public sealed class MarketMakerCapitalProposal
{
    private MarketMakerCapitalProposal() { }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid ProposedBy { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public long ExpectedRevision { get; private set; }
    public string RequestJson { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    public static MarketMakerCapitalProposal Create(Guid id, Guid marketId, Guid adminId, long revision, string requestJson, DateTimeOffset now)
        => new() { Id = id, MarketId = marketId, ProposedBy = adminId, ExpectedRevision = revision, RequestJson = requestJson, CreatedAt = now };
    public void Cancel(DateTimeOffset now) { if (!ConfirmedAt.HasValue) CancelledAt ??= now; }
    public void Confirm(Guid adminId, DateTimeOffset now)
    {
        if (CancelledAt.HasValue || ConfirmedAt.HasValue)
            throw new DomainException("MM capital requires a pending proposal.");
        ConfirmedBy = adminId; ConfirmedAt = now;
    }
}
