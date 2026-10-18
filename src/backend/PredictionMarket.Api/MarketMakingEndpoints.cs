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
        return endpoints;
    }
}
