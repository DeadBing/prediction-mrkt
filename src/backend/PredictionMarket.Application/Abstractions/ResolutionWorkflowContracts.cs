using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Application.Abstractions;

public sealed record DisputeEligibilityResult(
    Guid MarketId,
    Guid? ResolutionId,
    bool IsEligible,
    string? IneligibilityReason,
    DateTimeOffset? ChallengeEndsAt,
    long EligibleQuantityAtClose,
    long ExposureAtomsAtClose,
    long BondAtoms,
    long AvailableAtoms,
    Guid? ExistingDisputeId);

public sealed record SubmitMarketDisputeCommand(
    Guid UserId,
    Guid MarketId,
    Guid ResolutionId,
    Guid ClientRequestId,
    string Reason);

public sealed record DecideMarketDisputeCommand(
    Guid DisputeId,
    Guid AdminUserId,
    DisputeDecisionKind Decision,
    string Reason);

public sealed record MarketDisputeResult(
    Guid Id,
    Guid EventId,
    Guid MarketId,
    Guid ResolutionId,
    MarketDisputeStatus Status,
    long BondAtoms,
    DisputeBondStatus BondStatus,
    DateTimeOffset SubmittedAt,
    DateTimeOffset ChallengeEndsAt,
    Guid? ResolvedByResolutionId,
    DateTimeOffset? ResolvedAt);

public interface IDisputeWorkflowService
{
    Task<DisputeEligibilityResult> GetEligibilityAsync(Guid userId, Guid marketId, CancellationToken cancellationToken = default);
    Task<MarketDisputeResult> SubmitAsync(SubmitMarketDisputeCommand command, CancellationToken cancellationToken = default);
    Task<MarketDisputeResult> DecideAsync(DecideMarketDisputeCommand command, CancellationToken cancellationToken = default);
}
