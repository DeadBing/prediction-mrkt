using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class ResolutionCorrectionEndpoints
{
    public static IEndpointRouteBuilder MapResolutionCorrectionEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin")
            .WithTags("Admin operations")
            .RequireAuthorization(AuthPolicies.Admin).RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarkets);
        admin.MapGet("/resolution-incidents", GetIncidentsAsync)
            .WithName("GetResolutionIncidents");
        admin.MapGet("/resolution-corrections", GetCorrectionsAsync)
            .WithName("GetResolutionCorrections");
        admin.MapPost("/markets/{id:guid}/resolution-corrections/preview", ProposeAsync)
            .WithName("ProposeResolutionCorrection")
            .RequireAntiforgery();
        admin.MapPost("/resolution-corrections/{id:guid}/confirm", ConfirmAsync)
            .WithName("ConfirmResolutionCorrection")
            .RequireAntiforgery();
        admin.MapPost("/resolution-corrections/{id:guid}/reject", RejectAsync)
            .WithName("RejectResolutionCorrection")
            .RequireAntiforgery();
        return endpoints;
    }

    private static async Task<IResult> GetIncidentsAsync(
        string? status,
        int? take,
        [FromServices] PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var parsed = ParseStatus<ResolutionIncidentStatus>(status);
        if (!parsed.IsValid)
            return Results.BadRequest(new { error = "invalid_resolution_incident_status" });
        var query = db.Set<ResolutionIncident>().AsNoTracking();
        query = parsed.Value.HasValue
            ? query.Where(x => x.Status == parsed.Value.Value)
            : query.Where(x => x.Status == ResolutionIncidentStatus.Open);
        return Results.Ok(await query
            .OrderByDescending(x => x.OpenedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take ?? 100, 1, 100))
            .Select(x => new
            {
                x.Id,
                x.MarketId,
                x.BaselineResolutionId,
                x.Trigger,
                x.TriggerDisputeId,
                x.ObservedReferenceCandleId,
                x.Summary,
                x.Status,
                x.OpenedByUserId,
                x.OpenedAt,
                x.ResolvedByResolutionId,
                x.ResolvedAt
            })
            .ToListAsync(cancellationToken));
    }

    private static async Task<IResult> GetCorrectionsAsync(
        string? status,
        int? take,
        [FromServices] PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var parsed = ParseStatus<ResolutionCorrectionStatus>(status);
        if (!parsed.IsValid)
            return Results.BadRequest(new { error = "invalid_resolution_correction_status" });
        var query = db.Set<ResolutionCorrection>().AsNoTracking();
        if (parsed.Value.HasValue) query = query.Where(x => x.Status == parsed.Value.Value);
        return Results.Ok(await query
            .OrderByDescending(x => x.ProposedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take ?? 100, 1, 100))
            .Select(x => new
            {
                x.Id,
                x.MarketId,
                x.BaselineResolutionId,
                x.SupersedesCorrectionId,
                x.IncidentId,
                x.RevisionNumber,
                x.Kind,
                x.Method,
                x.WinningOutcomeId,
                x.Status,
                x.ProposedByUserId,
                x.ConfirmedByUserId,
                x.RejectedByUserId,
                Reason = FootballEvidenceRedaction.Text(x.Reason),
                EvidenceJson = FootballEvidenceRedaction.Json(x.EvidenceJson),
                SourceUrl = FootballEvidenceRedaction.Text(x.SourceUrl),
                x.ProposedAt,
                x.ConfirmedAt,
                x.RejectedAt,
                x.AppliedAt,
                x.CompensationAtoms,
                x.CompensatedAt,
                Payouts = x.Payouts.OrderBy(payout => payout.OutcomeId)
                    .Select(payout => new { payout.OutcomeId, payout.PayoutAtoms })
                    .ToArray()
            })
            .ToListAsync(cancellationToken));
    }

    private static Task<IResult> ProposeAsync(
        Guid id,
        ResolutionCorrectionPreviewRequest request,
        ClaimsPrincipal principal,
        IResolutionCorrectionService corrections,
        CancellationToken cancellationToken) => ExecuteAsync(() =>
            corrections.ProposeAsync(new ProposeResolutionCorrectionCommand(
                id,
                request.IncidentId,
                principal.GetUserId(),
                request.WinningOutcomeId,
                request.Void,
                request.Reason,
                request.EvidenceJson,
                request.SourceUrl), cancellationToken));

    private static Task<IResult> ConfirmAsync(
        Guid id,
        ClaimsPrincipal principal,
        IResolutionCorrectionService corrections,
        CancellationToken cancellationToken) => ExecuteAsync(() =>
            corrections.ConfirmAsync(id, principal.GetUserId(), cancellationToken));

    private static Task<IResult> RejectAsync(
        Guid id,
        ClaimsPrincipal principal,
        IResolutionCorrectionService corrections,
        CancellationToken cancellationToken) => ExecuteAsync(() =>
            corrections.RejectAsync(id, principal.GetUserId(), cancellationToken));

    private static async Task<IResult> ExecuteAsync(
        Func<Task<ResolutionCorrectionResult>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (DomainException exception)
        {
            var (code, status) = ErrorContractFor(exception.Message);
            var detail = code == "football_match_group_correction_required" ? AdminEndpoints.FootballGroupProtocolGuidance : exception.Message;
            return Results.Json(new { error = code, detail }, statusCode: status);
        }
    }

    internal static (string Code, int Status) ErrorContractFor(string message) => message switch
    {
        "Market was not found." => ("market_not_found", StatusCodes.Status404NotFound),
        "Resolution incident was not found." => ("resolution_incident_not_found", StatusCodes.Status404NotFound),
        "Resolution correction was not found." => ("resolution_correction_not_found", StatusCodes.Status404NotFound),

        "A different administrator must confirm the correction." =>
            ("second_admin_required", StatusCodes.Status409Conflict),
        "The market already has a proposed resolution correction." =>
            ("resolution_correction_already_proposed", StatusCodes.Status409Conflict),
        "Resolution incident is not open for this market baseline." or
        "Resolution incident is not open for this correction." =>
            ("resolution_incident_not_open", StatusCodes.Status409Conflict),
        "Only a proposed resolution correction can be confirmed." or
        "Only a proposed correction can be confirmed." or
        "Only a proposed correction can be rejected." =>
            ("resolution_correction_not_proposed", StatusCodes.Status409Conflict),
        "Market is not in a correctable resolution state." or
        "A confirmed baseline resolution is required." or
        "Confirmed baseline resolution was not found." =>
            ("resolution_correction_conflict", StatusCodes.Status409Conflict),
        "An economic-release market is corrected only as a whole group of three variants." =>
            ("economic_release_group_correction_required", StatusCodes.Status409Conflict),
        "A football-match market is corrected only as a whole group of three variants." =>
            ("football_match_group_correction_required", StatusCodes.Status409Conflict),

        "Exactly one Treasury wallet is required for resolution compensation." =>
            ("resolution_treasury_configuration_invalid", StatusCodes.Status503ServiceUnavailable),
        "Treasury balance is insufficient for resolution compensation." =>
            ("resolution_treasury_insufficient", StatusCodes.Status503ServiceUnavailable),
        "A correction wallet was not found." or
        "A reserved dispute bond is inconsistent with its wallet." =>
            ("resolution_financial_state_unavailable", StatusCodes.Status503ServiceUnavailable),
        _ when message.StartsWith("Platform safe-stop is active:", StringComparison.Ordinal) =>
            ("platform_safe_stop_active", StatusCodes.Status503ServiceUnavailable),
        _ when message.StartsWith("Platform safety state is unavailable", StringComparison.Ordinal) =>
            ("platform_safety_unavailable", StatusCodes.Status503ServiceUnavailable),

        _ => ("invalid_resolution_correction", StatusCodes.Status400BadRequest)
    };

    private static ParsedStatus<T> ParseStatus<T>(string? value) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value)) return new ParsedStatus<T>(true, null);
        return Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? new ParsedStatus<T>(true, parsed)
            : new ParsedStatus<T>(false, null);
    }
}

internal readonly record struct ParsedStatus<T>(bool IsValid, T? Value) where T : struct, Enum;

public sealed record ResolutionCorrectionPreviewRequest(
    Guid? IncidentId,
    Guid? WinningOutcomeId,
    bool Void,
    string Reason,
    string EvidenceJson,
    string? SourceUrl);
