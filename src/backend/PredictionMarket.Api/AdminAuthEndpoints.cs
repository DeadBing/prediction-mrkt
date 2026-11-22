using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

/// <summary>
/// Administrator authentication (ADR 0004). Administrators sign in through their own endpoint into their own cookie;
/// every <c>/api/admin</c> request is authenticated with that cookie only, so a client session never satisfies an
/// administrator policy and an administrator session never acts as a client.
/// </summary>
public static class AdminAuth
{
    public const string Scheme = "Admin";
    public const string SessionClaim = "premarex:admin-session";
    public const string CookieName = "prediction_market_admin_session";
    public const string AdminClaim = "premarex:admin";
    public const string WhiteLabelClaim = "premarex:admin-white-label";
    public const string PermissionClaim = "premarex:permission";
    public const string RoleIdClaim = "premarex:admin-role";
    public const string PathPrefix = "/api/admin";

    public static string PermissionPolicy(string permission) => $"perm:{permission}";

    /// <summary>Requires one administrator permission on top of the group's administrator policy.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(PermissionPolicy(permission));
}

/// <summary>
/// What an authenticated administrator may see: one white label, or every white label for the platform tenant's
/// administrators. The scope always comes from the session; a request parameter can narrow a platform
/// administrator's view but can never widen a white-label administrator's.
/// </summary>
public sealed record AdminScope(Guid AdminId, Guid WhiteLabelId, bool IsSuperAdmin, IReadOnlySet<string> Permissions)
{
    public bool IsPlatform => WhiteLabelId == WhiteLabel.PlatformId;

    public bool Has(string permission) => IsSuperAdmin || Permissions.Contains(permission);

    /// <summary>The white label filter for client data: <c>null</c> means every white label.</summary>
    public Guid? ClientFilter(Guid? requested) => IsPlatform ? requested : WhiteLabelId;

    /// <summary>Whether a client of the given white label is inside this scope.</summary>
    public bool Covers(Guid clientWhiteLabelId) => IsPlatform || clientWhiteLabelId == WhiteLabelId;

    public static AdminScope From(ClaimsPrincipal principal)
    {
        if (principal.FindFirstValue(AdminAuth.AdminClaim) != "true" ||
            !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
            !Guid.TryParse(principal.FindFirstValue(AdminAuth.WhiteLabelClaim), out var whiteLabelId))
            throw new UnauthorizedAccessException("Administrator claims are missing.");
        var permissions = principal.FindAll(AdminAuth.PermissionClaim).Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        return new AdminScope(id, whiteLabelId, principal.FindFirstValue(AuthPolicies.SuperAdminClaim) == "true", permissions);
    }
}

