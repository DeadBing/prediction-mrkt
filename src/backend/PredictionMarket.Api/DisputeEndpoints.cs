using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Api;

public static class DisputeEndpoints
{
    public static IEndpointRouteBuilder MapDisputeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var markets = endpoints.MapGroup("/api/markets").WithTags("Disputes");
        markets.MapGet("/{id:guid}/dispute-eligibility", GetEligibilityAsync)
            .WithName("GetDisputeEligibility")
            .RequireAuthorization(AuthPolicies.User);
        markets.MapPost("/{id:guid}/disputes", SubmitAsync)
            .WithName("SubmitMarketDispute")
            .RequireAuthorization(AuthPolicies.User)
            .RequireAntiforgery()
            .RequireRateLimiting(AuthPolicies.OrderRateLimit);

        endpoints.MapGet("/api/account/disputes", GetAccountDisputesAsync)
            .WithName("GetAccountDisputes")
            .WithTags("Account")
            .RequireAuthorization(AuthPolicies.User);

        endpoints.MapGet("/api/admin/disputes", GetAdminDisputesAsync)
            .WithName("GetAdminDisputes")
            .WithTags("Admin operations")
            .RequireAuthorization(AuthPolicies.Admin)
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.MarketsRead);
        // Dispute decisions change a shared market's resolution: a platform operation (ADR 0004).
        var admin = endpoints.MapGroup("/api/admin/disputes")
            .WithTags("Admin operations")
            .RequireAuthorization(AuthPolicies.Admin)
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarkets);
        admin.MapPost("/{id:guid}/accept", AcceptAsync)
            .WithName("AcceptMarketDispute")
            .RequireAntiforgery();
        admin.MapPost("/{id:guid}/reject", RejectAsync)
            .WithName("RejectMarketDispute")
            .RequireAntiforgery();
        return endpoints;
    }

    private static async Task<IResult> GetEligibilityAsync(
        Guid id,
        ClaimsPrincipal principal,
        IDisputeWorkflowService workflow,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await workflow.GetEligibilityAsync(
                principal.GetUserId(), id, cancellationToken));
        }
        catch (DisputeWorkflowException exception)
        {
            return ToErrorResult(exception);
        }
    }

    private static async Task<IResult> SubmitAsync(
        Guid id,
        SubmitDisputeRequest request,
        ClaimsPrincipal principal,
        IDisputeWorkflowService workflow,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await workflow.SubmitAsync(new SubmitMarketDisputeCommand(
                principal.GetUserId(),
                id,
                request.ResolutionId,
                request.ClientRequestId,
                request.Reason), cancellationToken));
        }
        catch (DisputeWorkflowException exception)
        {
            return ToErrorResult(exception);
        }
    }

    private static async Task<IResult> GetAccountDisputesAsync(
        int? take,
        ClaimsPrincipal principal,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var userId = principal.GetUserId();
        var limit = Math.Clamp(take ?? 50, 1, 100);
        var disputes = await db.Set<MarketDispute>().AsNoTracking()
            .Where(x => x.SubmittedByUserId == userId)
            .OrderByDescending(x => x.SubmittedAt)
            .ThenByDescending(x => x.Id)
            .Take(limit)
            .Select(x => new
            {
                x.Id,
                x.EventId,
                x.MarketId,
                x.ResolutionId,
                x.Status,
                x.Reason,
                x.BondAtoms,
                x.BondStatus,
                x.EligibleQuantityAtClose,
                x.ExposureAtomsAtClose,
                x.SubmittedAt,
                x.ChallengeEndsAt,
                IncidentId = db.Set<ResolutionIncident>()
                    .Where(incident => incident.TriggerDisputeId == x.Id)
                    .Select(incident => (Guid?)incident.Id)
                    .SingleOrDefault(),
                Decision = x.Decision == null ? null : new
                {
                    x.Decision.Kind,
                    x.Decision.Reason,
                    x.Decision.CreatedAt
                },
                x.ResolvedByResolutionId,
                x.ResolvedAt
            })
            .ToListAsync(cancellationToken);
        return Results.Ok(disputes);
    }

    private static async Task<IResult> GetAdminDisputesAsync(
        string? status,
        int? take,
        Guid? whiteLabelId,
        ClaimsPrincipal principal,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        MarketDisputeStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<MarketDisputeStatus>(status, true, out var value) ||
                !Enum.IsDefined(value))
                return Results.BadRequest(new
                {
                    error = "invalid_dispute_status",
                    detail = "The dispute status filter is invalid."
                });
            parsedStatus = value;
        }

        var limit = Math.Clamp(take ?? 50, 1, 100);
        var query = db.Set<MarketDispute>().AsNoTracking();
        if (parsedStatus.HasValue) query = query.Where(x => x.Status == parsedStatus.Value);
        // A white-label administrator sees the disputes its own clients submitted.
        if (AdminScope.From(principal).ClientFilter(whiteLabelId) is { } scope)
            query = query.Where(x => db.Users.Any(user => user.Id == x.SubmittedByUserId && user.WhiteLabelId == scope));
        var disputes = await query
            .OrderByDescending(x => x.SubmittedAt)
            .ThenByDescending(x => x.Id)
            .Take(limit)
            .Select(x => new
            {
                x.Id,
                x.EventId,
                x.MarketId,
                x.ResolutionId,
                x.SubmittedByUserId,
                x.AccountId,
                x.ClientRequestId,
                x.Status,
                x.Reason,
                x.BondAtoms,
                x.BondStatus,
                x.EligibleQuantityAtClose,
                x.ExposureAtomsAtClose,
                x.EligibilitySnapshotJson,
                x.SubmittedAt,
                x.ChallengeEndsAt,
                IncidentId = db.Set<ResolutionIncident>()
                    .Where(incident => incident.TriggerDisputeId == x.Id)
                    .Select(incident => (Guid?)incident.Id)
                    .SingleOrDefault(),
                Decision = x.Decision == null ? null : new
                {
                    x.Decision.Kind,
                    x.Decision.AdminUserId,
                    x.Decision.Reason,
                    x.Decision.CreatedAt
                },
                x.ResolvedByResolutionId,
                x.ResolvedAt
            })
            .ToListAsync(cancellationToken);
        return Results.Ok(disputes);
    }

    private static Task<IResult> AcceptAsync(
        Guid id,
        DecideDisputeRequest request,
        ClaimsPrincipal principal,
        IDisputeWorkflowService workflow,
        CancellationToken cancellationToken) =>
        DecideAsync(id, request, DisputeDecisionKind.Accept, principal, workflow, cancellationToken);

    private static Task<IResult> RejectAsync(
        Guid id,
        DecideDisputeRequest request,
        ClaimsPrincipal principal,
        IDisputeWorkflowService workflow,
        CancellationToken cancellationToken) =>
        DecideAsync(id, request, DisputeDecisionKind.Reject, principal, workflow, cancellationToken);

    private static async Task<IResult> DecideAsync(
        Guid id,
        DecideDisputeRequest request,
        DisputeDecisionKind decision,
        ClaimsPrincipal principal,
        IDisputeWorkflowService workflow,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await workflow.DecideAsync(new DecideMarketDisputeCommand(
                id,
                principal.GetUserId(),
                decision,
                request.Reason), cancellationToken));
        }
        catch (DisputeWorkflowException exception)
        {
            return ToErrorResult(exception);
        }
    }

    internal static IResult ToErrorResult(DisputeWorkflowException exception) =>
        Results.Json(new { error = exception.Code, detail = exception.Message },
            statusCode: StatusCodeFor(exception.Code));

    internal static int StatusCodeFor(string code) => code switch
    {
        DisputeWorkflowErrors.MarketNotFound or
        DisputeWorkflowErrors.UserNotFound or
        DisputeWorkflowErrors.WalletNotFound or
        DisputeWorkflowErrors.DisputeNotFound => StatusCodes.Status404NotFound,

        DisputeWorkflowErrors.UserBlocked or
        DisputeWorkflowErrors.AdminRequired => StatusCodes.Status403Forbidden,

        DisputeWorkflowErrors.MarketNotResolving or
        DisputeWorkflowErrors.MarketCloseSnapshotUnavailable or
        DisputeWorkflowErrors.ResolutionNotConfirmed or
        DisputeWorkflowErrors.ResolutionChanged or
        DisputeWorkflowErrors.ChallengeWindowClosed or
        DisputeWorkflowErrors.DisputeAlreadySubmitted or
        DisputeWorkflowErrors.ClientRequestConflict or
        DisputeWorkflowErrors.DisputeAlreadyDecided or
        DisputeWorkflowErrors.AdminDecisionConflict => StatusCodes.Status409Conflict,

        DisputeWorkflowErrors.PositivePositionRequired or
        DisputeWorkflowErrors.InsufficientBondBalance or
        DisputeWorkflowErrors.ExposureOverflow or
        DisputeWorkflowErrors.BondReserveInconsistent => StatusCodes.Status422UnprocessableEntity,

        "platform_safe_stop" or DisputeWorkflowErrors.TreasuryConfigurationInvalid => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest
    };
}

public sealed record SubmitDisputeRequest(Guid ResolutionId, Guid ClientRequestId, string Reason);
public sealed record DecideDisputeRequest(string Reason);
