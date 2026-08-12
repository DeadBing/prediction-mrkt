using System.Text.Json;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Resolution;

public enum ResolutionCorrectionKind { Correction, Reaffirmation }
public enum ResolutionCorrectionStatus { Proposed, Confirmed, Rejected }

public sealed class ResolutionCorrection
{
    private readonly List<ResolutionCorrectionPayout> _payouts = [];
    private ResolutionCorrection() { }

    private ResolutionCorrection(
        Guid marketId,
        Guid baselineResolutionId,
        Guid? supersedesCorrectionId,
        Guid incidentId,
        int revisionNumber,
        ResolutionCorrectionKind kind,
        ResolutionMethod method,
        Guid? winningOutcomeId,
        Guid proposedByUserId,
        string reason,
        string evidenceJson,
        string? sourceUrl,
        DateTimeOffset now)
    {
        MarketDispute.RequireId(marketId, "Market");
        MarketDispute.RequireId(baselineResolutionId, "Baseline resolution");
        MarketDispute.RequireId(incidentId, "Resolution incident");
        MarketDispute.RequireId(proposedByUserId, "Proposing administrator");
        if (revisionNumber < 2) throw new DomainException("A correction revision number must be at least 2.");
        if (revisionNumber == 2 && supersedesCorrectionId is not null)
            throw new DomainException("The first correction cannot supersede another correction.");
        if (revisionNumber > 2 && supersedesCorrectionId is null)
            throw new DomainException("A later correction must supersede the previous correction.");
        if (method is not (ResolutionMethod.Manual or ResolutionMethod.Void))
            throw new DomainException("A correction must use a manual or void resolution method.");
        if (method == ResolutionMethod.Void && winningOutcomeId is not null)
            throw new DomainException("A void correction cannot name a winning outcome.");
        if (method != ResolutionMethod.Void && winningOutcomeId is null)
            throw new DomainException("A non-void correction requires a winning outcome.");

        Id = Guid.NewGuid();
        MarketId = marketId;
        BaselineResolutionId = baselineResolutionId;
        SupersedesCorrectionId = supersedesCorrectionId;
        IncidentId = incidentId;
        RevisionNumber = revisionNumber;
        Kind = kind;
        Method = method;
        WinningOutcomeId = winningOutcomeId;
        ProposedByUserId = proposedByUserId;
        Reason = MarketDispute.NormalizeReason(reason, 2_000, "Correction reason");
        EvidenceJson = NormalizeEvidence(evidenceJson);
        SourceUrl = NormalizeSourceUrl(sourceUrl);
        Status = ResolutionCorrectionStatus.Proposed;
        ProposedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid BaselineResolutionId { get; private set; }
    public Guid? SupersedesCorrectionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public int RevisionNumber { get; private set; }
    public ResolutionCorrectionKind Kind { get; private set; }
    public ResolutionMethod Method { get; private set; }
    public Guid? WinningOutcomeId { get; private set; }
    public ResolutionCorrectionStatus Status { get; private set; }
    public Guid ProposedByUserId { get; private set; }
    public Guid? ConfirmedByUserId { get; private set; }
    public Guid? RejectedByUserId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public string EvidenceJson { get; private set; } = "{}";
    public string? SourceUrl { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? RejectedAt { get; private set; }
    public DateTimeOffset? AppliedAt { get; private set; }
    public long CompensationAtoms { get; private set; }
    public Guid? CompensationJournalId { get; private set; }
    public DateTimeOffset? CompensatedAt { get; private set; }
    public IReadOnlyCollection<ResolutionCorrectionPayout> Payouts => _payouts;

    public static ResolutionCorrection Propose(
        Guid marketId,
        Guid baselineResolutionId,
        Guid? supersedesCorrectionId,
        Guid incidentId,
        int revisionNumber,
        ResolutionCorrectionKind kind,
        ResolutionMethod method,
        Guid? winningOutcomeId,
        Guid proposedByUserId,
        string reason,
        string evidenceJson,
        string? sourceUrl,
        DateTimeOffset now) =>
        new(marketId, baselineResolutionId, supersedesCorrectionId, incidentId, revisionNumber, kind,
            method, winningOutcomeId, proposedByUserId, reason, evidenceJson, sourceUrl, now);

    public void AddPayout(Guid outcomeId, int payoutAtoms)
    {
        MarketDispute.RequireId(outcomeId, "Outcome");
        if (Status != ResolutionCorrectionStatus.Proposed || payoutAtoms < 0 ||
            _payouts.Any(x => x.OutcomeId == outcomeId))
            throw new DomainException("Invalid correction payout.");
        _payouts.Add(ResolutionCorrectionPayout.Create(Id, outcomeId, payoutAtoms));
    }

    public void Confirm(Guid confirmingAdminId, DateTimeOffset now)
    {
        MarketDispute.RequireId(confirmingAdminId, "Confirming administrator");
        if (Status != ResolutionCorrectionStatus.Proposed)
            throw new DomainException("Only a proposed correction can be confirmed.");
        if (confirmingAdminId == ProposedByUserId)
            throw new DomainException("A different administrator must confirm the correction.");
        if (_payouts.Count < MarketConstants.MinOutcomes || _payouts.Sum(x => x.PayoutAtoms) != MarketConstants.PayoutAtoms)
            throw new DomainException("Correction payout vector must sum to 10,000 atoms.");
        if (now < ProposedAt) throw new DomainException("Correction confirmation cannot precede proposal.");
        Status = ResolutionCorrectionStatus.Confirmed;
        ConfirmedByUserId = confirmingAdminId;
        ConfirmedAt = now;
    }

    public void Reject(Guid rejectingAdminId, DateTimeOffset now)
    {
        MarketDispute.RequireId(rejectingAdminId, "Rejecting administrator");
        if (Status != ResolutionCorrectionStatus.Proposed)
            throw new DomainException("Only a proposed correction can be rejected.");
        if (now < ProposedAt) throw new DomainException("Correction rejection cannot precede proposal.");
        Status = ResolutionCorrectionStatus.Rejected;
        RejectedByUserId = rejectingAdminId;
        RejectedAt = now;
    }

    public DateTimeOffset GetSettlementEligibleAt()
    {
        if (Status != ResolutionCorrectionStatus.Confirmed || ConfirmedAt is null)
            throw new DomainException("Correction is not confirmed.");
        return ConfirmedAt.Value.Add(MarketResolution.SettlementChallengeWindow);
    }

    public void MarkApplied(DateTimeOffset now)
    {
        if (Status != ResolutionCorrectionStatus.Confirmed)
            throw new DomainException("Only a confirmed correction can be applied.");
        if (AppliedAt is not null) return;
        AppliedAt = now;
    }

    public void RecordCompensation(long atoms, Guid? journalId, DateTimeOffset now)
    {
        if (Status != ResolutionCorrectionStatus.Confirmed)
            throw new DomainException("Only a confirmed correction can be compensated.");
        if (CompensatedAt is not null) throw new DomainException("Correction compensation is already recorded.");
        if (atoms < 0 || (atoms == 0 && journalId is not null) || (atoms > 0 && journalId is null))
            throw new DomainException("Correction compensation journal is inconsistent.");
        CompensationAtoms = atoms;
        CompensationJournalId = journalId;
        CompensatedAt = now;
    }

    private static string NormalizeEvidence(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 2 or > 20_000)
            throw new DomainException("Correction evidence must be a JSON object.");
        try
        {
            using var document = JsonDocument.Parse(
                normalized,
                new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new DomainException("Correction evidence must be a JSON object.");
            return normalized;
        }
        catch (JsonException)
        {
            throw new DomainException("Correction evidence must be a valid JSON object.");
        }
    }

    private static string? NormalizeSourceUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.Length > 2_048 || !Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(uri.UserInfo))
            throw new DomainException("Correction source URL must be an absolute HTTP(S) URL without credentials.");
        return normalized;
    }
}

