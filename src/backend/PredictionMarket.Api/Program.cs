using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using PredictionMarket.Api;
using PredictionMarket.Api.Realtime;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Infrastructure;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
var validateSeedConfigurationOnly = args.Contains("--validate-seed-config", StringComparer.OrdinalIgnoreCase);
var migrateOnly = args.Contains("--migrate-only", StringComparer.OrdinalIgnoreCase);
var schemaStatusOnly = args.Contains("--schema-status", StringComparer.OrdinalIgnoreCase);
if (validateSeedConfigurationOnly || migrateOnly)
{
    try
    {
        DemoDataSeeder.ValidateConfiguration(builder.Configuration);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Seed configuration is invalid: {error.Message}");
        Environment.ExitCode = 1;
        return;
    }
    if (validateSeedConfigurationOnly)
    {
        Console.WriteLine("Seed configuration is valid.");
        return;
    }
}
var googleAuth = GoogleAuthSettings.FromConfiguration(builder.Configuration);
var requireSecureCookies = builder.Environment.IsProduction() ||
    (Uri.TryCreate(builder.Configuration["Auth:PublicUrl"], UriKind.Absolute, out var publicUri) && publicUri.Scheme == Uri.UriSchemeHttps);
var securePolicy = requireSecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.AddHealthChecks();
builder.Services.AddPredictionMarketInfrastructure(builder.Configuration);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
var realtime = builder.Services.AddSignalR().AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
if (builder.Configuration.GetConnectionString("SignalR") is { Length: > 0 } redis)
    realtime.AddStackExchangeRedis(redis, options =>
        options.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("premarex-signalr"));
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("prediction-market");
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    Directory.CreateDirectory(dataProtectionKeysPath);
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // The application is reached through exactly one gateway hop. nginx overwrites X-Forwarded-For
    // with its direct peer address so a browser-supplied forwarding chain cannot bypass IP limits.
    options.ForwardLimit = 1;
    if (builder.Configuration["ReverseProxy:GatewayAddress"] is { Length: > 0 } address)
        options.KnownProxies.Add(System.Net.IPAddress.Parse(address));
});
builder.Services.AddSingleton<PasswordAttempts>();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.AddScoped<IPasswordHasher<AdminAccount>, PasswordHasher<AdminAccount>>();
// Every /api/admin request authenticates with the administrator cookie and every other request with the client
// cookie (ADR 0004). A client session therefore never reaches an administrator endpoint, and the antiforgery token
// of each surface is bound to its own identity.
const string RequestScheme = "PremarexRequest";
var authentication = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = RequestScheme;
    options.DefaultChallengeScheme = RequestScheme;
    options.DefaultForbidScheme = RequestScheme;
}).AddPolicyScheme(RequestScheme, "Client or administrator session", options =>
    options.ForwardDefaultSelector = context => context.Request.Path.StartsWithSegments(AdminAuth.PathPrefix)
        ? AdminAuth.Scheme
        : CookieAuthenticationDefaults.AuthenticationScheme)
.AddCookie(AdminAuth.Scheme, options =>
{
    options.Cookie.Name = AdminAuth.CookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = securePolicy;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = AdminAuthEndpoints.ValidateCookieAsync;
}).AddCookie(options =>
{
    options.Cookie.Name = "prediction_market_session";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = securePolicy;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = AuthEndpoints.ValidateCookieAsync;
}).AddCookie(AuthEndpoints.ExternalCookieScheme, options =>
{
    options.Cookie.Name = "prediction_market_external";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.Path = AuthEndpoints.GooglePathPrefix;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = securePolicy;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
    options.SlidingExpiration = false;
});
if (googleAuth.Enabled)
{
    authentication.AddGoogle(AuthEndpoints.GoogleScheme, options =>
    {
        options.SignInScheme = AuthEndpoints.ExternalCookieScheme;
        options.ClientId = googleAuth.ClientId!;
        options.ClientSecret = googleAuth.ClientSecret!;
        options.CallbackPath = AuthEndpoints.GoogleCallbackPath;
        options.SaveTokens = false;
        if (googleAuth.PublicOrigin!.Scheme == Uri.UriSchemeHttp)
        {
            // Google returns with a top-level GET, so Lax is sufficient for loopback HTTP development.
            // Production origins are HTTPS-only and retain the handler's Secure + SameSite=None defaults.
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        }
        options.UserInformationEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.ClaimActions.Clear();
        options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
        options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
        options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
        options.ClaimActions.MapJsonKey(AuthEndpoints.GoogleEmailVerifiedClaim, "email_verified", ClaimValueTypes.Boolean);
        options.ClaimActions.MapJsonKey(AuthEndpoints.GooglePictureClaim, "picture");
        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            var source = AuthEndpoints.GetGoogleSource(context.Properties);
            context.Response.Redirect(AuthEndpoints.GoogleErrorLocation(AuthEndpoints.OAuthFailedError, source));
            return Task.CompletedTask;
        };
    });
}
var authorization = builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthPolicies.User, policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.User), nameof(UserRole.Admin)))
    .AddPolicy(AuthPolicies.Admin, policy => policy.RequireAuthenticatedUser().RequireClaim(AdminAuth.AdminClaim, "true"))
    .AddPolicy(AuthPolicies.SuperAdmin, policy => policy.RequireAuthenticatedUser().RequireClaim(AdminAuth.AdminClaim, "true")
        .RequireClaim(AuthPolicies.SuperAdminClaim, "true"));
