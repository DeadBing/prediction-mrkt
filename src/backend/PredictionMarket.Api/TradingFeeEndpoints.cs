using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Api;

public static class TradingFeeEndpoints
{
    public static IEndpointRouteBuilder MapTradingFeeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/admin/trading-fees")
            .RequireAuthorization(AuthPolicies.Admin).RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarketMaking).WithTags("Trading Fees");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (DomainException error)
            {
                var status = error.Message == "trading_fee_settings_revision_conflict" ? 409 : 400;
                return Results.Json(new { error = error.Message }, statusCode: status);
            }
            catch (DbUpdateConcurrencyException)
            { return Results.Conflict(new { error = "trading_fee_settings_revision_conflict" }); }
        });
        group.MapGet("", async (ClaimsPrincipal principal, ITradingFeeService service, CancellationToken ct) =>
        {
            var settings = await service.GetSettingsAsync(principal.GetUserId(), ct);
            var revenue = await service.GetRevenueAsync(ct);
            return Results.Ok(new { settings, revenue });
        });
        group.MapPut("", async (TradingFeeSettingsRequest request, ClaimsPrincipal principal,
            ITradingFeeService service, CancellationToken ct) =>
        {
            var settings = await service.UpdateSettingsAsync(principal.GetUserId(), request, ct);
            var revenue = await service.GetRevenueAsync(ct);
            return Results.Ok(new { settings, revenue });
        }).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        return endpoints;
    }
}
