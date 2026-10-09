using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class AuthPolicies
{
    public const string User = "User";
    public const string Admin = "Admin";
    public const string SuperAdmin = "SuperAdmin";
    public const string SuperAdminClaim = "premarex:super-admin";
    public const string AuthRateLimit = "auth";
    public const string OrderRateLimit = "orders";
    public const string MediaRateLimit = "media";
    public const string HistoryRateLimit = "history";
    public const string WhiteLabelRateLimit = "whitelabel";
}

public static class AuthEndpoints
{
    internal const string ExternalCookieScheme = "External";
    internal const string GoogleScheme = "Google";
    internal const string GoogleProvider = "Google";
    internal const string GooglePathPrefix = "/api/auth/google";
    internal const string GoogleCallbackPath = "/api/auth/google/callback";
    internal const string GoogleEmailVerifiedClaim = "urn:google:email_verified";
    internal const string GooglePictureClaim = "urn:google:picture";
    internal const string OAuthFailedError = "oauth_failed";
    internal const string GoogleFlowIdProperty = "google_flow_id";
    internal const string GoogleReturnUrlProperty = "google_return_url";
    internal const string GoogleSourceProperty = "google_source";
    internal const string CredentialVersionClaim = "premarex:credential_version";
    internal const string LegacyCredentialVersionClaim = "qanta:credential_version";
    internal const string GoogleRegisterSource = "register";
    internal const string GoogleLoginSource = "login";
    internal const string LegacyGoogleIntentProperty = "google_intent";
    private const string DefaultReturnUrl = "/portfolio";
    internal const string TreasuryGrantLockSql =
        "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'Treasury' ORDER BY \"Id\" FOR UPDATE";
    internal static string WelcomeGrantIdempotencyKey(Guid userId) => $"registration:{userId}";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth").WithTags("Authentication");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { token = tokens.RequestToken, header = "X-CSRF-TOKEN" });
        });
        auth.MapPost("/register", RegisterAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/login", LoginAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapGet("/google/start", BeginGoogleAsync).RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapGet("/google/complete", CompleteGoogleAsync).RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await ClientSessionTracking.EndAsync(context);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.SignOutAsync(ExternalCookieScheme);
            return Results.NoContent();
        }).RequireAuthorization(AuthPolicies.User).RequireAntiforgery();
        auth.MapGet("/me", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var id = principal.GetUserId();
            var user = await db.Users.AsNoTracking().Include(x => x.Profile).SingleAsync(x => x.Id == id, ct);
            var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == id, ct);
            return Results.Ok(ToResponse(user, wallet));
        }).RequireAuthorization(AuthPolicies.User);
        return endpoints;
    }

    private static async Task<IResult> RegisterAsync(RegisterRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<User> hasher, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken)
    {
        ValidatePassword(request.Password);
        var normalized = request.Email.Trim().ToUpperInvariant();
        var handle = UserProfile.NormalizeHandle(request.Handle);
        if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, cancellationToken))
            return Results.Conflict(new { error = "email_already_registered" });
        if (await db.UserProfiles.AnyAsync(x => x.Handle == handle, cancellationToken))
            return Results.Conflict(new { error = "handle_already_registered" });

        User user;
        WalletAccount wallet;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var now = clock.GetUtcNow();
            user = User.Register(request.Email, handle, request.DisplayName, now);
            user.SetPasswordHash(hasher.HashPassword(user, request.Password), now);
            var registration = await StageNewUserAsync(user, null, db, configuration, now, cancellationToken);
            if (!registration.Succeeded) return RegistrationUnavailable();
            wallet = registration.Wallet!;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.Users.AsNoTracking().AnyAsync(
                    x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, cancellationToken))
                return Results.Conflict(new { error = "email_already_registered" });
            if (await db.UserProfiles.AsNoTracking().AnyAsync(x => x.Handle == handle, cancellationToken))
                return Results.Conflict(new { error = "handle_already_registered" });
            throw;
        }

        await SignInAsync(context, user);
        return Results.Created("/api/auth/me", ToResponse(user, wallet));
    }

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<User> hasher, TimeProvider clock, CancellationToken cancellationToken)
    {
        var normalized = request.Email.Trim().ToUpperInvariant();
        var user = await db.Users.Include(x => x.Profile).SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, cancellationToken);
        if (user is null || user.IsBlocked) { await ClientSessionTracking.FailedAsync(context, user?.Id); return Results.Unauthorized(); }
        var passwordHash = user.PasswordHash;
        if (string.IsNullOrEmpty(passwordHash)) { await ClientSessionTracking.FailedAsync(context, user.Id); return Results.Unauthorized(); }
        var result = hasher.VerifyHashedPassword(user, passwordHash, request.Password);
        if (result == PasswordVerificationResult.Failed) { await ClientSessionTracking.FailedAsync(context, user.Id); return Results.Unauthorized(); }
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.SetPasswordHash(hasher.HashPassword(user, request.Password), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
        }
        await SignInAsync(context, user);
        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == user.Id, cancellationToken);
        return Results.Ok(ToResponse(user, wallet));
    }

    private static async Task<IResult> BeginGoogleAsync(string? returnUrl, string? source, string? intent,
        HttpContext context, IAuthenticationSchemeProvider schemes)
    {
        // `intent` is accepted temporarily so already-rendered clients can finish a rolling deployment.
        // The protected source controls only the page that receives a safe error; it never controls
        // whether the provider identity may sign in or register.
        var safeSource = NormalizeGoogleSource(source ?? intent);
        var isLegacyIntentRequest = source is null && intent is not null;
        // A previous provider callback may have left a short-lived external ticket behind. Starting a
        // new flow must never allow that ticket to satisfy this one, including after Google is disabled.
        await context.SignOutAsync(ExternalCookieScheme);
        if (await schemes.GetSchemeAsync(GoogleScheme) is null)
            return Results.Redirect(GoogleErrorLocation("google_not_configured", safeSource));

        var safeReturnUrl = NormalizeReturnUrl(returnUrl);
        var flowId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var properties = new AuthenticationProperties
        {
            RedirectUri = $"{GooglePathPrefix}/complete?flowId={flowId}"
        };
        properties.Items[GoogleFlowIdProperty] = flowId;
        properties.Items[GoogleReturnUrlProperty] = safeReturnUrl;
        if (isLegacyIntentRequest)
            properties.Items[LegacyGoogleIntentProperty] = safeSource;
        else
            properties.Items[GoogleSourceProperty] = safeSource;
        return Results.Challenge(properties, [GoogleScheme]);
    }

    private static async Task<IResult> CompleteGoogleAsync(string? flowId, HttpContext context,
        PredictionMarketDbContext db, IConfiguration configuration, TimeProvider clock,
        IAuthenticationSchemeProvider schemes, CancellationToken cancellationToken)
    {
        if (await schemes.GetSchemeAsync(GoogleScheme) is null)
        {
            await context.SignOutAsync(ExternalCookieScheme);
            return Results.Redirect(GoogleErrorLocation("google_not_configured"));
        }

        var externalResult = await context.AuthenticateAsync(ExternalCookieScheme);
        if (!externalResult.Succeeded || externalResult.Principal is null)
        {
            await context.SignOutAsync(ExternalCookieScheme);
            return Results.Redirect(GoogleErrorLocation(OAuthFailedError));
        }

        try
        {
            var googleSource = GetGoogleSource(externalResult.Properties);
            var ticketFlowId = GetAuthenticationProperty(externalResult.Properties, GoogleFlowIdProperty);
            if (!FlowIdsMatch(flowId, ticketFlowId))
                return Results.Redirect(GoogleErrorLocation(OAuthFailedError, googleSource));

            var principal = externalResult.Principal;
            var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier)?.Trim();
            var email = principal.FindFirstValue(ClaimTypes.Email)?.Trim();
            var emailVerified = bool.TryParse(principal.FindFirstValue(GoogleEmailVerifiedClaim), out var verified) && verified;
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255 ||
                string.IsNullOrWhiteSpace(email) || email.Length > 320 || email.IndexOf('@') <= 0)
                return Results.Redirect(GoogleErrorLocation(OAuthFailedError, googleSource));
            if (!emailVerified)
                return Results.Redirect(GoogleErrorLocation("email_not_verified", googleSource));

            var normalizedEmail = email.ToUpperInvariant();
            if (await db.Users.AsNoTracking().AnyAsync(
                    x => x.NormalizedEmail == normalizedEmail && x.Role == UserRole.Admin, cancellationToken))
                return Results.Redirect(GoogleErrorLocation("admin_link_forbidden", googleSource));

            var externalLogin = await db.UserExternalLogins.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Provider == GoogleProvider && x.ProviderSubject == subject, cancellationToken);
            User? user;
            if (externalLogin is not null)
            {
                user = await db.Users.Include(x => x.Profile)
                    .SingleOrDefaultAsync(x => x.Id == externalLogin.UserId, cancellationToken);
                if (user is null)
                    return Results.Redirect(GoogleErrorLocation(OAuthFailedError, googleSource));
            }
            else
            {
                // A cached pre-universal login page promised sign-in only and did not collect the
                // registration acknowledgement. Preserve that promise while its protected flow expires.
                if (IsLegacyLoginOnly(externalResult.Properties))
                    return Results.Redirect(GoogleErrorLocation("google_account_not_found", googleSource));

                try
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                    var now = clock.GetUtcNow();
                    user = User.RegisterExternal(email, GetGoogleDisplayName(principal, email), now);
                    var picture = NormalizeGooglePicture(principal.FindFirstValue(GooglePictureClaim));
                    if (picture is not null)
                        user.Profile.Update(user.Profile.Bio, picture, user.Profile.IsPublic, now);
                    var login = UserExternalLogin.Create(user.Id, GoogleProvider, subject, now);
                    var registration = await StageNewUserAsync(user, login, db, configuration, now, cancellationToken);
                    if (!registration.Succeeded)
                        return Results.Redirect(GoogleErrorLocation("registration_unavailable", googleSource));
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    // A pair of callbacks can both observe a missing mapping before either commits. Resolve
                    // the winner after the losing transaction rolls back; unrelated database failures still
                    // propagate instead of being mislabeled as an OAuth conflict.
                    db.ChangeTracker.Clear();
                    var concurrentLogin = await db.UserExternalLogins.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.Provider == GoogleProvider && x.ProviderSubject == subject, cancellationToken);
                    if (concurrentLogin is not null)
                    {
                        user = await db.Users.Include(x => x.Profile)
                            .SingleOrDefaultAsync(x => x.Id == concurrentLogin.UserId, cancellationToken);
                        if (user is null)
                            return Results.Redirect(GoogleErrorLocation(OAuthFailedError, googleSource));
                    }
                    else
                    {
                        var concurrentAdmin = await db.Users.AsNoTracking().AnyAsync(
                            x => x.NormalizedEmail == normalizedEmail && x.Role == UserRole.Admin,
                            cancellationToken);
                        if (!concurrentAdmin) throw;
                        return Results.Redirect(GoogleErrorLocation("admin_link_forbidden", googleSource));
                    }
                }
            }

            if (user.Role == UserRole.Admin)
                return Results.Redirect(GoogleErrorLocation("admin_link_forbidden", googleSource));
            if (user.IsBlocked)
                return Results.Redirect(GoogleErrorLocation("account_blocked", googleSource));

            await SignInAsync(context, user);
            var safeReturnUrl = GetAuthenticationProperty(externalResult.Properties, GoogleReturnUrlProperty);
            return Results.Redirect(NormalizeReturnUrl(safeReturnUrl));
        }
        finally
        {
            await context.SignOutAsync(ExternalCookieScheme);
        }
    }

    private static async Task<NewUserRegistration> StageNewUserAsync(User user, UserExternalLogin? externalLogin,
        PredictionMarketDbContext db, IConfiguration configuration, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var wallet = WalletAccount.CreateUser(user.Id, now);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        if (externalLogin is not null) db.UserExternalLogins.Add(externalLogin);

        // Welcome grants mutate the shared treasury projection. Lock it before checking funds so concurrent
        // registrations cannot both debit the same pre-grant balance and overwrite each other's update.
        var treasuryRows = db.Database.IsRelational()
            ? await db.WalletAccounts.FromSqlRaw(TreasuryGrantLockSql).ToListAsync(cancellationToken)
            : await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.Treasury).ToListAsync(cancellationToken);
        var treasury = treasuryRows.SingleOrDefault();
        var welcomeGrantAtoms = DemoDataSeeder.GetWelcomeGrantAtoms(configuration);
        if (treasury is null || treasury.AvailableAtoms < welcomeGrantAtoms)
            return new NewUserRegistration(false, null);

        treasury.Debit(welcomeGrantAtoms, now);
        wallet.Credit(welcomeGrantAtoms, now);
        var grantKey = WelcomeGrantIdempotencyKey(user.Id);
        var journal = LedgerJournal.Create(LedgerJournalType.Grant, grantKey, grantKey, now)
            .Add(treasury.Id, LedgerBucket.Available, -welcomeGrantAtoms)
            .Add(wallet.Id, LedgerBucket.Available, welcomeGrantAtoms);
        journal.EnsureBalanced();
        db.LedgerJournals.Add(journal);
        return new NewUserRegistration(true, wallet);
    }

    private static IResult RegistrationUnavailable() => Results.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "Registration is temporarily unavailable",
        detail: "Welcome grant treasury is not funded.");

    private static string GetGoogleDisplayName(ClaimsPrincipal principal, string email)
    {
        var displayName = principal.FindFirstValue(ClaimTypes.Name)?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = email[..email.IndexOf('@')].Trim();
        if (displayName.Length < 2) displayName = "Google user";
        if (displayName.Length > 40) displayName = displayName[..40].TrimEnd();
        return displayName;
    }

    private static string? NormalizeGooglePicture(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return null;
        return value.Trim();
    }

    internal static string NormalizeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) ||
            !returnUrl.StartsWith("/", StringComparison.Ordinal) ||
            returnUrl.StartsWith("//", StringComparison.Ordinal) ||
            returnUrl.Contains('\\') || returnUrl.Any(char.IsControl) ||
            !Uri.TryCreate(returnUrl, UriKind.Relative, out _))
            return DefaultReturnUrl;
        return returnUrl;
    }

    internal static string NormalizeGoogleSource(string? source) =>
        string.Equals(source, GoogleRegisterSource, StringComparison.Ordinal)
            ? GoogleRegisterSource
            : GoogleLoginSource;

    internal static string? GetGoogleSource(AuthenticationProperties? properties) =>
        GetAuthenticationProperty(properties, GoogleSourceProperty) ??
        GetAuthenticationProperty(properties, LegacyGoogleIntentProperty);

    internal static bool IsLegacyLoginOnly(AuthenticationProperties? properties) =>
        GetAuthenticationProperty(properties, GoogleSourceProperty) is null &&
        string.Equals(
            GetAuthenticationProperty(properties, LegacyGoogleIntentProperty),
            GoogleLoginSource,
            StringComparison.Ordinal);

    internal static string GoogleErrorLocation(string errorCode, string? source = null)
    {
        var page = string.Equals(source, GoogleRegisterSource, StringComparison.Ordinal) ? "/register" : "/login";
        return $"{page}?oauth_error={Uri.EscapeDataString(errorCode)}";
    }

    internal static bool FlowIdsMatch(string? requestFlowId, string? ticketFlowId)
    {
        if (requestFlowId is not { Length: 32 } || ticketFlowId is not { Length: 32 } ||
            requestFlowId.Any(character => !Uri.IsHexDigit(character)) ||
            ticketFlowId.Any(character => !Uri.IsHexDigit(character)))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(requestFlowId),
            Encoding.ASCII.GetBytes(ticketFlowId));
    }

    internal static string? GetAuthenticationProperty(AuthenticationProperties? properties, string key) =>
        properties is not null && properties.Items.TryGetValue(key, out var value) ? value : null;

    private static async Task SignInAsync(HttpContext context, User user)
    {
        var sessionId = await ClientSessionTracking.StartAsync(context, user);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.Profile.DisplayName), new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(AuthPolicies.SuperAdminClaim, user.IsSuperAdmin ? "true" : "false"),
            new Claim(CredentialVersionClaim, CredentialVersion(user)),
            new Claim(ClientSessionTracking.SessionClaim, sessionId.ToString())
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties
        { IsPersistent = true, AllowRefresh = true, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) });
    }

    public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) { context.RejectPrincipal(); return; }
        var db = context.HttpContext.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        var credentialVersion = ReadCredentialVersion(context.Principal);
        if (user is null || user.IsBlocked || context.Principal?.FindFirstValue(ClaimTypes.Role) != user.Role.ToString() ||
            (context.Principal?.FindFirstValue(AuthPolicies.SuperAdminClaim) == "true") != user.IsSuperAdmin ||
            !CredentialVersionMatches(user, credentialVersion))
        {
            context.RejectPrincipal(); await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        if (AdoptLegacyCredentialVersion(context.Principal) is { } adopted)
        {
            context.ReplacePrincipal(adopted);
            context.ShouldRenew = true;
        }
        if (!await ClientSessionTracking.ValidateAsync(context, user))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    internal static string? ReadCredentialVersion(ClaimsPrincipal? principal) =>
        principal?.FindFirstValue(CredentialVersionClaim)
        ?? principal?.FindFirstValue(LegacyCredentialVersionClaim);

    internal static ClaimsPrincipal? AdoptLegacyCredentialVersion(ClaimsPrincipal? principal)
    {
        if (principal?.FindFirst(CredentialVersionClaim) is not null)
            return null;
        if (principal?.FindFirst(LegacyCredentialVersionClaim) is not { } legacy)
            return null;
        if (principal.Identity is not ClaimsIdentity identity)
            return null;

        var adopted = new ClaimsIdentity(identity);
        foreach (var claim in adopted.FindAll(LegacyCredentialVersionClaim).ToList())
            adopted.RemoveClaim(claim);
        adopted.AddClaim(new Claim(CredentialVersionClaim, legacy.Value));
        return new ClaimsPrincipal(adopted);
    }

    internal static string CredentialVersion(User user)
    {
        var credentialMaterial = user.PasswordHash ?? $"external:{user.Id:N}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentialMaterial)));
    }

    internal static bool CredentialVersionMatches(User user, string? candidate)
    {
        var expected = CredentialVersion(user);
        return candidate is { Length: 64 } && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(candidate));
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length < 10 || !password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit) || !password.Any(c => !char.IsLetterOrDigit(c)))
            throw new DomainException("Password must contain at least 10 characters, upper and lower case letters, a number and a symbol.");
    }

    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException("User claim is missing.");

    private static AuthenticatedUserResponse ToResponse(User user, WalletAccount wallet) =>
        new(user.Id, user.Email, user.Profile.Handle, user.Profile.DisplayName, user.Profile.AvatarUrl, user.Profile.Bio,
            user.Profile.IsPublic, user.Role, wallet.Id, wallet.AvailableAtoms, wallet.ReservedAtoms,
            MarketConstants.AtomsToVusd(wallet.AvailableAtoms), MarketConstants.AtomsToVusd(wallet.ReservedAtoms), user.IsSuperAdmin);

    private sealed record NewUserRegistration(bool Succeeded, WalletAccount? Wallet);
}

public sealed record RegisterRequest(string Email, string Handle, string DisplayName, string Password);
public sealed record LoginRequest(string Email, string Password);
public sealed record AuthenticatedUserResponse(Guid Id, string Email, string Handle, string DisplayName, string? AvatarUrl,
    string? Bio, bool IsPublic, UserRole Role, Guid WalletId, long AvailableAtoms, long ReservedAtoms,
    decimal AvailableVusd, decimal ReservedVusd, bool IsSuperAdmin = false);