foreach (var permission in AdminPermissions.All)
    authorization.AddPolicy(AdminAuth.PermissionPolicy(permission), policy => policy.RequireAuthenticatedUser()
        .RequireClaim(AdminAuth.AdminClaim, "true").RequireClaim(AdminAuth.PermissionClaim, permission));
builder.Services.AddAntiforgery(options => { options.HeaderName = "X-CSRF-TOKEN"; options.Cookie.Name = "prediction_market_csrf"; options.Cookie.SecurePolicy = securePolicy; options.Cookie.SameSite = SameSiteMode.Lax; });
var corsEnabled = builder.Configuration.GetValue("Cors:Enabled", true);
if (corsEnabled)
{
    var allowedOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:3000", "http://localhost:3001"];
    builder.Services.AddCors(options => options.AddPolicy("browser", policy => policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
}
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AuthPolicies.RealtimeRateLimit, context => RateLimitPartition.GetTokenBucketLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 120, TokensPerPeriod = 60, ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 0, AutoReplenishment = true
        }));
    options.AddPolicy(AuthPolicies.AuthRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy(AuthPolicies.OrderRateLimit, context => RateLimitPartition.GetTokenBucketLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 60,
            TokensPerPeriod = 60,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy(AuthPolicies.MediaRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy(AuthPolicies.HistoryRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    // The brand constructor writes rows from a public-facing page. Generous enough for a participant who saves after
    // every colour change, tight enough that the page is not a row-growth path.
    options.AddPolicy(AuthPolicies.WhiteLabelRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.AddScoped<DemoDataSeeder>();
builder.Services.AddHostedService<RealtimeOutboxPublisher>();
builder.Services.AddHostedService<ClientRiskBackgroundService>();
builder.Services.AddHostedService<MediaRetentionService>();
builder.Services.AddHostedService<WhiteLabelDeactivationService>();
builder.Services.AddSingleton<ILiveReferenceQuoteSink, SignalRLiveReferenceQuoteSink>();
builder.Services.AddHostedService<PostgresLiveReferenceQuoteListener>();

var app = builder.Build();

if (schemaStatusOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
    var known = db.Database.GetMigrations().ToArray();
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
    if (!applied.SequenceEqual(known.Take(applied.Length), StringComparer.Ordinal))
    {
        Console.Error.WriteLine("Applied database migrations diverge from this release.");
        Environment.ExitCode = 1;
        return;
    }
    // The backup process uses the Compose database account, while this connection comes from DATABASE_URL.
    // Identify the live postmaster and the database within that cluster before allowing a cutover.
    if (applied.Length < known.Length)
    {
        var databaseIdentity = await db.Database.SqlQueryRaw<string>("""
            SELECT system_identifier::text || '/' || oid::text || '/' ||
                   (extract(epoch from pg_postmaster_start_time()) * 1000000)::bigint::text AS "Value"
            FROM pg_control_system(), pg_database WHERE datname = current_database()
            """).SingleAsync();
        Console.WriteLine($"PREMAREX_DATABASE={databaseIdentity}");
    }
    Console.WriteLine(applied.Length == known.Length ? "PREMAREX_SCHEMA=current" : "PREMAREX_SCHEMA=pending");
    return;
}

if (migrateOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
    await TenancyUpgrade.MigrateAsync(db);
    if (builder.Configuration.GetValue("Seed:Enabled", false)) await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
    return;
}

app.UseForwardedHeaders();
if (googleAuth.Enabled)
{
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments(AuthEndpoints.GooglePathPrefix))
            googleAuth.ApplyPublicOrigin(context);
        await next();
    });
}
app.UseExceptionHandler();
if (corsEnabled) app.UseCors("browser");
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();
app.MapAuthEndpoints();
app.MapAdminAuthEndpoints();
app.MapAdministratorEndpoints();
app.MapAccountEndpoints();
app.MapProfileEndpoints();
app.MapMediaEndpoints();
app.MapPublicCatalogEndpoints();
app.MapWhiteLabelEndpoints();
app.MapPredictionMarketEndpoints();
app.MapDisputeEndpoints();
app.MapAdminEndpoints();
app.MapAdminReadEndpoints();
app.MapMarketMakingEndpoints();
app.MapTradingFeeEndpoints();
app.MapClientOperationsEndpoints();
app.MapResolutionCorrectionEndpoints();
app.MapHub<MarketHub>("/hubs/market", options => options.CloseOnAuthenticationExpiration = true)
    .RequireRateLimiting(AuthPolicies.RealtimeRateLimit);
app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" })).ExcludeFromDescription();
app.MapGet("/health/ready", async (PredictionMarketDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "PostgreSQL is unavailable"))
    .ExcludeFromDescription();

await app.RunAsync();

public partial class Program;

namespace PredictionMarket.Api
{
    public sealed class DomainExceptionHandler(ILogger<DomainExceptionHandler> logger) : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
        {
            if (exception is not DomainException) return false;
            if (exception.Message == "market_not_available")
            {
                await Results.Conflict(new { error = exception.Message }).ExecuteAsync(context);
                return true;
            }
            logger.LogWarning(exception, "Domain command was rejected");
            var status = exception.Message is "group_review_closed" or "group_review_changed" or "football_protocol_closed" or "football_protocol_required" or "second_admin_required" or "trading_fee_profile_changed" or "Client order id is already used by a different order request."
                ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
            context.Response.StatusCode = status;
            await Results.Problem(statusCode: status, title: "Command rejected", detail: exception.Message)
                .ExecuteAsync(context);
            return true;
        }
    }
}