public static class AdminAuthEndpoints
{
    public static IEndpointRouteBuilder MapAdminAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/admin/auth").WithTags("Admin authentication");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { token = tokens.RequestToken, header = "X-CSRF-TOKEN" });
        });
        auth.MapPost("/login", LoginAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/logout", async (HttpContext context, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (Guid.TryParse(context.User.FindFirstValue(AdminAuth.SessionClaim), out var sessionId) &&
                await db.AdminSessions.SingleOrDefaultAsync(x => x.Id == sessionId, ct) is { } session)
            {
                session.Revoke(clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
            }
            await context.SignOutAsync(AdminAuth.Scheme);
            return Results.NoContent();
        }).RequireAuthorization(AuthPolicies.Admin).RequireAntiforgery();
        auth.MapGet("/me", MeAsync).RequireAuthorization(AuthPolicies.Admin);
        return endpoints;
    }

    private static async Task<IResult> LoginAsync(AdminLoginRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<AdminAccount> hasher, TimeProvider clock, ILogger<AdminAccount> logger, CancellationToken ct)
    {
        var normalized = (request.Email ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length > 320 || request.Password is null or { Length: > 256 } ||
            !context.RequestServices.GetRequiredService<PasswordAttempts>().TryStart("admin", normalized))
            return Results.Unauthorized();
        var admin = await db.AdminAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.NormalizedEmail == normalized, ct);
        if (admin is null || admin.Status != AdminAccountStatus.Active || normalized.EndsWith("@ADMIN.INVALID", StringComparison.Ordinal) || string.IsNullOrEmpty(admin.PasswordHash))
        {
            PasswordAttempts.VerifyDummy(hasher, request.Password);
            return Results.Unauthorized();
        }
        var result = hasher.VerifyHashedPassword(admin, admin.PasswordHash, request.Password ?? string.Empty);
        if (result == PasswordVerificationResult.Failed)
        {
            logger.LogWarning("Administrator sign-in failed for {AdminId}", admin.Id);
            return Results.Unauthorized();
        }
        var verifiedHash = admin.PasswordHash;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var accounts = db.Database.IsNpgsql()
            ? db.AdminAccounts.FromSqlInterpolated($"SELECT * FROM admin_accounts WHERE \"Id\" = {admin.Id} FOR UPDATE")
            : db.AdminAccounts.Where(x => x.Id == admin.Id);
        var current = await accounts.SingleOrDefaultAsync(ct);
        if (current?.PasswordHash != verifiedHash || current.Status != AdminAccountStatus.Active)
            return Results.Unauthorized();
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            current.SetPasswordHash(hasher.HashPassword(current, request.Password!), clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        var loaded = await LoadAsync(db, admin.Id, ct);
        if (loaded is null || loaded.WhiteLabelDeactivated) return Results.Unauthorized();
        var session = AdminSession.Start(admin.Id, clock.GetUtcNow());
        db.AdminSessions.Add(session);
        db.OutboxMessages.Add(AdminActionAudit.Administration(admin.Id, "administrator", admin.Id, "login", "signed-out", "signed-in", clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(Claims(loaded, session.Id), AdminAuth.Scheme));
        await context.SignInAsync(AdminAuth.Scheme, principal, new AuthenticationProperties
        { IsPersistent = true, AllowRefresh = false, ExpiresUtc = session.ExpiresAt });
        return Results.Ok(ToResponse(loaded));
    }

    private static async Task<IResult> MeAsync(ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct)
    {
        var scope = AdminScope.From(principal);
        var loaded = await LoadAsync(db, scope.AdminId, ct);
        return loaded is null ? Results.Unauthorized() : Results.Ok(ToResponse(loaded));
    }

    internal sealed record LoadedAdmin(AdminAccount Admin, AdminRole Role, string WhiteLabelName, bool WhiteLabelDeactivated,
        IReadOnlySet<string> Permissions);

    internal static async Task<LoadedAdmin?> LoadAsync(PredictionMarketDbContext db, Guid id, CancellationToken ct)
    {
        var admin = await db.AdminAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (admin is null || admin.Status != AdminAccountStatus.Active || admin.NormalizedEmail.EndsWith("@ADMIN.INVALID", StringComparison.Ordinal)) return null;
        // System role rows exist for referential integrity only; their permissions always come from the catalog.
        var role = await db.AdminRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == admin.RoleId, ct)
            ?? (AdminPermissions.SystemRole(admin.RoleId) is { } definition ? AdminRole.CreateSystem(definition, admin.CreatedAt) : null);
        if (role is null) return null;
        var row = new { admin, role };
        var whiteLabel = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == row.admin.WhiteLabelId)
            .Select(x => new { x.Name, x.Status, x.DisabledAt }).SingleOrDefaultAsync(ct);
        var isPlatform = row.admin.WhiteLabelId == WhiteLabel.PlatformId;
        var deactivated = !isPlatform && (whiteLabel is null || WhiteLabel.IsDeactivatedState(whiteLabel.Status, whiteLabel.DisabledAt));
        // A custom role of another white label never applies, whatever a row says.
        var roleApplies = row.role.IsSystem || row.role.WhiteLabelId == row.admin.WhiteLabelId;
        var permissions = AdminPermissions.Effective(row.admin.IsSuperAdmin, row.admin.WhiteLabelId,
            roleApplies ? row.role.GrantedPermissions : []);
        return new LoadedAdmin(row.admin, row.role, whiteLabel?.Name ?? WhiteLabel.PlatformName, deactivated, permissions);
    }

    private static IEnumerable<Claim> Claims(LoadedAdmin loaded, Guid sessionId)
    {
        yield return new Claim(AdminAuth.SessionClaim, sessionId.ToString());
        yield return new Claim(ClaimTypes.NameIdentifier, loaded.Admin.Id.ToString());
        yield return new Claim(ClaimTypes.Email, loaded.Admin.Email);
        yield return new Claim(ClaimTypes.Name, loaded.Admin.DisplayName);
        yield return new Claim(AdminAuth.AdminClaim, "true");
        yield return new Claim(AdminAuth.WhiteLabelClaim, loaded.Admin.WhiteLabelId.ToString());
        yield return new Claim(AdminAuth.RoleIdClaim, loaded.Admin.RoleId.ToString());
        yield return new Claim(AuthPolicies.SuperAdminClaim, loaded.Admin.IsSuperAdmin ? "true" : "false");
        yield return new Claim(AuthEndpoints.CredentialVersionClaim, CredentialVersion(loaded.Admin));
        foreach (var permission in loaded.Permissions.Order(StringComparer.Ordinal))
            yield return new Claim(AdminAuth.PermissionClaim, permission);
    }

    /// <summary>
    /// Re-reads the administrator on every request. Disabling, a role or permission change, a password change or
    /// deactivating the administrator's white label takes effect on the next request; permissions are re-derived
    /// from the current role instead of trusting the cookie.
    /// </summary>
    public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
            context.Principal?.FindFirstValue(AdminAuth.AdminClaim) != "true")
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AdminAuth.Scheme);
            return;
        }
        var db = context.HttpContext.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var loaded = await LoadAsync(db, id, context.HttpContext.RequestAborted);
        var credentialVersion = context.Principal.FindFirstValue(AuthEndpoints.CredentialVersionClaim);
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (loaded is null || loaded.WhiteLabelDeactivated || !CredentialVersionMatches(loaded.Admin, credentialVersion) ||
            !Guid.TryParse(context.Principal.FindFirstValue(AdminAuth.SessionClaim), out var sessionId) ||
            !await db.AdminSessions.AnyAsync(x => x.Id == sessionId && x.AdminId == id && x.RevokedAt == null && x.ExpiresAt > now,
                context.HttpContext.RequestAborted))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AdminAuth.Scheme);
            return;
        }
        context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(Claims(loaded, sessionId), AdminAuth.Scheme)));
    }

    internal static string CredentialVersion(AdminAccount admin) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"admin:{admin.Id:N}:{admin.PasswordHash}")));

    private static bool CredentialVersionMatches(AdminAccount admin, string? candidate)
    {
        var expected = CredentialVersion(admin);
        return candidate is { Length: 64 } && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(candidate));
    }

    internal static object ToResponse(LoadedAdmin loaded) => new
    {
        loaded.Admin.Id,
        loaded.Admin.Email,
        loaded.Admin.DisplayName,
        Role = "Admin",
        loaded.Admin.IsSuperAdmin,
        loaded.Admin.WhiteLabelId,
        WhiteLabelName = loaded.WhiteLabelName,
        IsPlatform = loaded.Admin.WhiteLabelId == WhiteLabel.PlatformId,
        AdminRoleId = loaded.Role.Id,
        AdminRoleKey = loaded.Role.Key,
        AdminRoleName = loaded.Role.Name,
        Permissions = loaded.Permissions.Order(StringComparer.Ordinal).ToArray()
    };
}

public sealed record AdminLoginRequest(string? Email, string? Password);
