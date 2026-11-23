using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Api;

public static class MarketMakingEndpoints
{
    public static IEndpointRouteBuilder MapMarketMakingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/admin/market-making").RequireAuthorization(AuthPolicies.Admin).RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarketMaking).WithTags("Market Making");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (DomainException error)
            { return Results.Json(new { error = error.Message.Split(';')[0].Trim(), detail = error.Message }, statusCode: 409); }
            catch (DbUpdateConcurrencyException)
            { return Results.Conflict(new { error = "mm_settings_revision_conflict" }); }
        });
        group.MapGet("", async (ClaimsPrincipal principal, IMarketMakingControlService service, CancellationToken ct) =>
            Results.Ok(await service.GetAsync(principal.GetUserId(), ct)));
        group.MapPut("", async (MarketMakingSettingsRequest request, ClaimsPrincipal principal,
            IMarketMakingControlService service, CancellationToken ct) => Results.Ok(await service.SaveAsync(principal.GetUserId(), request, ct)))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        var automatic = endpoints.MapGroup("/api/admin/automatic-market-making")
            .RequireAuthorization(AuthPolicies.Admin)
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarketMaking)
            .WithTags("Market Making");
        automatic.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (DomainException error) { return Results.Conflict(new { error = error.Message }); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "automatic_settings_revision_conflict" }); }
        });
        automatic.MapGet("", async (ClaimsPrincipal principal, IAutomaticTradingControlService service, CancellationToken ct) =>
            Results.Ok(await service.GetAsync(principal.GetUserId(), ct)));
        automatic.MapPut("", async (AutomaticTradingSettingsRequest request, ClaimsPrincipal principal,
            IAutomaticTradingControlService service, CancellationToken ct) => Results.Ok(await service.SaveAsync(principal.GetUserId(), request, ct)))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        automatic.MapPost("/loss-stops/reset", async (AutomaticLossStopResetRequest request, ClaimsPrincipal principal,
            IAutomaticTradingControlService service, CancellationToken ct) => Results.Ok(await service.ResetLossStopAsync(principal.GetUserId(), request, ct)))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        automatic.MapPost("/markets/{marketId:guid}/fund", async (Guid marketId, AutomaticTradingFundingRequest request,
            ClaimsPrincipal principal, IAutomaticTradingControlService service, CancellationToken ct) =>
            Results.Ok(await service.FundAsync(principal.GetUserId(), marketId, request, ct)))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        automatic.MapGet("/history", async (ClaimsPrincipal principal, IAutomaticTradingControlService service,
            Guid? marketId, string? source, int? offset, int? limit, CancellationToken ct) =>
            Results.Ok(await service.HistoryAsync(principal.GetUserId(), marketId, source, offset ?? 0, limit ?? 50, ct)));
        return endpoints;
    }
}
