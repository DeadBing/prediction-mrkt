using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

/// <summary>
/// Administrators &amp; Permissions (ADR 0004). The super admin manages every white label's staff; a white-label
/// administrator with <c>admins.manage</c> manages the staff of their own white label only. Nobody grants a
/// permission they do not hold, assigns the Owner role except the super admin, or changes their own role or status.
/// </summary>
public static class AdministratorEndpoints
{
    public static IEndpointRouteBuilder MapAdministratorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin").WithTags("Administrators").RequireAuthorization(AuthPolicies.Admin);
        admin.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            { return Results.Conflict(new { error = "admin_duplicate" }); }
        });

        admin.MapGet("/permissions", () => Results.Ok(AdminPermissions.Catalog.Select(x => new
        {
            x.Key, x.Section, x.NameRu, x.NameEn, x.PlatformOnly
        }))).RequirePermission(AdminPermissions.AdminsRead);
        admin.MapGet("/white-label-options", WhiteLabelOptionsAsync).RequirePermission(AdminPermissions.AdminsRead);
        admin.MapGet("/white-label-selector", WhiteLabelSelectorAsync);
        admin.MapGet("/administrators", ListAsync).RequirePermission(AdminPermissions.AdminsRead);
        admin.MapPost("/administrators", CreateAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        admin.MapPut("/administrators/{id:guid}", UpdateAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        admin.MapPost("/administrators/{id:guid}/password", ResetPasswordAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        admin.MapGet("/roles", RolesAsync).RequirePermission(AdminPermissions.AdminsRead);
        admin.MapPost("/roles", CreateRoleAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        admin.MapPut("/roles/{id:guid}", UpdateRoleAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        admin.MapDelete("/roles/{id:guid}", DeleteRoleAsync).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();
        return endpoints;
    }

    private static IQueryable<WhiteLabel> ScopedWhiteLabels(ClaimsPrincipal principal, PredictionMarketDbContext db)
    {
        var scope = AdminScope.From(principal);
        var query = db.WhiteLabels.AsNoTracking();
        return scope.IsPlatform ? query : query.Where(x => x.Id == scope.WhiteLabelId);
    }

    private static async Task<IResult> WhiteLabelSelectorAsync(ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var rows = await ScopedWhiteLabels(principal, db).OrderByDescending(x => x.Id == WhiteLabel.PlatformId).ThenBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.Status, x.DisabledAt }).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new { x.Id, x.Name, IsPlatform = x.Id == WhiteLabel.PlatformId,
            Deactivated = WhiteLabel.IsDeactivatedState(x.Status, x.DisabledAt) }));
    }

    private static async Task<IResult> WhiteLabelOptionsAsync(ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var query = ScopedWhiteLabels(principal, db);
        var rows = await query.OrderBy(x => x.Name).Select(x => new
        {
            x.Id, x.Slug, x.Name, x.Status, x.DisabledAt, x.Host
        }).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.Id, x.Slug, x.Name, Status = x.Status.ToString(), x.DisabledAt, x.Host,
            IsPlatform = x.Id == WhiteLabel.PlatformId,
            Deactivated = WhiteLabel.IsDeactivatedState(x.Status, x.DisabledAt)
        }).OrderByDescending(x => x.IsPlatform).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase));
    }

    private static async Task<IResult> ListAsync(Guid? whiteLabelId, ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var filter = scope.ClientFilter(whiteLabelId);
        var query = from a in db.AdminAccounts.AsNoTracking()
                    join r in db.AdminRoles.AsNoTracking() on a.RoleId equals r.Id
                    join w in db.WhiteLabels.AsNoTracking() on a.WhiteLabelId equals w.Id into labels
                    from w in labels.DefaultIfEmpty()
                    where a.Status == AdminAccountStatus.Active || a.PasswordHash != null || !a.NormalizedEmail.EndsWith("@ADMIN.INVALID")
                    select new { a, r, WhiteLabelName = w == null ? WhiteLabel.PlatformName : w.Name };
        if (filter is { } value) query = query.Where(x => x.a.WhiteLabelId == value);
        var rows = await query.OrderBy(x => x.WhiteLabelName).ThenBy(x => x.a.CreatedAt).Take(1000).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.a.Id, x.a.Email, x.a.DisplayName, x.a.WhiteLabelId, x.WhiteLabelName,
            IsPlatform = x.a.WhiteLabelId == WhiteLabel.PlatformId,
            RoleId = x.r.Id, RoleKey = x.r.Key, RoleName = x.r.Name, x.a.IsSuperAdmin,
            Status = x.a.Status.ToString(), x.a.CreatedAt, x.a.UpdatedAt, IsSelf = x.a.Id == scope.AdminId
        }));
    }

    private static async Task<IResult> CreateAsync(CreateAdministratorRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db,
        IPasswordHasher<AdminAccount> hasher, TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var whiteLabelId = scope.IsPlatform ? request.WhiteLabelId ?? WhiteLabel.PlatformId : scope.WhiteLabelId;
        if (whiteLabelId != WhiteLabel.PlatformId && !await db.WhiteLabels.AnyAsync(x => x.Id == whiteLabelId, ct))
            return Results.NotFound(new { error = "white_label_not_found" });
        var role = await FindRoleAsync(db, request.RoleId, ct);
        if (CheckRoleAssignment(scope, role, whiteLabelId) is { } refused) return refused;
        try { AuthEndpoints.ValidatePassword(request.Password ?? string.Empty); }
        catch (DomainException) { return Results.BadRequest(new { error = "admin_password_weak" }); }
        var normalized = (request.Email ?? string.Empty).Trim().ToUpperInvariant();
        if (await db.AdminAccounts.AnyAsync(x => x.NormalizedEmail == normalized, ct))
            return Results.Conflict(new { error = "admin_email_taken" });

        var now = clock.GetUtcNow();
        var account = AdminAccount.Create(request.Email ?? string.Empty, request.DisplayName ?? string.Empty, whiteLabelId, role!.Id, scope.AdminId, now);
        account.SetPasswordHash(hasher.HashPassword(account, request.Password!), now);
        db.AdminAccounts.Add(account);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "administrator", account.Id, "create", "none",
            JsonSerializer.Serialize(new { account.Email, account.WhiteLabelId, role.Id, role.Name }), now));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.AdminAccounts.AnyAsync(x => x.NormalizedEmail == normalized, ct))
                return Results.Conflict(new { error = "admin_email_taken" });
            throw;
        }
        return Results.Created($"/api/admin/administrators/{account.Id}", new { account.Id });
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateAdministratorRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var target = await db.AdminAccounts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (target is null || !scope.Covers(target.WhiteLabelId) ||
            target.NormalizedEmail == $"LEGACY-ACTOR-{target.Id:N}@ADMIN.INVALID".ToUpperInvariant()) return Results.NotFound();
        if (CheckManageTarget(scope, target) is { } refused) return refused;
        if (await CheckTargetPrivilegeAsync(scope, target, db, ct) is { } privileged) return privileged;
        var before = JsonSerializer.Serialize(new { target.DisplayName, target.RoleId, Status = target.Status.ToString() });
        var now = clock.GetUtcNow();
        if (request.RoleId is { } roleId && roleId != target.RoleId)
        {
            if (target.Id == scope.AdminId) return Results.Conflict(new { error = "admin_cannot_change_own_role" });
            var role = await FindRoleAsync(db, roleId, ct);
            if (CheckRoleAssignment(scope, role, target.WhiteLabelId) is { } roleRefused) return roleRefused;
            target.ChangeRole(roleId, now);
        }
        if (request.Status is { } status)
        {
            if (!Enum.TryParse<AdminAccountStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed) || long.TryParse(status, out _))
                return Results.BadRequest(new { error = "admin_status_invalid" });
            if (parsed != target.Status && target.Id == scope.AdminId) return Results.Conflict(new { error = "admin_cannot_change_own_status" });
            if (parsed == AdminAccountStatus.Disabled) target.Disable(now); else target.Enable(now);
        }
        if (!string.IsNullOrWhiteSpace(request.DisplayName)) target.Rename(request.DisplayName, now);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "administrator", target.Id, "update", before,
            JsonSerializer.Serialize(new { target.DisplayName, target.RoleId, Status = target.Status.ToString() }), now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { target.Id, target.RoleId, Status = target.Status.ToString(), target.DisplayName });
    }

    private static async Task<IResult> ResetPasswordAsync(Guid id, AdministratorPasswordRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, IPasswordHasher<AdminAccount> hasher, TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var target = await db.AdminAccounts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (target is null || !scope.Covers(target.WhiteLabelId) ||
            target.NormalizedEmail == $"LEGACY-ACTOR-{target.Id:N}@ADMIN.INVALID".ToUpperInvariant()) return Results.NotFound();
        if (target.Id != scope.AdminId && CheckManageTarget(scope, target) is { } refused) return refused;
        if (await CheckTargetPrivilegeAsync(scope, target, db, ct) is { } privileged) return privileged;
        try { AuthEndpoints.ValidatePassword(request.Password ?? string.Empty); }
        catch (DomainException) { return Results.BadRequest(new { error = "admin_password_weak" }); }
        var now = clock.GetUtcNow();
        target.SetPasswordHash(hasher.HashPassword(target, request.Password!), now);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "administrator", target.Id, "password-reset", "set", "set", now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { target.Id });
    }

    private static async Task<IResult> RolesAsync(Guid? whiteLabelId, ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var target = scope.IsPlatform ? whiteLabelId : scope.WhiteLabelId;
        var query = db.AdminRoles.AsNoTracking().Where(x => x.IsSystem || (target == null ? scope.IsPlatform : x.WhiteLabelId == target));
        var roles = await query.ToListAsync(ct);
        // System roles always exist: their permissions come from the catalog, the rows only anchor foreign keys.
        roles.AddRange(AdminPermissions.SystemRoles.Where(definition => roles.All(x => x.Id != definition.Id))
            .Select(definition => AdminRole.CreateSystem(definition, DateTimeOffset.UnixEpoch)));
        var labels = await db.WhiteLabels.AsNoTracking().Select(x => new { x.Id, x.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return Results.Ok(roles
            .Where(x => !x.IsSystem || AdminPermissions.SystemRole(x.Id) is { } definition &&
                (!definition.PlatformOnly || target is null || target == WhiteLabel.PlatformId))
            .OrderBy(x => x.IsSystem ? 0 : 1)
            .ThenBy(x => x.IsSystem ? AdminPermissions.SystemRoles.ToList().FindIndex(r => r.Id == x.Id) : 0)
            .ThenBy(x => x.Name)
            .Select(x =>
            {
                var definition = AdminPermissions.SystemRole(x.Id);
                return new
                {
                    x.Id, x.Key, Name = definition?.NameRu ?? x.Name, NameEn = definition?.NameEn ?? x.Name, x.IsSystem,
                    x.WhiteLabelId,
                    WhiteLabelName = x.WhiteLabelId is { } id && labels.TryGetValue(id, out var name) ? name : null,
                    PlatformOnly = definition?.PlatformOnly ?? false,
                    Permissions = x.GrantedPermissions.Order(StringComparer.Ordinal).ToArray(),
                    Assignable = CheckRoleAssignment(scope, x, x.WhiteLabelId ?? target ?? scope.WhiteLabelId) is null
                };
            }));
    }

    private static async Task<IResult> CreateRoleAsync(AdminRoleRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var whiteLabelId = scope.IsPlatform ? request.WhiteLabelId ?? WhiteLabel.PlatformId : scope.WhiteLabelId;
        if (whiteLabelId != WhiteLabel.PlatformId && !await db.WhiteLabels.AnyAsync(x => x.Id == whiteLabelId, ct))
            return Results.NotFound(new { error = "white_label_not_found" });
        if (Escalates(scope, request.Permissions)) return Results.Json(new { error = "admin_permission_escalation" }, statusCode: StatusCodes.Status403Forbidden);
        var now = clock.GetUtcNow();
        var role = AdminRole.CreateCustom(whiteLabelId, request.Name ?? string.Empty, request.Permissions ?? [], now);
        if (await db.AdminRoles.AnyAsync(x => x.WhiteLabelId == whiteLabelId && x.Name == role.Name, ct))
            return Results.Conflict(new { error = "admin_role_name_taken" });
        db.AdminRoles.Add(role);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "admin-role", role.Id, "create", "none",
            JsonSerializer.Serialize(new { role.Name, role.WhiteLabelId, role.Permissions }), now));
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/admin/roles/{role.Id}", new { role.Id });
    }

    private static async Task<IResult> UpdateRoleAsync(Guid id, AdminRoleRequest request, ClaimsPrincipal principal, PredictionMarketDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var role = await db.AdminRoles.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (role is null || role.IsSystem || !scope.Covers(role.WhiteLabelId!.Value)) return Results.NotFound();
        if (Escalates(scope, request.Permissions) || Escalates(scope, role.Permissions))
            return Results.Json(new { error = "admin_permission_escalation" }, statusCode: StatusCodes.Status403Forbidden);
        if (!scope.IsSuperAdmin && await db.AdminAccounts.AnyAsync(x => x.Id == scope.AdminId && x.RoleId == role.Id, ct))
            return Results.Conflict(new { error = "admin_cannot_change_own_role" });
        var before = JsonSerializer.Serialize(new { role.Name, role.Permissions });
        var now = clock.GetUtcNow();
        role.Update(request.Name ?? string.Empty, request.Permissions ?? [], now);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "admin-role", role.Id, "update", before,
            JsonSerializer.Serialize(new { role.Name, role.Permissions }), now));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { role.Id });
    }

    private static async Task<IResult> DeleteRoleAsync(Guid id, ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var role = await db.AdminRoles.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (role is null || role.IsSystem || !scope.Covers(role.WhiteLabelId!.Value)) return Results.NotFound();
        if (Escalates(scope, role.Permissions)) return Results.Json(new { error = "admin_permission_escalation" }, statusCode: StatusCodes.Status403Forbidden);
        if (await db.AdminAccounts.AnyAsync(x => x.RoleId == id, ct)) return Results.Conflict(new { error = "admin_role_in_use" });
        db.AdminRoles.Remove(role);
        db.OutboxMessages.Add(AdminActionAudit.Administration(scope.AdminId, "admin-role", role.Id, "delete",
            JsonSerializer.Serialize(new { role.Name, role.Permissions }), "deleted", clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>A stored role, or the catalog definition of a system role whose row was not seeded yet.</summary>
    internal static async Task<AdminRole?> FindRoleAsync(PredictionMarketDbContext db, Guid id, CancellationToken ct) =>
        await db.AdminRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? (AdminPermissions.SystemRole(id) is { } definition ? AdminRole.CreateSystem(definition, DateTimeOffset.UnixEpoch) : null);

    /// <summary>Whether the actor may give this role to an administrator of the target white label.</summary>
    internal static IResult? CheckRoleAssignment(AdminScope scope, AdminRole? role, Guid targetWhiteLabelId)
    {
        if (role is null) return Results.BadRequest(new { error = "admin_role_not_found" });
        if (!role.IsSystem && role.WhiteLabelId != targetWhiteLabelId) return Results.BadRequest(new { error = "admin_role_not_found" });
        var definition = AdminPermissions.SystemRole(role.Id);
        if (definition is { PlatformOnly: true } && targetWhiteLabelId != WhiteLabel.PlatformId)
            return Results.BadRequest(new { error = "admin_role_platform_only" });
        if (role.Id == AdminPermissions.OwnerRoleId && !scope.IsSuperAdmin)
            return Results.Json(new { error = "admin_owner_super_admin_only" }, statusCode: StatusCodes.Status403Forbidden);
        if (Escalates(scope, role.GrantedPermissions))
            return Results.Json(new { error = "admin_permission_escalation" }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    private static IResult? CheckManageTarget(AdminScope scope, AdminAccount target)
    {
        if (target.IsSuperAdmin && !scope.IsSuperAdmin)
            return Results.Json(new { error = "admin_super_admin_protected" }, statusCode: StatusCodes.Status403Forbidden);
        if (target.RoleId == AdminPermissions.OwnerRoleId && !scope.IsSuperAdmin && target.Id != scope.AdminId)
            return Results.Json(new { error = "admin_owner_super_admin_only" }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    /// <summary>
    /// Resetting the password of, disabling, renaming or re-roling another administrator must not let the actor reach
    /// permissions it does not hold itself; otherwise a password reset bypasses the role-assignment escalation check.
    /// The target's permissions are compared as it actually holds them on its own white label.
    /// </summary>
    private static async Task<IResult?> CheckTargetPrivilegeAsync(AdminScope scope, AdminAccount target,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        if (target.Id == scope.AdminId || scope.IsSuperAdmin) return null;
        var role = await FindRoleAsync(db, target.RoleId, ct);
        var held = AdminPermissions.Effective(target.IsSuperAdmin, target.WhiteLabelId, role?.GrantedPermissions ?? []);
        return Escalates(scope, held)
            ? Results.Json(new { error = "admin_target_more_privileged" }, statusCode: StatusCodes.Status403Forbidden)
            : null;
    }

    private static bool Escalates(AdminScope scope, IEnumerable<string>? permissions) =>
        !scope.IsSuperAdmin && (permissions ?? []).Any(x => !scope.Permissions.Contains(x));
}

public sealed record CreateAdministratorRequest(string? Email, string? DisplayName, string? Password, Guid RoleId, Guid? WhiteLabelId);
public sealed record UpdateAdministratorRequest(string? DisplayName, Guid? RoleId, string? Status);
public sealed record AdministratorPasswordRequest(string? Password);
public sealed record AdminRoleRequest(string? Name, string[]? Permissions, Guid? WhiteLabelId);
