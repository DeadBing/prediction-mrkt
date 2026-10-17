using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PredictionMarket.Api.Tests;

public sealed class AuthenticationBoundaryTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    public AuthenticationBoundaryTests(WebApplicationFactory<Program> factory) => _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Live_health_is_public()
    {
        var response = await _client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Me_requires_cookie_authentication()
    {
        var response = await _client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Browser_can_bootstrap_csrf_token()
    {
        var response = await _client.GetAsync("/api/auth/csrf");
        var body = await response.Content.ReadFromJsonAsync<CsrfResponse>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(body?.Token));
        Assert.Contains(response.Headers, x => x.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Private_account_read_models_require_authentication()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/account/wallet")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/account/portfolio")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/account/fills")).StatusCode);
    }

    /// <summary>
    /// Reads of a served brand are public, but every white-label write claims a host or repaints a live site, so all
    /// of them sit behind the admin role. Authorization runs before antiforgery, so an anonymous caller is refused
    /// without ever reaching the database.
    /// </summary>
    [Fact]
    public async Task White_label_administration_requires_authentication()
    {
        var tenantId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/admin/whitelabels")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/admin/whitelabels",
            new { slug = "partner-one", name = "Partner one" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PutAsJsonAsync($"/api/admin/whitelabels/{tenantId}",
            new { name = "Partner one", status = "Active" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync(
            $"/api/admin/whitelabels/{tenantId}/colorschemes", new { mode = "Dark", name = "Partner dark" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync($"/api/admin/whitelabels/{tenantId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.PostAsJsonAsync($"/api/admin/whitelabels/{tenantId}/disable", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.PostAsJsonAsync($"/api/admin/whitelabels/{tenantId}/enable", new { })).StatusCode);
        using var upload = new MultipartFormDataContent { { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]), "file", "logo.png" } };
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _client.PostAsync($"/api/admin/whitelabels/{tenantId}/media/logo", upload)).StatusCode);
    }

    /// <summary>
    /// The stylesheet route is reachable without a session, and its literal <c>.css</c> segment routes. An
    /// unparsable mode is refused before the tenant is looked up, so this asserts routing and public access without
    /// depending on database state.
    /// </summary>
    [Fact]
    public async Task The_white_label_stylesheet_route_is_public_and_validates_its_mode()
    {
        var response = await _client.GetAsync("/api/whitelabels/partner-one/theme.css?mode=sepia");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("unknown_colorscheme_mode", body.GetProperty("error").GetString());
    }

    private sealed record CsrfResponse(string Token, string Header);
}
