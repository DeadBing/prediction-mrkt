using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static partial class WhiteLabelEndpoints
{
    /// <summary>
    /// A white-label administrator reaches only its own white label by ID; any other identifier is 404, exactly like
    /// an unknown one, so a guessed ID confirms nothing. Platform administrators reach every white label.
    /// </summary>
    public static async ValueTask<object?> OwnWhiteLabelOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var id) ||
            !AdminScope.From(context.HttpContext.User).Covers(id))
            return Results.NotFound();
        return await next(context);
    }

    /// <summary>
    /// Publication status and the public host decide whether a white label exists for its clients and
    /// administrators. A brand administrator may edit branding through the same full-replacement request, but only the
    /// super admin may change status or host. A suspension immediately cancels the active orders of its clients.
    /// </summary>
    public static async ValueTask<object?> PublicationSuperAdminOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.Arguments.OfType<WhiteLabelUpdateRequest>().SingleOrDefault();
        var http = context.HttpContext;
        if (request is null || !Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id)) return await next(context);
        var db = http.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var current = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Status, x.Host }).SingleOrDefaultAsync(http.RequestAborted);
        if (current is null) return Results.NotFound();
        var scope = AdminScope.From(http.User);
        string? requestedHost;
        try { requestedHost = WhiteLabel.NormalizeHost(request.Host); }
        catch (DomainException) { requestedHost = request.Host; }
        if (!scope.IsSuperAdmin && (request.Status != current.Status || !string.Equals(requestedHost, current.Host, StringComparison.Ordinal)))
            return Results.Json(new { error = "whitelabel_publication_super_admin_only" }, statusCode: StatusCodes.Status403Forbidden);
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 } && request.Status == WhiteLabelStatus.Suspended && current.Status != WhiteLabelStatus.Suspended)
            await CancelOrdersBestEffortAsync(http);
        return result;
    }

    public static async ValueTask<object?> CancelOrdersAfterDeactivation(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 }) await CancelOrdersBestEffortAsync(context.HttpContext);
        return result;
    }

    /// <summary>
    /// Cancels the active orders of deactivated white labels right after the change commits. The background service
    /// repeats the same idempotent pass every minute, so a failure here only delays the cancellation.
    /// </summary>
    private static async Task CancelOrdersBestEffortAsync(HttpContext http)
    {
        try
        {
            var db = http.RequestServices.GetRequiredService<PredictionMarketDbContext>();
            db.ChangeTracker.Clear();
            await WhiteLabelDeactivationService.CancelOrdersOfDeactivatedAsync(db,
                http.RequestServices.GetRequiredService<IOrderCommandService>(), http.RequestAborted);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILogger<WhiteLabelDeactivationService>>()
                .LogWarning(error, "Immediate order cancellation after a white-label deactivation will be retried in the background");
        }
    }
}

