using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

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
    public const string RealtimeRateLimit = "realtime";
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
    internal const string GoogleWhiteLabelProperty = "google_white_label";
    internal const string CredentialVersionClaim = "premarex:credential_version";
    internal const string LegacyCredentialVersionClaim = "qanta:credential_version";
    internal const string WhiteLabelClaim = "premarex:white-label";
    internal const string GoogleRegisterSource = "register";
    internal const string GoogleLoginSource = "login";
    internal const string LegacyGoogleIntentProperty = "google_intent";
    private const string DefaultReturnUrl = "/portfolio";
    internal const string TreasuryGrantLockSql =
        "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'Treasury' ORDER BY \"Id\" FOR UPDATE";
    internal const string AccountLockSql = "SELECT * FROM accounts WHERE \"Id\" = {0} FOR UPDATE";
    internal static string WelcomeGrantIdempotencyKey(Guid userId) => $"registration:{userId}";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth").WithTags("Authentication");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { token = tokens.RequestToken, header = "X-CSRF-TOKEN" });
        });
        auth.MapPost("/password", async (ChangePasswordRequest request, HttpContext http, PredictionMarketDbContext db,
            IPasswordHasher<Account> hasher, TimeProvider clock, CancellationToken ct) =>
        {
            ValidatePassword(request.NewPassword);
            var user = await db.Users.Include(x => x.Profile).SingleAsync(x => x.Id == http.User.GetUserId(), ct);
            var verified = await VerifyPasswordAsync(user.Email, request.CurrentPassword, http, db, hasher, clock, user.WhiteLabelId, ct);
            if (verified is null) return Results.Unauthorized();
            var priorHash = verified.PasswordHash;
            db.Entry(verified).State = EntityState.Detached;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var account = db.Database.IsNpgsql() ? await db.Accounts.FromSqlRaw(AccountLockSql, user.AccountId).SingleAsync(ct)
                : await db.Accounts.SingleAsync(x => x.Id == user.AccountId, ct);
            if (account.IsBlocked || account.PasswordHash != priorHash) return Results.Unauthorized();
            var now = clock.GetUtcNow();
            account.SetPasswordHash(hasher.HashPassword(account, request.NewPassword), now);
            var activeSessions = await db.ClientSessions.Where(s => s.RevokedAt == null &&
                db.Users.Any(u => u.AccountId == account.Id && u.Id == s.UserId)).ToListAsync(ct);
            foreach (var session in activeSessions) session.Revoke(now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await SignInAsync(http, user, account);
            return Results.NoContent();
        }).RequireAuthorization(AuthPolicies.User).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/register", RegisterAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/login", LoginAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
        auth.MapPost("/join", JoinAsync).RequireAntiforgery().RequireRateLimiting(AuthPolicies.AuthRateLimit);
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
        IPasswordHasher<Account> hasher, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken)
    {
        ValidatePassword(request.Password);
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, cancellationToken)) return WhiteLabelUnavailable();
        var normalized = Account.NormalizeEmailDisplay(request.Email).ToUpperInvariant();
        var handle = UserProfile.NormalizeHandle(request.Handle);
        if (await RegistrationConflictAsync(db, normalized, handle, whiteLabelId, cancellationToken) is { } conflict) return conflict;

        User user;
        WalletAccount wallet;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            if (!await MayCreateClientAsync(db, whiteLabelId, cancellationToken)) return RegistrationUnavailable();
            var now = clock.GetUtcNow();
            var account = Account.CreateWithPassword(request.Email, now);
            account.SetPasswordHash(hasher.HashPassword(account, request.Password), now);
            user = User.RegisterNew(account, whiteLabelId, handle, request.DisplayName, now);
            var registration = await StageNewUserAsync(user, null, db, configuration, now, cancellationToken);
            if (!registration.Succeeded) return RegistrationUnavailable();
            wallet = registration.Wallet!;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await RegistrationConflictAsync(db, normalized, handle, whiteLabelId, cancellationToken) is { } concurrent) return concurrent;
            throw;
        }

        await SignInAsync(context, user, user.Account!);
        return Results.Created("/api/auth/me", ToResponse(user, wallet));
    }

    private static async Task<IResult?> RegistrationConflictAsync(PredictionMarketDbContext db, string normalizedEmail, string handle,
        Guid whiteLabelId, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking()
            .Where(x => x.NormalizedEmail == normalizedEmail && x.PasswordLoginEnabled).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (account.HasValue) return Results.Conflict(new { error = "account_exists_join_required" });
        if (await db.UserProfiles.AnyAsync(x => x.WhiteLabelId == whiteLabelId && x.Handle == handle, ct))
            return Results.Conflict(new { error = "handle_already_registered" });
        return null;
    }

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<Account> hasher, TimeProvider clock, CancellationToken cancellationToken)
    {
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, cancellationToken)) return WhiteLabelUnavailable();
        var verification = await VerifyPasswordAsync(request.Email, request.Password, context, db, hasher, clock, whiteLabelId, cancellationToken);
        if (verification is null) return Results.Unauthorized();
        var account = verification;
        var user = await db.Users.Include(x => x.Profile)
            .SingleOrDefaultAsync(x => x.AccountId == account.Id && x.WhiteLabelId == whiteLabelId, cancellationToken);
        if (user is null) return Results.Conflict(new { error = "white_label_join_required" });
        if (user.IsBlocked) { await ClientSessionTracking.FailedAsync(context, user.Id); return Results.Unauthorized(); }
        await SignInAsync(context, user, account);
        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == user.Id, cancellationToken);
        return Results.Ok(ToResponse(user, wallet));
    }

    /// <summary>
    /// Adds a client on the requested white label to an existing account. The account's password is the proof of
    /// ownership; a client already present is simply signed in, so a retried join is idempotent.
    /// </summary>
    private static async Task<IResult> JoinAsync(JoinRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<Account> hasher, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken)
    {
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, cancellationToken)) return WhiteLabelUnavailable();
        var account = await VerifyPasswordAsync(request.Email, request.Password, context, db, hasher, clock, whiteLabelId, cancellationToken);
        if (account is null) return Results.Unauthorized();
        var requestedHandle = string.IsNullOrWhiteSpace(request.Handle) ? null : UserProfile.NormalizeHandle(request.Handle);
        var result = await EnsureClientAsync(account, whiteLabelId, requestedHandle, request.DisplayName, db, configuration, clock, cancellationToken);
        if (result.Error is not null) return result.Error;
        if (result.User!.IsBlocked) return Results.Unauthorized();
        await SignInAsync(context, result.User, account);
        return Results.Created("/api/auth/me", ToResponse(result.User, result.Wallet!));
    }

    private static async Task<Account?> VerifyPasswordAsync(string email, string password, HttpContext context,
        PredictionMarketDbContext db, IPasswordHasher<Account> hasher, TimeProvider clock, Guid whiteLabelId, CancellationToken ct)
    {
        if (password is null || password.Length > 256 || email is null or { Length: > 320 }) return null;
        var normalized = email.Trim().ToUpperInvariant();
        if (!context.RequestServices.GetRequiredService<PasswordAttempts>().TryStart("client", normalized)) return null;
        var account = await db.Accounts.SingleOrDefaultAsync(x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, ct);
        var clientId = account is null ? null : await db.Users.Where(x => x.AccountId == account.Id && x.WhiteLabelId == whiteLabelId)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (account is null || account.IsBlocked || string.IsNullOrEmpty(account.PasswordHash))
        {
            PasswordAttempts.VerifyDummy(hasher, password);
            await ClientSessionTracking.FailedAsync(context, clientId);
            return null;
        }
        var result = hasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            await ClientSessionTracking.FailedAsync(context, clientId);
            return null;
        }
        var verifiedHash = account.PasswordHash;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        db.Entry(account).State = EntityState.Detached;
        account = db.Database.IsNpgsql()
            ? await db.Accounts.FromSqlRaw(AccountLockSql, account.Id).SingleAsync(ct)
            : await db.Accounts.SingleAsync(x => x.Id == account.Id, ct);
        if (account.IsBlocked || account.PasswordHash != verifiedHash) return null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.SetPasswordHash(hasher.HashPassword(account, password), clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return account;
    }

    private sealed record ClientResult(User? User, WalletAccount? Wallet, IResult? Error);

    /// <summary>
    /// Returns the account's client on a white label, creating it with its wallet and welcome grant when absent. The
    /// account row lock serialises concurrent joins; the unique (account, white label) index is the final guard.
    /// </summary>
    private static async Task<ClientResult> EnsureClientAsync(Account account, Guid whiteLabelId, string? requestedHandle,
        string? requestedDisplayName, PredictionMarketDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        async Task<ClientResult?> ExistingAsync()
        {
            var existing = await db.Users.Include(x => x.Profile)
                .SingleOrDefaultAsync(x => x.AccountId == account.Id && x.WhiteLabelId == whiteLabelId, ct);
            if (existing is null) return null;
            return new(existing, await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == existing.Id, ct), null);
        }

        if (await ExistingAsync() is { } found) return found;
        var primary = await db.Users.AsNoTracking().Include(x => x.Profile).Where(x => x.AccountId == account.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
        var displayName = string.IsNullOrWhiteSpace(requestedDisplayName) ? primary?.Profile.DisplayName ?? "Trader" : requestedDisplayName;
        var handle = requestedHandle ?? primary?.Profile.Handle;
        if (handle is not null && await db.UserProfiles.AnyAsync(x => x.WhiteLabelId == whiteLabelId && x.Handle == handle, ct))
        {
            if (requestedHandle is not null) return new(null, null, Results.Conflict(new { error = "handle_already_registered" }));
            handle = null;
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            if (!await MayCreateClientAsync(db, whiteLabelId, ct)) return new(null, null, RegistrationUnavailable());
            if (db.Database.IsRelational())
            {
                var current = await db.Accounts.FromSqlRaw(AccountLockSql, account.Id).AsNoTracking().SingleAsync(ct);
                if (current.IsBlocked || current.PasswordHash != account.PasswordHash) return new(null, null, Results.Unauthorized());
            }
            if (await ExistingAsync() is { } raced) return raced;
            var now = clock.GetUtcNow();
            var user = User.JoinWhiteLabel(account, whiteLabelId, handle ?? User.GeneratedHandle(Guid.NewGuid()), displayName, now);
            var registration = await StageNewUserAsync(user, null, db, configuration, now, ct);
            if (!registration.Succeeded) return new(null, null, RegistrationUnavailable());
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(user, registration.Wallet, null);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await ExistingAsync() is { } concurrent) return concurrent;
            if (requestedHandle is not null && await db.UserProfiles.AnyAsync(x => x.WhiteLabelId == whiteLabelId && x.Handle == requestedHandle, ct))
                return new(null, null, Results.Conflict(new { error = "handle_already_registered" }));
            throw;
        }
    }

    private static async Task<IResult> BeginGoogleAsync(string? returnUrl, string? source, string? intent, string? whiteLabel,
        HttpContext context, IAuthenticationSchemeProvider schemes)
    {
        // `intent` is accepted temporarily so already-rendered clients can finish a rolling deployment.
        // The protected source controls only the page that receives a safe error; it never controls
        // whether the provider identity may sign in or register.
        var safeSource = NormalizeGoogleSource(source ?? intent);
        var isLegacyIntentRequest = source is null && intent is not null;
        var whiteLabelId = ParseWhiteLabel(whiteLabel);
        // A previous provider callback may have left a short-lived external ticket behind. Starting a
        // new flow must never allow that ticket to satisfy this one, including after Google is disabled.
        await context.SignOutAsync(ExternalCookieScheme);
        if (await schemes.GetSchemeAsync(GoogleScheme) is null)
            return Results.Redirect(GoogleErrorLocation("google_not_configured", safeSource, whiteLabelId));

        var safeReturnUrl = NormalizeReturnUrl(returnUrl);
        var flowId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var properties = new AuthenticationProperties
        {
            RedirectUri = $"{GooglePathPrefix}/complete?flowId={flowId}"
        };
        properties.Items[GoogleFlowIdProperty] = flowId;
        properties.Items[GoogleReturnUrlProperty] = safeReturnUrl;
        properties.Items[GoogleWhiteLabelProperty] = whiteLabelId.ToString();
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
            var whiteLabelId = ParseWhiteLabel(GetAuthenticationProperty(externalResult.Properties, GoogleWhiteLabelProperty));
            string Error(string code) => GoogleErrorLocation(code, googleSource, whiteLabelId);
            var ticketFlowId = GetAuthenticationProperty(externalResult.Properties, GoogleFlowIdProperty);
            if (!FlowIdsMatch(flowId, ticketFlowId))
                return Results.Redirect(Error(OAuthFailedError));
            if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, cancellationToken))
                return Results.Redirect(GoogleErrorLocation("white_label_unavailable", googleSource));

            var principal = externalResult.Principal;
            var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier)?.Trim();
            var email = principal.FindFirstValue(ClaimTypes.Email)?.Trim();
            var emailVerified = bool.TryParse(principal.FindFirstValue(GoogleEmailVerifiedClaim), out var verified) && verified;
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255 ||
                string.IsNullOrWhiteSpace(email) || email.Length > 320 || email.IndexOf('@') <= 0)
                return Results.Redirect(Error(OAuthFailedError));
            if (!emailVerified)
                return Results.Redirect(Error("email_not_verified"));

            var normalizedEmail = email.ToUpperInvariant();
            if (await db.Users.AsNoTracking().AnyAsync(
                    x => x.NormalizedEmail == normalizedEmail && x.Role == UserRole.Admin, cancellationToken))
                return Results.Redirect(Error("admin_link_forbidden"));

            var externalLogin = await db.UserExternalLogins.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Provider == GoogleProvider && x.ProviderSubject == subject, cancellationToken);
            User? user;
            Account? account;
            if (externalLogin is not null)
            {
                var linked = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == externalLogin.UserId, cancellationToken);
                account = linked is null ? null : await db.Accounts.SingleOrDefaultAsync(x => x.Id == linked.AccountId, cancellationToken);
                if (linked is null || account is null)
                    return Results.Redirect(Error(OAuthFailedError));
                if (account.IsBlocked) return Results.Redirect(Error("account_blocked"));
                // The verified provider identity proves ownership of the account, so a missing client on this white
                // label is created directly, exactly like a first Google sign-in would.
                var ensured = await EnsureClientAsync(account, whiteLabelId, null, null, db, configuration, clock, cancellationToken);
                if (ensured.Error is not null) return Results.Redirect(Error("registration_unavailable"));
                user = ensured.User!;
            }
            else
            {
                // A cached pre-universal login page promised sign-in only and did not collect the
                // registration acknowledgement. Preserve that promise while its protected flow expires.
                if (IsLegacyLoginOnly(externalResult.Properties))
                    return Results.Redirect(Error("google_account_not_found"));

                try
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                    if (!await MayCreateClientAsync(db, whiteLabelId, cancellationToken)) return Results.Redirect(Error("registration_unavailable"));
                    var now = clock.GetUtcNow();
                    account = Account.CreateExternal(email, now);
                    user = User.RegisterNew(account, whiteLabelId, User.GeneratedHandle(account.Id), GetGoogleDisplayName(principal, email), now);
                    var picture = NormalizeGooglePicture(principal.FindFirstValue(GooglePictureClaim));
                    if (picture is not null)
                        user.Profile.Update(user.Profile.Bio, picture, user.Profile.IsPublic, now);
                    var login = UserExternalLogin.Create(user.Id, GoogleProvider, subject, now);
                    var registration = await StageNewUserAsync(user, login, db, configuration, now, cancellationToken);
                    if (!registration.Succeeded)
                        return Results.Redirect(Error("registration_unavailable"));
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
                    if (concurrentLogin is null)
                    {
                        var concurrentAdmin = await db.Users.AsNoTracking().AnyAsync(
                            x => x.NormalizedEmail == normalizedEmail && x.Role == UserRole.Admin,
                            cancellationToken);
                        if (!concurrentAdmin) throw;
                        return Results.Redirect(Error("admin_link_forbidden"));
                    }
                    var linked = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == concurrentLogin.UserId, cancellationToken);
                    account = linked is null ? null : await db.Accounts.SingleOrDefaultAsync(x => x.Id == linked.AccountId, cancellationToken);
                    if (linked is null || account is null)
                        return Results.Redirect(Error(OAuthFailedError));
                    var ensured = await EnsureClientAsync(account, whiteLabelId, null, null, db, configuration, clock, cancellationToken);
                    if (ensured.Error is not null) return Results.Redirect(Error("registration_unavailable"));
                    user = ensured.User!;
                }
            }

            if (user.Role == UserRole.Admin)
                return Results.Redirect(Error("admin_link_forbidden"));
            if (user.IsBlocked || account.IsBlocked)
                return Results.Redirect(Error("account_blocked"));

            await SignInAsync(context, user, account);
            var safeReturnUrl = GetAuthenticationProperty(externalResult.Properties, GoogleReturnUrlProperty);
            return Results.Redirect(NormalizeReturnUrl(safeReturnUrl));
        }
        finally
        {
            await context.SignOutAsync(ExternalCookieScheme);
        }
    }

    private static async Task<bool> MayCreateClientAsync(PredictionMarketDbContext db, Guid brandId, CancellationToken ct)
    {
        if (!await PlatformSafetyGate.CanProvisionAsync(db, ct)) return false;
        if (brandId == WhiteLabel.PlatformId) return true;
        var labels = db.Database.IsNpgsql()
            ? db.WhiteLabels.FromSqlInterpolated($"SELECT * FROM whitelabels WHERE \"Id\" = {brandId} FOR SHARE")
            : db.WhiteLabels.Where(x => x.Id == brandId);
        var label = await labels.AsNoTracking().SingleOrDefaultAsync(ct);
        return label is { Status: WhiteLabelStatus.Active, DisabledAt: null };
    }

    private static async Task<NewUserRegistration> StageNewUserAsync(User user, UserExternalLogin? externalLogin,
        PredictionMarketDbContext db, IConfiguration configuration, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var wallet = WalletAccount.CreateUser(user.Id, now);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        if (externalLogin is not null) db.UserExternalLogins.Add(externalLogin);

        // Welcome grants mutate the shared treasury projection. Lock it before checking funds so concurrent
        // registrations cannot both debit the same pre-grant balance and overwrite each other's update. Every
        // client receives the grant, including a further client of an existing account (ADR 0004).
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

    private static IResult WhiteLabelUnavailable() => Results.NotFound(new { error = "white_label_unavailable" });

    private static Guid ParseWhiteLabel(string? value) =>
        Guid.TryParse(value, out var id) && id != Guid.Empty ? id : WhiteLabel.PlatformId;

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

    internal static string GoogleErrorLocation(string errorCode, string? source = null, Guid? whiteLabelId = null)
    {
        var page = string.Equals(source, GoogleRegisterSource, StringComparison.Ordinal) ? "/register" : "/login";
        return $"{WhiteLabelContext.BrandPath(whiteLabelId ?? WhiteLabel.PlatformId, page)}?oauth_error={Uri.EscapeDataString(errorCode)}";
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

    private static async Task SignInAsync(HttpContext context, User user, Account account)
    {
        var sessionId = await ClientSessionTracking.StartAsync(context, user);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.Profile.DisplayName), new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(AuthPolicies.SuperAdminClaim, user.IsSuperAdmin ? "true" : "false"),
            new Claim(CredentialVersionClaim, CredentialVersion(account)),
            new Claim(WhiteLabelClaim, user.WhiteLabelId.ToString()),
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
        var row = await (from user in db.Users.AsNoTracking()
                         join account in db.Accounts.AsNoTracking() on user.AccountId equals account.Id
                         where user.Id == id
                         select new
                         {
                             user.Id, user.Role, user.IsSuperAdmin, user.IsBlocked, user.WhiteLabelId, user.PasswordLoginEnabled,
                             AccountId = account.Id, account.PasswordHash, AccountBlocked = account.IsBlocked
                         }).SingleOrDefaultAsync();
        var credentialVersion = ReadCredentialVersion(context.Principal);
        var deactivated = false;
        if (row is not null && row.WhiteLabelId != WhiteLabel.PlatformId)
        {
            var state = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == row.WhiteLabelId)
                .Select(x => new { x.Status, x.DisabledAt }).SingleOrDefaultAsync();
            deactivated = state is null || WhiteLabel.IsDeactivatedState(state.Status, state.DisabledAt);
        }
        if (row is null || row.IsBlocked || row.AccountBlocked || deactivated ||
            context.Principal?.FindFirstValue(ClaimTypes.Role) != row.Role.ToString() ||
            (context.Principal?.FindFirstValue(AuthPolicies.SuperAdminClaim) == "true") != row.IsSuperAdmin ||
            !CredentialVersionMatches(row.PasswordHash, row.AccountId, credentialVersion))
        {
            context.RejectPrincipal(); await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // A session belongs to one white label. On a request made for another one it is ignored, not destroyed:
        // the visitor is anonymous there and keeps the session on its own white label.
        if (WhiteLabelContext.Requested(context.HttpContext) is { } requested && requested != row.WhiteLabelId)
        {
            context.RejectPrincipal();
            return;
        }

        if (AdoptLegacyCredentialVersion(context.Principal) is { } adopted)
        {
            context.ReplacePrincipal(adopted);
            context.ShouldRenew = true;
        }
        if (!await ClientSessionTracking.ValidateAsync(context, row.Id, row.PasswordLoginEnabled))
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

    /// <summary>
    /// A digest of the account's credentials. A password change bumps it for every client of the account. An
    /// upgraded account keeps its client's ID, so sessions issued before the account split remain valid.
    /// </summary>
    internal static string CredentialVersion(Account account) => CredentialVersion(account.PasswordHash, account.Id);

    internal static string CredentialVersion(string? passwordHash, Guid accountId)
    {
        var credentialMaterial = passwordHash ?? $"external:{accountId:N}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentialMaterial)));
    }

    internal static bool CredentialVersionMatches(Account account, string? candidate) =>
        CredentialVersionMatches(account.PasswordHash, account.Id, candidate);

    internal static bool CredentialVersionMatches(string? passwordHash, Guid accountId, string? candidate)
    {
        var expected = CredentialVersion(passwordHash, accountId);
        return candidate is { Length: 64 } && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(candidate));
    }

    internal static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length is < 10 or > 256 || !password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit) || !password.Any(c => !char.IsLetterOrDigit(c)))
            throw new DomainException("Password must contain at least 10 characters, upper and lower case letters, a number and a symbol.");
    }

    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new UnauthorizedAccessException("User claim is missing.");

    private static AuthenticatedUserResponse ToResponse(User user, WalletAccount wallet) =>
        new(user.Id, user.Email, user.Profile.Handle, user.Profile.DisplayName, user.Profile.AvatarUrl, user.Profile.Bio,
            user.Profile.IsPublic, user.Role, wallet.Id, wallet.AvailableAtoms, wallet.ReservedAtoms,
            MarketConstants.AtomsToVusd(wallet.AvailableAtoms), MarketConstants.AtomsToVusd(wallet.ReservedAtoms), user.IsSuperAdmin,
            user.WhiteLabelId);

    private sealed record NewUserRegistration(bool Succeeded, WalletAccount? Wallet);
}

public sealed record RegisterRequest(string Email, string Handle, string DisplayName, string Password);
public sealed record LoginRequest(string Email, string Password);
public sealed record JoinRequest(string Email, string Password, string? Handle = null, string? DisplayName = null);
public sealed record AuthenticatedUserResponse(Guid Id, string Email, string Handle, string DisplayName, string? AvatarUrl,
    string? Bio, bool IsPublic, UserRole Role, Guid WalletId, long AvailableAtoms, long ReservedAtoms,
    decimal AvailableVusd, decimal ReservedVusd, bool IsSuperAdmin = false, Guid? WhiteLabelId = null);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
