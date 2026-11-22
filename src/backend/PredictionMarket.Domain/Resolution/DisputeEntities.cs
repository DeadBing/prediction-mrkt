using System.Text.Json;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Resolution;

public enum MarketDisputeStatus { PendingReview, Accepted, Rejected, Resolved }
public enum DisputeBondStatus { Reserved, Released, Forfeited, AwaitingDeposit }
public enum DisputeDecisionKind { Accept, Reject }
public enum ResolutionIncidentTrigger { AcceptedDispute, ProviderCorrection, Manual }
public enum ResolutionIncidentStatus { Open, Resolved }

public static class MarketDisputeBond
{
    public const long MinimumAtoms = 5L * MarketConstants.AtomsPerVusd;
    public const long MaximumAtoms = 100L * MarketConstants.AtomsPerVusd;

    public static long Calculate(long exposureAtoms)
    {
        if (exposureAtoms <= 0) throw new DomainException("Dispute exposure must be positive.");
        var onePercent = exposureAtoms / 100 + (exposureAtoms % 100 == 0 ? 0 : 1);
        return Math.Clamp(onePercent, MinimumAtoms, MaximumAtoms);
    }
}

public sealed class MarketDispute
{
    public const int MaximumReasonLength = 2_000;
    public const int MaximumEligibilitySnapshotLength = 20_000;

    private MarketDispute() { }

    private MarketDispute(
        Guid eventId,
        Guid marketId,
        Guid resolutionId,
        Guid submittedByUserId,
        Guid accountId,
        Guid clientRequestId,
        string reason,
        long eligibleQuantityAtClose,
        long exposureAtomsAtClose,
        string eligibilitySnapshotJson,
        DateTimeOffset submittedAt,
        DateTimeOffset challengeEndsAt)
    {
        RequireId(eventId, "Event");
        RequireId(marketId, "Market");
        RequireId(resolutionId, "Resolution");
        RequireId(submittedByUserId, "Submitting user");
        RequireId(accountId, "Account");
        RequireId(clientRequestId, "Client request");
        if (eligibleQuantityAtClose <= 0) throw new DomainException("A positive position at market close is required to dispute a resolution.");
        if (submittedAt >= challengeEndsAt) throw new DomainException("The resolution challenge deadline has passed.");

        Id = Guid.NewGuid();
        EventId = eventId;
        MarketId = marketId;
        ResolutionId = resolutionId;
        SubmittedByUserId = submittedByUserId;
        AccountId = accountId;
        ClientRequestId = clientRequestId;
        Reason = NormalizeReason(reason, MaximumReasonLength, "Dispute reason");
        EligibleQuantityAtClose = eligibleQuantityAtClose;
        ExposureAtomsAtClose = exposureAtomsAtClose;
        EligibilitySnapshotJson = NormalizeSnapshot(eligibilitySnapshotJson);
        SubmittedAt = submittedAt;
        ChallengeEndsAt = challengeEndsAt;
        BondAtoms = MarketDisputeBond.Calculate(exposureAtomsAtClose);
        BondStatus = DisputeBondStatus.Reserved;
        Status = MarketDisputeStatus.PendingReview;
    }

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid ResolutionId { get; private set; }
    public Guid SubmittedByUserId { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid ClientRequestId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public MarketDisputeStatus Status { get; private set; }
    public long BondAtoms { get; private set; }
    public DisputeBondStatus BondStatus { get; private set; }
    public long EligibleQuantityAtClose { get; private set; }
    public long ExposureAtomsAtClose { get; private set; }
    public string EligibilitySnapshotJson { get; private set; } = "{}";
    public DateTimeOffset SubmittedAt { get; private set; }
    public DateTimeOffset ChallengeEndsAt { get; private set; }
    public Guid? ResolvedByResolutionId { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public DisputeDecision? Decision { get; private set; }

    public static MarketDispute Submit(
        Guid eventId,
        Guid marketId,
        Guid resolutionId,
        Guid submittedByUserId,
        Guid accountId,
        Guid clientRequestId,
        string reason,
        long eligibleQuantityAtClose,
        long exposureAtomsAtClose,
        string eligibilitySnapshotJson,
        DateTimeOffset submittedAt,
        DateTimeOffset challengeEndsAt) =>
        new(eventId, marketId, resolutionId, submittedByUserId, accountId, clientRequestId, reason,
            eligibleQuantityAtClose, exposureAtomsAtClose, eligibilitySnapshotJson, submittedAt, challengeEndsAt);

    public void DeferBond()
    {
        if (Status != MarketDisputeStatus.PendingReview || BondStatus != DisputeBondStatus.Reserved)
            throw new DomainException("Only a newly submitted dispute can defer its bond.");
        BondStatus = DisputeBondStatus.AwaitingDeposit;
    }

    public void ConfirmDeferredBond()
    {
        if (Status != MarketDisputeStatus.PendingReview || BondStatus != DisputeBondStatus.AwaitingDeposit)
            throw new DomainException("The dispute has no deferred bond.");
        BondStatus = DisputeBondStatus.Reserved;
    }

    public DisputeDecision Accept(Guid adminUserId, string reason, DateTimeOffset now) =>
        Decide(DisputeDecisionKind.Accept, adminUserId, reason, now);

    public DisputeDecision Reject(Guid adminUserId, string reason, DateTimeOffset now) =>
        Decide(DisputeDecisionKind.Reject, adminUserId, reason, now);

    public void Resolve(Guid resolutionRevisionId, DateTimeOffset now)
    {
        if (Status is not (MarketDisputeStatus.PendingReview or MarketDisputeStatus.Accepted))
            throw new DomainException("Only a pending or accepted dispute can be resolved.");
        RequireId(resolutionRevisionId, "Resolving resolution revision");
        if (resolutionRevisionId == ResolutionId) throw new DomainException("A dispute must be resolved by a new resolution revision.");
        if (now < SubmittedAt) throw new DomainException("Dispute resolution time cannot precede submission.");
        Status = MarketDisputeStatus.Resolved;
        BondStatus = DisputeBondStatus.Released;
        ResolvedByResolutionId = resolutionRevisionId;
        ResolvedAt = now;
    }

    private DisputeDecision Decide(DisputeDecisionKind kind, Guid adminUserId, string reason, DateTimeOffset now)
    {
        if (Status != MarketDisputeStatus.PendingReview || Decision is not null)
            throw new DomainException("Only a pending dispute can be decided.");
        RequireId(adminUserId, "Deciding administrator");
        if (now < SubmittedAt) throw new DomainException("Dispute decision time cannot precede submission.");

        Decision = DisputeDecision.Create(Id, kind, adminUserId, reason, now);
        if (kind == DisputeDecisionKind.Accept)
        {
            Status = MarketDisputeStatus.Accepted;
            BondStatus = DisputeBondStatus.Released;
        }
        else
        {
            Status = MarketDisputeStatus.Rejected;
            BondStatus = DisputeBondStatus.Forfeited;
        }
        return Decision;
    }

    internal static string NormalizeReason(string value, int maximumLength, string label)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 5 || normalized.Length > maximumLength || normalized.Count(char.IsLetterOrDigit) < 3)
            throw new DomainException($"{label} must be meaningful and contain between 5 and {maximumLength} characters.");
        return normalized;
    }

