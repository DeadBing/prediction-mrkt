using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class GoogleAuthenticationBoundaryTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public GoogleAuthenticationBoundaryTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Missing_google_credentials_return_to_login_with_a_safe_error_code()
    {
        using var client = Client(_factory);

        var response = await client.GetAsync("/api/auth/google/start?returnUrl=%2Fportfolio");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=google_not_configured", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Registration_source_errors_return_to_the_registration_page()
    {
        using var client = Client(_factory);

        var response = await client.GetAsync(
            "/api/auth/google/start?returnUrl=%2Fportfolio&source=register");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/register?oauth_error=google_not_configured", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Challenge_uses_the_canonical_public_origin_instead_of_the_request_host()
    {
        using var configuredFactory = ConfiguredFactory();
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/google/start?returnUrl=%2Fportfolio");
        request.Headers.Host = "attacker.example";

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        Assert.True(location.IsAbsoluteUri, location.OriginalString);
        Assert.Equal("accounts.google.com", location.Host);
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("google-client-id", query["client_id"].ToString());
        Assert.Equal("https://premarex.example/api/auth/google/callback", query["redirect_uri"].ToString());
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Contains("openid", query["scope"].ToString().Split(' '));
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.False(string.IsNullOrWhiteSpace(query["code_challenge"].ToString()));
        var protectedState = query["state"].ToString();
        Assert.False(string.IsNullOrWhiteSpace(protectedState));

        var googleOptions = configuredFactory.Services
            .GetRequiredService<IOptionsMonitor<GoogleOptions>>()
            .Get(AuthEndpoints.GoogleScheme);
        var state = Assert.IsType<AuthenticationProperties>(googleOptions.StateDataFormat.Unprotect(protectedState));
        Assert.Equal("/portfolio", state.Items[AuthEndpoints.GoogleReturnUrlProperty]);
        Assert.Equal(AuthEndpoints.GoogleLoginSource, state.Items[AuthEndpoints.GoogleSourceProperty]);
        var flowId = Assert.IsType<string>(state.Items[AuthEndpoints.GoogleFlowIdProperty]);
        Assert.Matches("^[0-9a-f]{32}$", flowId);
        Assert.Equal($"/api/auth/google/complete?flowId={flowId}", state.RedirectUri);

        var responseCookies = response.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(responseCookies, cookie =>
            cookie.StartsWith("prediction_market_external=;", StringComparison.Ordinal) &&
            cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        var correlationCookie = Assert.Single(responseCookies, cookie =>
            cookie.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal));
        Assert.Contains("samesite=none", correlationCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", correlationCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Registration_source_is_stored_inside_protected_oauth_state()
    {
        using var configuredFactory = ConfiguredFactory();
        using var client = Client(configuredFactory);

        var response = await client.GetAsync(
            "/api/auth/google/start?returnUrl=%2Fportfolio&source=register");

        var location = Assert.IsType<Uri>(response.Headers.Location);
        var protectedState = QueryHelpers.ParseQuery(location.Query)["state"].ToString();
        var googleOptions = configuredFactory.Services
            .GetRequiredService<IOptionsMonitor<GoogleOptions>>()
            .Get(AuthEndpoints.GoogleScheme);
        var state = Assert.IsType<AuthenticationProperties>(googleOptions.StateDataFormat.Unprotect(protectedState));
        Assert.Equal(AuthEndpoints.GoogleRegisterSource, state.Items[AuthEndpoints.GoogleSourceProperty]);
    }

    [Fact]
    public async Task Legacy_registration_intent_remains_an_error_routing_fallback_during_rollout()
    {
        using var client = Client(_factory);

        var response = await client.GetAsync(
            "/api/auth/google/start?returnUrl=%2Fportfolio&intent=register");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/register?oauth_error=google_not_configured", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Legacy_intent_is_kept_separate_from_the_universal_source_in_protected_state()
    {
        using var configuredFactory = ConfiguredFactory();
        using var client = Client(configuredFactory);

        var response = await client.GetAsync(
            "/api/auth/google/start?returnUrl=%2Fportfolio&intent=login");

        var location = Assert.IsType<Uri>(response.Headers.Location);
        var protectedState = QueryHelpers.ParseQuery(location.Query)["state"].ToString();
        var googleOptions = configuredFactory.Services
            .GetRequiredService<IOptionsMonitor<GoogleOptions>>()
            .Get(AuthEndpoints.GoogleScheme);
        var state = Assert.IsType<AuthenticationProperties>(googleOptions.StateDataFormat.Unprotect(protectedState));
        Assert.Equal(AuthEndpoints.GoogleLoginSource, state.Items[AuthEndpoints.LegacyGoogleIntentProperty]);
        Assert.False(state.Items.ContainsKey(AuthEndpoints.GoogleSourceProperty));
    }

    [Fact]
    public async Task Loopback_http_uses_a_lax_non_secure_correlation_cookie_for_local_development()
    {
        using var configuredFactory = ConfiguredFactory("http://localhost:8080");
        using var client = Client(configuredFactory);

        var response = await client.GetAsync("/api/auth/google/start?returnUrl=%2Fportfolio");

        var location = Assert.IsType<Uri>(response.Headers.Location);
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("http://localhost:8080/api/auth/google/callback", query["redirect_uri"].ToString());
        var correlationCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.StartsWith(".AspNetCore.Correlation.", StringComparison.Ordinal));
        Assert.Contains("samesite=lax", correlationCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(correlationCookie.Split(';'), part =>
            string.Equals(part.Trim(), "secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Completion_without_a_valid_external_cookie_fails_closed()
    {
        using var configuredFactory = ConfiguredFactory();
        using var client = Client(configuredFactory);

        var response = await client.GetAsync("/api/auth/google/complete?returnUrl=%2Fportfolio");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=oauth_failed", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Completion_is_disabled_when_google_credentials_are_not_configured()
    {
        using var client = Client(_factory);

        var response = await client.GetAsync("/api/auth/google/complete?returnUrl=%2Fportfolio");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=google_not_configured", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Valid_external_ticket_resolves_the_provider_subject_and_issues_the_app_session()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        var (userId, externalCookie, flowId) = await SeedExternalIdentityAsync(configuredFactory);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/portfolio", response.Headers.Location?.OriginalString);
        var responseCookies = response.Headers.GetValues("Set-Cookie").ToArray();
        var sessionCookie = Assert.Single(responseCookies, cookie =>
            cookie.StartsWith("prediction_market_session=", StringComparison.Ordinal));
        Assert.Contains(responseCookies, cookie =>
            cookie.StartsWith("prediction_market_external=;", StringComparison.Ordinal) &&
            cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));

        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        meRequest.Headers.Add("Cookie", sessionCookie[..sessionCookie.IndexOf(';')]);
        var meResponse = await client.SendAsync(meRequest);
        using var me = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        Assert.Equal(userId, me.RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task External_ticket_from_another_flow_is_rejected_and_deleted()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        var (_, externalCookie, _) = await SeedExternalIdentityAsync(configuredFactory);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/auth/google/complete?flowId=ffffffffffffffffffffffffffffffff");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=oauth_failed", response.Headers.Location?.OriginalString);
        var responseCookies = response.Headers.GetValues("Set-Cookie").ToArray();
        Assert.DoesNotContain(responseCookies, cookie =>
            cookie.StartsWith("prediction_market_session=", StringComparison.Ordinal));
        Assert.Contains(responseCookies, cookie =>
            cookie.StartsWith("prediction_market_external=;", StringComparison.Ordinal) &&
            cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Mapped_admin_is_rejected_even_when_the_provider_email_has_changed()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        var (_, externalCookie, flowId) = await SeedExternalIdentityAsync(
            configuredFactory,
            promoteToAdmin: true,
            claimEmail: "renamed@example.com");
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=admin_link_forbidden", response.Headers.Location?.OriginalString);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.StartsWith("prediction_market_session=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unknown_google_identity_reports_registration_unavailable_when_the_treasury_is_empty()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        var (externalCookie, flowId) = await CreateExternalCookieAsync(
            configuredFactory,
            AuthEndpoints.GoogleLoginSource);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=registration_unavailable", response.Headers.Location?.OriginalString);
        await using var scope = configuredFactory.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>().Users.ToListAsync());
    }

    [Fact]
    public async Task Cached_legacy_login_flow_does_not_create_an_unknown_google_identity()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        await SeedTreasuryAsync(configuredFactory);
        var (externalCookie, flowId) = await CreateExternalCookieAsync(
            configuredFactory,
            AuthEndpoints.GoogleLoginSource,
            useLegacyIntent: true);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?oauth_error=google_account_not_found", response.Headers.Location?.OriginalString);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.StartsWith("prediction_market_session=", StringComparison.Ordinal));
        await using var scope = configuredFactory.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>().Users.ToListAsync());
    }

    [Theory]
    [InlineData(AuthEndpoints.GoogleLoginSource)]
    [InlineData(AuthEndpoints.GoogleRegisterSource)]
    public async Task Unknown_google_identity_is_registered_from_either_originating_page(string source)
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        await SeedTreasuryAsync(configuredFactory);
        var (externalCookie, flowId) = await CreateExternalCookieAsync(configuredFactory, source);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/portfolio", response.Headers.Location?.OriginalString);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.StartsWith("prediction_market_session=", StringComparison.Ordinal));

        await using var scope = configuredFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var user = Assert.Single(await db.Users.Include(x => x.Profile).ToListAsync());
        Assert.False(user.PasswordLoginEnabled);
        Assert.Equal("unknown@example.com", user.Email);
        var login = Assert.Single(await db.UserExternalLogins.ToListAsync());
        Assert.Equal(user.Id, login.UserId);
        Assert.Equal("unknown-google-subject", login.ProviderSubject);
        var wallet = Assert.Single(await db.WalletAccounts.Where(x => x.OwnerUserId == user.Id).ToListAsync());
        Assert.Equal(DemoDataSeeder.GetWelcomeGrantAtoms(
            scope.ServiceProvider.GetRequiredService<IConfiguration>()), wallet.AvailableAtoms);
    }

    [Fact]
    public async Task Unknown_google_identity_does_not_auto_link_a_password_account_with_the_same_email()
    {
        using var configuredFactory = ConfiguredInMemoryFactory();
        var passwordUserId = await SeedTreasuryAndPasswordUserAsync(configuredFactory, "unknown@example.com");
        var (externalCookie, flowId) = await CreateExternalCookieAsync(
            configuredFactory,
            AuthEndpoints.GoogleLoginSource);
        using var client = Client(configuredFactory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/google/complete?flowId={flowId}");
        request.Headers.Add("Cookie", externalCookie);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using var scope = configuredFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var sameEmailUsers = await db.Users
            .Where(x => x.NormalizedEmail == "UNKNOWN@EXAMPLE.COM")
            .ToListAsync();
        Assert.Equal(2, sameEmailUsers.Count);
        Assert.Single(sameEmailUsers, x => x.Id == passwordUserId && x.PasswordLoginEnabled);
        var externalUser = Assert.Single(sameEmailUsers, x => !x.PasswordLoginEnabled);
        var login = Assert.Single(await db.UserExternalLogins.ToListAsync());
        Assert.Equal(externalUser.Id, login.UserId);
        Assert.NotEqual(passwordUserId, login.UserId);
    }

    [Theory]
    [InlineData(null, "/portfolio")]
    [InlineData("", "/portfolio")]
    [InlineData("https://evil.example", "/portfolio")]
    [InlineData("//evil.example", "/portfolio")]
    [InlineData("/\\evil.example", "/portfolio")]
    [InlineData("/markets/id/123?tab=book", "/markets/id/123?tab=book")]
    public void Return_url_accepts_only_local_relative_paths(string? candidate, string expected)
    {
        Assert.Equal(expected, AuthEndpoints.NormalizeReturnUrl(candidate));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdee", false)]
    [InlineData("not-a-flow", "not-a-flow", false)]
    [InlineData(null, "0123456789abcdef0123456789abcdef", false)]
    public void Completion_flow_id_must_match_the_protected_external_ticket(
        string? requestFlowId, string? ticketFlowId, bool expected)
    {
        Assert.Equal(expected, AuthEndpoints.FlowIdsMatch(requestFlowId, ticketFlowId));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) => factory.CreateClient(
        new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private WebApplicationFactory<Program> ConfiguredFactory(string publicUrl = "https://premarex.example") =>
        _factory.WithWebHostBuilder(builder => builder
        .UseSetting("Auth:Google:ClientId", "google-client-id")
        .UseSetting("Auth:Google:ClientSecret", "google-client-secret")
        .UseSetting("Auth:PublicUrl", publicUrl));

    private WebApplicationFactory<Program> ConfiguredInMemoryFactory()
    {
        var databaseName = $"google-auth-{Guid.NewGuid():N}";
        return ConfiguredFactory().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<PredictionMarketDbContext>();
            services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
            services.AddDbContext<PredictionMarketDbContext>(options => options
                .UseInMemoryDatabase(databaseName)
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        }));
    }

    private static async Task<(Guid UserId, string ExternalCookie, string FlowId)> SeedExternalIdentityAsync(
        WebApplicationFactory<Program> factory,
        bool promoteToAdmin = false,
        string claimEmail = "oauth-user@example.com")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var user = User.RegisterExternal("oauth-user@example.com", "OAuth User", now);
        db.Users.Add(user);
        // A client row of the previous release that held the administrator role (ADR 0004 keeps it on the row).
        if (promoteToAdmin) db.Entry(user).Property(x => x.Role).CurrentValue = UserRole.Admin;
        db.UserExternalLogins.Add(UserExternalLogin.Create(user.Id, AuthEndpoints.GoogleProvider, "google-subject", now));
        db.WalletAccounts.Add(WalletAccount.CreateUser(user.Id, now));
        await db.SaveChangesAsync();

        const string flowId = "0123456789abcdef0123456789abcdef";
        var properties = new AuthenticationProperties();
        properties.Items[AuthEndpoints.GoogleFlowIdProperty] = flowId;
        properties.Items[AuthEndpoints.GoogleReturnUrlProperty] = "/portfolio";
        properties.Items[AuthEndpoints.GoogleSourceProperty] = AuthEndpoints.GoogleLoginSource;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "google-subject"),
            new Claim(ClaimTypes.Email, claimEmail),
            new Claim(ClaimTypes.Name, "OAuth User"),
            new Claim(AuthEndpoints.GoogleEmailVerifiedClaim, bool.TrueString)
        ], AuthEndpoints.GoogleScheme));
        var ticket = new AuthenticationTicket(principal, properties, AuthEndpoints.ExternalCookieScheme);
        var externalOptions = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(AuthEndpoints.ExternalCookieScheme);
        var protectedTicket = externalOptions.TicketDataFormat.Protect(ticket);
        return (user.Id, $"{externalOptions.Cookie.Name}={protectedTicket}", flowId);
    }


    private static async Task<(string ExternalCookie, string FlowId)> CreateExternalCookieAsync(
        WebApplicationFactory<Program> factory,
        string source,
        bool useLegacyIntent = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        const string flowId = "0123456789abcdef0123456789abcdef";
        var properties = new AuthenticationProperties();
        properties.Items[AuthEndpoints.GoogleFlowIdProperty] = flowId;
        properties.Items[AuthEndpoints.GoogleReturnUrlProperty] = "/portfolio";
        properties.Items[useLegacyIntent
            ? AuthEndpoints.LegacyGoogleIntentProperty
            : AuthEndpoints.GoogleSourceProperty] = source;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "unknown-google-subject"),
            new Claim(ClaimTypes.Email, "unknown@example.com"),
            new Claim(ClaimTypes.Name, "Unknown User"),
            new Claim(AuthEndpoints.GoogleEmailVerifiedClaim, bool.TrueString)
        ], AuthEndpoints.GoogleScheme));
        var ticket = new AuthenticationTicket(principal, properties, AuthEndpoints.ExternalCookieScheme);
        var externalOptions = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(AuthEndpoints.ExternalCookieScheme);
        var protectedTicket = externalOptions.TicketDataFormat.Protect(ticket);
        return ($"{externalOptions.Cookie.Name}={protectedTicket}", flowId);
    }

    private static async Task SeedTreasuryAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Test treasury", now);
        treasury.Credit(DemoDataSeeder.GetTreasuryBootstrapAtoms(configuration), now);
        db.WalletAccounts.Add(treasury);
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> SeedTreasuryAndPasswordUserAsync(
        WebApplicationFactory<Program> factory,
        string email)
    {
        await SeedTreasuryAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var user = User.Register(email, "password_user", "Password User", now);
        user.SetPasswordHash("existing-password-hash", now);
        db.Users.Add(user);
        db.WalletAccounts.Add(WalletAccount.CreateUser(user.Id, now));
        await db.SaveChangesAsync();
        return user.Id;
    }
}