/// <summary>
/// Trading Settings of one white label (ADR 0004): which categories and events of the shared catalog its site shows.
/// The platform allows; the white label enables within what is allowed. Hiding is presentation only.
/// </summary>
public static class WhiteLabelCatalogAccessEndpoints
{
    internal const int MaximumEvents = 500;

    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/whitelabels/{id:guid}/catalog-access", GetAsync)
            .RequirePermission(AdminPermissions.MarketsRead).AddEndpointFilter(WhiteLabelEndpoints.OwnWhiteLabelOnly);
        admin.MapPut("/whitelabels/{id:guid}/catalog-access/categories/{categoryId:guid}", SetCategoryAsync)
            .AddEndpointFilter(WhiteLabelEndpoints.OwnWhiteLabelOnly).RequireAntiforgery();
        admin.MapPut("/whitelabels/{id:guid}/catalog-access/events/{eventId:guid}", SetEventAsync)
            .AddEndpointFilter(WhiteLabelEndpoints.OwnWhiteLabelOnly).RequireAntiforgery();
        admin.MapPut("/whitelabels/{id:guid}/markets-enabled", SetMarketsEnabledAsync)
            .RequirePermission(AdminPermissions.PlatformWhiteLabels).RequireAntiforgery();
    }

    private static async Task<IResult> GetAsync(Guid id, string? q, ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var whiteLabel = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Name, x.MarketsEnabled }).SingleOrDefaultAsync(ct);
        if (whiteLabel is null && id != WhiteLabel.PlatformId) return Results.NotFound();
        var scope = AdminScope.From(principal);
        var categoryAccess = await db.WhiteLabelCategoryAccess.AsNoTracking().Where(x => x.WhiteLabelId == id).ToDictionaryAsync(x => x.CategoryId, ct);
        var eventAccess = await db.WhiteLabelEventAccess.AsNoTracking().Where(x => x.WhiteLabelId == id).ToDictionaryAsync(x => x.EventId, ct);
        var categories = await db.Categories.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Title)
            .Select(x => new { x.Id, x.Slug, x.Title, x.IsActive }).ToListAsync(ct);
        var discoverable = new[]
        {
            MarketStatus.Scheduled, MarketStatus.Open, MarketStatus.Suspended, MarketStatus.Closing, MarketStatus.Closed,
            MarketStatus.Resolving, MarketStatus.Settling
        };
        var events = db.Events.AsNoTracking()
            .Where(x => db.Markets.Any(m => m.EventId == x.Id && discoverable.Contains(m.Status)) || eventAccess.Keys.Contains(x.Id));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            events = events.Where(x => x.Title.ToLower().Contains(term));
        }
        var eventRows = await events.OrderByDescending(x => x.CreatedAt).Take(MaximumEvents)
            .Select(x => new
            {
                x.Id, x.CategoryId, x.Title, x.StartsAt, x.CreatedAt,
                OpenMarkets = db.Markets.Count(m => m.EventId == x.Id && m.Status == MarketStatus.Open)
            }).ToListAsync(ct);
        return Results.Ok(new
        {
            WhiteLabelId = id,
            WhiteLabelName = whiteLabel?.Name ?? WhiteLabel.PlatformName,
            MarketsEnabled = whiteLabel?.MarketsEnabled ?? true,
            CanManagePlatform = scope.Has(AdminPermissions.PlatformWhiteLabels),
            CanManageTenant = scope.Has(AdminPermissions.MarketVisibilityManage),
            Categories = categories.Select(x => new
            {
                x.Id, x.Slug, x.Title, x.IsActive,
                AllowedByPlatform = categoryAccess.GetValueOrDefault(x.Id)?.AllowedByPlatform ?? true,
                EnabledByTenant = categoryAccess.GetValueOrDefault(x.Id)?.EnabledByTenant ?? true
            }),
            Events = eventRows.Select(x => new
            {
                x.Id, x.CategoryId, x.Title, x.StartsAt, x.CreatedAt, x.OpenMarkets,
                AllowedByPlatform = eventAccess.GetValueOrDefault(x.Id)?.AllowedByPlatform ?? true,
                EnabledByTenant = eventAccess.GetValueOrDefault(x.Id)?.EnabledByTenant ?? true
            })
        });
    }

    private static async Task<IResult> SetCategoryAsync(Guid id, Guid categoryId, CatalogAccessRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Authorize(principal, request) is { } refused) return refused;
        if (!await WhiteLabelExistsAsync(db, id, ct) || !await db.Categories.AnyAsync(x => x.Id == categoryId, ct)) return Results.NotFound();
        var now = clock.GetUtcNow();
        var row = await db.WhiteLabelCategoryAccess.SingleOrDefaultAsync(x => x.WhiteLabelId == id && x.CategoryId == categoryId, ct);
        if (row is null) { row = WhiteLabelCategoryAccess.Create(id, categoryId, now); db.WhiteLabelCategoryAccess.Add(row); }
        var before = JsonSerializer.Serialize(new { row.AllowedByPlatform, row.EnabledByTenant });
        Apply(row, request, now);
        db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(AdminScope.From(principal).AdminId, id, $"category:{categoryId}", before,
            JsonSerializer.Serialize(new { row.AllowedByPlatform, row.EnabledByTenant }), now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { CategoryId = categoryId, row.AllowedByPlatform, row.EnabledByTenant });
    }

    private static async Task<IResult> SetEventAsync(Guid id, Guid eventId, CatalogAccessRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Authorize(principal, request) is { } refused) return refused;
        if (!await WhiteLabelExistsAsync(db, id, ct) || !await db.Events.AnyAsync(x => x.Id == eventId, ct)) return Results.NotFound();
        var now = clock.GetUtcNow();
        var row = await db.WhiteLabelEventAccess.SingleOrDefaultAsync(x => x.WhiteLabelId == id && x.EventId == eventId, ct);
        if (row is null) { row = WhiteLabelEventAccess.Create(id, eventId, now); db.WhiteLabelEventAccess.Add(row); }
        var before = JsonSerializer.Serialize(new { row.AllowedByPlatform, row.EnabledByTenant });
        Apply(row, request, now);
        db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(AdminScope.From(principal).AdminId, id, $"event:{eventId}", before,
            JsonSerializer.Serialize(new { row.AllowedByPlatform, row.EnabledByTenant }), now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { EventId = eventId, row.AllowedByPlatform, row.EnabledByTenant });
    }

    private static async Task<IResult> SetMarketsEnabledAsync(Guid id, MarketsEnabledRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var whiteLabel = await db.WhiteLabels.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (whiteLabel is null) return Results.NotFound();
        var now = clock.GetUtcNow();
        var before = whiteLabel.MarketsEnabled;
        whiteLabel.SetMarketsEnabled(request.Enabled, now);
        db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(AdminScope.From(principal).AdminId, id, "markets-enabled",
            before ? "on" : "off", request.Enabled ? "on" : "off", now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { whiteLabel.Id, whiteLabel.MarketsEnabled });
    }

    /// <summary>The platform switch needs the platform permission and the tenant switch the white label's own.</summary>
    private static IResult? Authorize(ClaimsPrincipal principal, CatalogAccessRequest request)
    {
        var scope = AdminScope.From(principal);
        if (request.AllowedByPlatform is null && request.EnabledByTenant is null)
            return Results.BadRequest(new { error = "catalog_access_change_required" });
        if (request.AllowedByPlatform is not null && !scope.Has(AdminPermissions.PlatformWhiteLabels))
            return Results.Json(new { error = "catalog_access_platform_only" }, statusCode: StatusCodes.Status403Forbidden);
        if (request.EnabledByTenant is not null && !scope.Has(AdminPermissions.MarketVisibilityManage))
            return Results.Json(new { error = "catalog_access_forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    private static void Apply(WhiteLabelCatalogAccess row, CatalogAccessRequest request, DateTimeOffset now)
    {
        if (request.AllowedByPlatform is { } allowed) row.SetAllowedByPlatform(allowed, now);
        if (request.EnabledByTenant is { } enabled) row.SetEnabledByTenant(enabled, now);
    }

    private static async Task<bool> WhiteLabelExistsAsync(PredictionMarketDbContext db, Guid id, CancellationToken ct) =>
        await db.WhiteLabels.AnyAsync(x => x.Id == id, ct);
}

public sealed record CatalogAccessRequest(bool? AllowedByPlatform, bool? EnabledByTenant);
public sealed record MarketsEnabledRequest(bool Enabled);