    private static string NormalizeSnapshot(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0 || normalized.Length > MaximumEligibilitySnapshotLength)
            throw new DomainException("Dispute eligibility snapshot is invalid.");
        try
        {
            using var document = JsonDocument.Parse(normalized, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new DomainException("Dispute eligibility snapshot must be a JSON object.");
        }
        catch (JsonException)
        {
            throw new DomainException("Dispute eligibility snapshot must be valid JSON.");
        }
        return normalized;
    }

    internal static void RequireId(Guid value, string label)
    {
        if (value == Guid.Empty) throw new DomainException($"{label} identifier is required.");
    }
}

public sealed class DisputeDecision
{
    public const int MaximumReasonLength = 500;

    private DisputeDecision() { }

    private DisputeDecision(Guid disputeId, DisputeDecisionKind kind, Guid adminUserId, string reason, DateTimeOffset now)
    {
        MarketDispute.RequireId(disputeId, "Dispute");
        MarketDispute.RequireId(adminUserId, "Deciding administrator");
        Id = Guid.NewGuid();
        DisputeId = disputeId;
        Kind = kind;
        AdminUserId = adminUserId;
        Reason = MarketDispute.NormalizeReason(reason, MaximumReasonLength, "Dispute decision reason");
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid DisputeId { get; private set; }
    public DisputeDecisionKind Kind { get; private set; }
    public Guid AdminUserId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }

    internal static DisputeDecision Create(Guid disputeId, DisputeDecisionKind kind, Guid adminUserId, string reason, DateTimeOffset now) =>
        new(disputeId, kind, adminUserId, reason, now);
}