public sealed class ResolutionCorrectionPayout
{
    private ResolutionCorrectionPayout() { }
    private ResolutionCorrectionPayout(Guid correctionId, Guid outcomeId, int payoutAtoms)
    { Id = Guid.NewGuid(); CorrectionId = correctionId; OutcomeId = outcomeId; PayoutAtoms = payoutAtoms; }

    public Guid Id { get; private set; }
    public Guid CorrectionId { get; private set; }
    public Guid OutcomeId { get; private set; }
    public int PayoutAtoms { get; private set; }
    internal static ResolutionCorrectionPayout Create(Guid correctionId, Guid outcomeId, int payoutAtoms) =>
        new(correctionId, outcomeId, payoutAtoms);
}

public sealed class ResolutionCompensationPayment
{
    private ResolutionCompensationPayment() { }
    private ResolutionCompensationPayment(
        Guid correctionId,
        Guid accountId,
        long targetEntitlementAtoms,
        long alreadyCreditedAtoms,
        long paidAtoms,
        DateTimeOffset now)
    {
        if (targetEntitlementAtoms < 0 || alreadyCreditedAtoms < 0 || paidAtoms <= 0 ||
            paidAtoms != Math.Max(0, targetEntitlementAtoms - alreadyCreditedAtoms))
            throw new DomainException("Invalid correction compensation payment.");
        Id = Guid.NewGuid();
        CorrectionId = correctionId;
        AccountId = accountId;
        TargetEntitlementAtoms = targetEntitlementAtoms;
        AlreadyCreditedAtoms = alreadyCreditedAtoms;
        PaidAtoms = paidAtoms;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid CorrectionId { get; private set; }
    public Guid AccountId { get; private set; }
    public long TargetEntitlementAtoms { get; private set; }
    public long AlreadyCreditedAtoms { get; private set; }
    public long PaidAtoms { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static ResolutionCompensationPayment Create(
        Guid correctionId,
        Guid accountId,
        long targetEntitlementAtoms,
        long alreadyCreditedAtoms,
        DateTimeOffset now) =>
        new(correctionId, accountId, targetEntitlementAtoms, alreadyCreditedAtoms,
            Math.Max(0, targetEntitlementAtoms - alreadyCreditedAtoms), now);
}
