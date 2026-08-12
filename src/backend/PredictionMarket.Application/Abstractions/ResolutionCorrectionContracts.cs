using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Application.Abstractions;

public sealed record ProposeResolutionCorrectionCommand(
    Guid MarketId,
    Guid? IncidentId,
    Guid ProposedByUserId,
    Guid? WinningOutcomeId,
    bool Void,
    string Reason,
    string EvidenceJson,
    string? SourceUrl);

public sealed record ResolutionCorrectionResult(
    Guid Id,
    Guid MarketId,
    int RevisionNumber,
    ResolutionCorrectionKind Kind,
    ResolutionCorrectionStatus Status,
    Guid? WinningOutcomeId,
    IReadOnlyList<ResolutionPayoutDto> Payouts,
    DateTimeOffset ProposedAt,
    DateTimeOffset? ConfirmedAt,
    long CompensationAtoms,
    DateTimeOffset? CompensatedAt);

public interface IResolutionCorrectionService
{
    Task<ResolutionCorrectionResult> ProposeAsync(
        ProposeResolutionCorrectionCommand command,
        CancellationToken cancellationToken = default);
    Task<ResolutionCorrectionResult> ConfirmAsync(
        Guid correctionId,
        Guid confirmingAdminId,
        CancellationToken cancellationToken = default);
    Task<ResolutionCorrectionResult> RejectAsync(
        Guid correctionId,
        Guid rejectingAdminId,
        CancellationToken cancellationToken = default);
}