public sealed class ResolutionIncident
{
    public const int MaximumSummaryLength = 2_000;

    private ResolutionIncident() { }

    private ResolutionIncident(
        Guid marketId,
        Guid baselineResolutionId,
        ResolutionIncidentTrigger trigger,
        Guid? triggerDisputeId,
        Guid? observedReferenceCandleId,
        Guid? openedByUserId,
        string summary,
        DateTimeOffset now)
    {
        MarketDispute.RequireId(marketId, "Market");
        MarketDispute.RequireId(baselineResolutionId, "Baseline resolution");
        ValidateTrigger(trigger, triggerDisputeId, observedReferenceCandleId, openedByUserId);
        Id = Guid.NewGuid();
        MarketId = marketId;
        BaselineResolutionId = baselineResolutionId;
        Trigger = trigger;
        TriggerDisputeId = triggerDisputeId;
        ObservedReferenceCandleId = observedReferenceCandleId;
        OpenedByUserId = openedByUserId;
        Summary = MarketDispute.NormalizeReason(summary, MaximumSummaryLength, "Resolution incident summary");
        Status = ResolutionIncidentStatus.Open;
        OpenedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid BaselineResolutionId { get; private set; }
    public ResolutionIncidentTrigger Trigger { get; private set; }
    public Guid? TriggerDisputeId { get; private set; }
    public Guid? ObservedReferenceCandleId { get; private set; }
    public string Summary { get; private set; } = string.Empty;
    public ResolutionIncidentStatus Status { get; private set; }
    public Guid? OpenedByUserId { get; private set; }
    public DateTimeOffset OpenedAt { get; private set; }
    public Guid? ResolvedByResolutionId { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static ResolutionIncident OpenForAcceptedDispute(
        Guid marketId,
        Guid baselineResolutionId,
        Guid disputeId,
        Guid adminUserId,
        string summary,
        DateTimeOffset now) =>
        new(marketId, baselineResolutionId, ResolutionIncidentTrigger.AcceptedDispute, disputeId, null, adminUserId, summary, now);

    public static ResolutionIncident OpenForProviderCorrection(
        Guid marketId,
        Guid baselineResolutionId,
        Guid referenceCandleId,
        string summary,
        DateTimeOffset now) =>
        new(marketId, baselineResolutionId, ResolutionIncidentTrigger.ProviderCorrection, null, referenceCandleId, null, summary, now);

    public static ResolutionIncident OpenManually(
        Guid marketId,
        Guid baselineResolutionId,
        Guid adminUserId,
        string summary,
        DateTimeOffset now) =>
        new(marketId, baselineResolutionId, ResolutionIncidentTrigger.Manual, null, null, adminUserId, summary, now);

    public void Resolve(Guid resolutionRevisionId, DateTimeOffset now)
    {
        if (Status != ResolutionIncidentStatus.Open) throw new DomainException("Resolution incident is already resolved.");
        MarketDispute.RequireId(resolutionRevisionId, "Resolving resolution revision");
        if (resolutionRevisionId == BaselineResolutionId) throw new DomainException("An incident must be resolved by a new resolution revision.");
        if (now < OpenedAt) throw new DomainException("Incident resolution time cannot precede opening.");
        Status = ResolutionIncidentStatus.Resolved;
        ResolvedByResolutionId = resolutionRevisionId;
        ResolvedAt = now;
    }

    private static void ValidateTrigger(
        ResolutionIncidentTrigger trigger,
        Guid? triggerDisputeId,
        Guid? observedReferenceCandleId,
        Guid? openedByUserId)
    {
        var valid = trigger switch
        {
            ResolutionIncidentTrigger.AcceptedDispute => triggerDisputeId is { } disputeId && disputeId != Guid.Empty &&
                observedReferenceCandleId is null && openedByUserId is { } adminId && adminId != Guid.Empty,
            ResolutionIncidentTrigger.ProviderCorrection => triggerDisputeId is null &&
                observedReferenceCandleId is { } referenceId && referenceId != Guid.Empty && openedByUserId is null,
            ResolutionIncidentTrigger.Manual => triggerDisputeId is null && observedReferenceCandleId is null &&
                openedByUserId is { } manualAdminId && manualAdminId != Guid.Empty,
            _ => false
        };
        if (!valid) throw new DomainException("Resolution incident trigger data is invalid.");
    }
}
