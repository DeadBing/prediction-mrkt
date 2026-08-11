using System.Data;
using System.Security.Claims;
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
    public const string AuthRateLimit = "auth";
    public const string OrderRateLimit = "orders";
    public const string MediaRateLimit = "media";
    public const string HistoryRateLimit = "history";
}

public static class AuthEndpoints
{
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
        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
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
        if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalized, cancellationToken))
            return Results.Conflict(new { error = "email_already_registered" });
        if (await db.UserProfiles.AnyAsync(x => x.Handle == handle, cancellationToken))
            return Results.Conflict(new { error = "handle_already_registered" });

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var now = clock.GetUtcNow();
        var user = User.Register(request.Email, handle, request.DisplayName, now);
        user.SetPasswordHash(hasher.HashPassword(user, request.Password), now);
        var wallet = WalletAccount.CreateUser(user.Id, now);
        db.Users.Add(user); db.WalletAccounts.Add(wallet);

        // Welcome grants mutate the shared treasury projection. Lock it before checking funds so concurrent
        // registrations cannot both debit the same pre-grant balance and overwrite each other's update.
        var treasuryRows = await db.WalletAccounts.FromSqlRaw(TreasuryGrantLockSql)
            .ToListAsync(cancellationToken);
        var treasury = treasuryRows.SingleOrDefault();
        var welcomeGrantAtoms = DemoDataSeeder.GetWelcomeGrantAtoms(configuration);
        if (welcomeGrantAtoms > 0 && (treasury is null || treasury.AvailableAtoms < welcomeGrantAtoms))
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Registration is temporarily unavailable", detail: "Welcome grant treasury is not funded.");
        if (welcomeGrantAtoms > 0)
        {
            treasury!.Debit(welcomeGrantAtoms, now);
            wallet.Credit(welcomeGrantAtoms, now);
            var grantKey = WelcomeGrantIdempotencyKey(user.Id);
            var journal = LedgerJournal.Create(LedgerJournalType.Grant, grantKey, grantKey, now)
                .Add(treasury.Id, LedgerBucket.Available, -welcomeGrantAtoms)
                .Add(wallet.Id, LedgerBucket.Available, welcomeGrantAtoms);
            journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
        }
        await db.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
        await SignInAsync(context, user);
        return Results.Created("/api/auth/me", ToResponse(user, wallet));
    }

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, PredictionMarketDbContext db,
        IPasswordHasher<User> hasher, TimeProvider clock, CancellationToken cancellationToken)
    {
        var normalized = request.Email.Trim().ToUpperInvariant();
        var user = await db.Users.Include(x => x.Profile).SingleOrDefaultAsync(x => x.NormalizedEmail == normalized, cancellationToken);
        if (user is null || user.IsBlocked) return Results.Unauthorized();
        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed) return Results.Unauthorized();
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.SetPasswordHash(hasher.HashPassword(user, request.Password), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
        }
        await SignInAsync(context, user);
        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.OwnerUserId == user.Id, cancellationToken);
        return Results.Ok(ToResponse(user, wallet));
    }

    private static Task SignInAsync(HttpContext context, User user)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.Profile.DisplayName), new Claim(ClaimTypes.Role, user.Role.ToString())
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties
        { IsPersistent = true, AllowRefresh = true, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) });
    }

    public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) { context.RejectPrincipal(); return; }
        var db = context.HttpContext.RequestServices.GetRequiredService<PredictionMarketDbContext>();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (user is null || user.IsBlocked || context.Principal?.FindFirstValue(ClaimTypes.Role) != user.Role.ToString())
        {
            context.RejectPrincipal(); await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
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
            MarketConstants.AtomsToVusd(wallet.AvailableAtoms), MarketConstants.AtomsToVusd(wallet.ReservedAtoms));
}

public sealed record RegisterRequest(string Email, string Handle, string DisplayName, string Password);
public sealed record LoginRequest(string Email, string Password);
public sealed record AuthenticatedUserResponse(Guid Id, string Email, string Handle, string DisplayName, string? AvatarUrl,
    string? Bio, bool IsPublic, UserRole Role, Guid WalletId, long AvailableAtoms, long ReservedAtoms,
    decimal AvailableVusd, decimal ReservedVusd);
