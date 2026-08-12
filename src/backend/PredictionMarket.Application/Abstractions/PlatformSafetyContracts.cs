namespace PredictionMarket.Application.Abstractions;

public sealed record PlatformSafetyStatus(
    bool IsStopped,
    bool IsPersisted,
    string? StopReason,
    Guid? TriggerMarketId,
    DateTimeOffset? StoppedAt,
    Guid? RecoveredByUserId,
    string? RecoveryReason,
    DateTimeOffset? RecoveredAt,
    DateTimeOffset? UpdatedAt);

public sealed record PlatformSafetyReconciliationResult(
    int MarketsChecked,
    bool SafeStopActivated,
    IReadOnlyList<Guid> InvalidMarketIds,
    PlatformSafetyStatus Status);

public interface IPlatformSafetyService
{
    Task<PlatformSafetyStatus> GetAsync(CancellationToken cancellationToken = default);
    Task<PlatformSafetyReconciliationResult> ReconcileAndStopAsync(
        CancellationToken cancellationToken = default);
    Task<PlatformSafetyStatus> RecoverAsync(
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default);
}
