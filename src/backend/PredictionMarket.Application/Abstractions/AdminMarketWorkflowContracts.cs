using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Application.Abstractions;

/// <summary>
/// Expected admin-workflow refusal. HTTP maps <see cref="StatusCode"/> and the payload fields; the application
/// layer does not depend on ASP.NET.
/// </summary>
public sealed record AdminWorkflowFailure(
    int StatusCode,
    string Error,
    string? Detail = null,
    DateTimeOffset? ExpectedResolutionAt = null);

public readonly struct AdminWorkflowResult<T>
{
    private AdminWorkflowResult(T? value, AdminWorkflowFailure? failure)
    {
        Value = value;
        Failure = failure;
    }

    public T? Value { get; }
    public AdminWorkflowFailure? Failure { get; }
    public bool IsSuccess => Failure is null;

    public static AdminWorkflowResult<T> Ok(T value) => new(value, null);
    public static AdminWorkflowResult<T> Fail(AdminWorkflowFailure failure) => new(default, failure);
}

public sealed record AdminMarketHaltResult(Guid Id, MarketStatus Status);

public sealed record AdminMarketCloseResult(
    Guid MarketId,
    MarketStatus Status,
    bool Changed,
    int OrdersExpired,
    DateTimeOffset? ExpectedResolutionAt);

public sealed record AdminResolutionPayoutResult(Guid Id, Guid ResolutionId, Guid OutcomeId, int PayoutAtoms);

public sealed record AdminResolutionPreviewResult(
    Guid Id,
    ResolutionStatus Status,
    IReadOnlyList<AdminResolutionPayoutResult> Payouts);

public sealed record AdminResolutionConfirmResult(
    Guid Id,
    ResolutionStatus ResolutionStatus,
    MarketStatus MarketStatus);

public sealed record ProposeManualResolutionCommand(
    Guid MarketId,
    Guid ProposingAdminId,
    Guid? WinningOutcomeId,
    bool Void,
    string EvidenceJson,
    string? SourceUrl,
    DateTimeOffset Now);

/// <summary>
/// Manual admin market commands that change lifecycle or resolution. Catalog CRUD stays at the HTTP adapter.
/// </summary>
public interface IAdminMarketWorkflowService
{
    Task<AdminWorkflowFailure?> GuardLifecycleAsync(
        Guid marketId,
        string action,
        CancellationToken cancellationToken = default);

    Task<AdminWorkflowResult<AdminMarketHaltResult>> HaltAsync(
        Guid marketId,
        string action,
        Guid actorId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<AdminWorkflowResult<AdminMarketCloseResult>> CloseAsync(
        Guid marketId,
        Guid actorId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<AdminWorkflowResult<AdminResolutionPreviewResult>> PreviewResolutionAsync(
        ProposeManualResolutionCommand command,
        CancellationToken cancellationToken = default);

    Task<AdminWorkflowResult<AdminResolutionConfirmResult>> ConfirmResolutionAsync(
        Guid resolutionId,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
