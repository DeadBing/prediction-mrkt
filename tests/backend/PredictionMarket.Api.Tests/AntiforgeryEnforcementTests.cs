using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PredictionMarket.Api.Tests;

public sealed class AntiforgeryEnforcementTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public AntiforgeryEnforcementTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Mutation_without_an_antiforgery_token_is_rejected_before_the_handler_runs()
    {
        using var client = _factory.CreateDefaultClient(new CookieHandler());
        await client.GetAsync("/api/auth/csrf");

        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = "nobody@example.com", password = "Not-The-Password-1!" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AntiforgeryEndpointExtensions.InvalidTokenError, await ReadErrorAsync(response));
    }

    [Fact]
    public async Task Mutation_from_a_foreign_origin_without_a_token_is_rejected()
    {
        using var client = _factory.CreateDefaultClient(new CookieHandler());
        await client.GetAsync("/api/auth/csrf");

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.com", password = "Not-The-Password-1!" })
        };
        request.Headers.Add("Origin", "https://evil.example");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AntiforgeryEndpointExtensions.InvalidTokenError, await ReadErrorAsync(response));
    }

    [Fact]
    public async Task A_token_without_its_companion_cookie_is_rejected()
    {
        using var bootstrapClient = _factory.CreateDefaultClient(new CookieHandler());
        var token = await BootstrapTokenAsync(bootstrapClient);

        // A fresh client keeps the request token but drops the antiforgery cookie.
        using var client = _factory.CreateDefaultClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.com", password = "Not-The-Password-1!" })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AntiforgeryEndpointExtensions.InvalidTokenError, await ReadErrorAsync(response));
    }

    [Fact]
    public async Task A_valid_token_passes_the_antiforgery_filter()
    {
        using var client = _factory.CreateDefaultClient(new CookieHandler());
        var token = await BootstrapTokenAsync(client);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.com", password = "Not-The-Password-1!" })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        var response = await client.SendAsync(request);

        // The request reaches the login handler, so the outcome depends on the credentials rather
        // than on antiforgery. Asserting the absence of the rejection keeps this test free of the database.
        Assert.NotEqual(AntiforgeryEndpointExtensions.InvalidTokenError, await ReadErrorAsync(response));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Every_mutating_verb_is_covered(string method)
    {
        // UseAntiforgery records a verdict only for the verbs it treats as form submissions, so DELETE
        // never gets one. This exercises RequireAntiforgery directly to keep that gap from reopening.
        using var host = await CreateProbeHostAsync();
        var client = host.GetTestClient();
        var (cookie, token) = await BootstrapProbeAsync(client);

        var withoutToken = new HttpRequestMessage(new HttpMethod(method), "/guarded");
        withoutToken.Headers.Add("Cookie", cookie);
        var rejected = await client.SendAsync(withoutToken);

        var withToken = new HttpRequestMessage(new HttpMethod(method), "/guarded");
        withToken.Headers.Add("Cookie", cookie);
        withToken.Headers.Add("X-CSRF-TOKEN", token);
        var accepted = await client.SendAsync(withToken);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(AntiforgeryEndpointExtensions.InvalidTokenError, await ReadErrorAsync(rejected));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task Antiforgery_cookie_is_secure_behind_the_gateway()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ReverseProxy:TrustAllForLocalGateway", "true"));
        using var client = factory.CreateDefaultClient();

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");
        request.Headers.Add("X-Forwarded-Proto", "https");
        var response = await client.SendAsync(request);

        var cookie = SetCookie(response, "prediction_market_csrf");
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Antiforgery_cookie_stays_usable_over_plain_http_for_local_development()
    {
        using var client = _factory.CreateDefaultClient();

        var response = await client.GetAsync("/api/auth/csrf");

        Assert.DoesNotContain("secure", SetCookie(response, "prediction_market_csrf"), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> BootstrapTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/csrf");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("token").GetString()!;
    }

    private static string SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith($"{name}=", StringComparison.Ordinal));

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<(string Cookie, string Token)> BootstrapProbeAsync(HttpClient client)
    {
        var response = await client.GetAsync("/csrf");
        var cookie = response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (cookie, json.RootElement.GetProperty("token").GetString()!);
    }

    private static Task<IHost> CreateProbeHostAsync() => new HostBuilder()
        .ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddAntiforgery(options =>
                {
                    options.HeaderName = "X-CSRF-TOKEN";
                    options.Cookie.Name = "prediction_market_csrf";
                    options.Cookie.SameSite = SameSiteMode.Lax;
                });
            });
            web.Configure(app =>
            {
                app.UseRouting();
                app.UseAntiforgery();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapGet("/csrf", (IAntiforgery antiforgery, HttpContext http) =>
                        Results.Ok(new { token = antiforgery.GetAndStoreTokens(http).RequestToken }));
                    endpoints.MapMethods("/guarded", ["POST", "PUT", "PATCH", "DELETE"], () => Results.Ok())
                        .RequireAntiforgery();
                });
            });
        })
        .StartAsync();

    private sealed class CookieHandler : DelegatingHandler
    {
        private readonly CookieContainer _cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var header = _cookies.GetCookieHeader(uri);
            if (!string.IsNullOrEmpty(header)) request.Headers.Add("Cookie", header);
            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var value in values) _cookies.SetCookies(uri, value);
            return response;
        }
    }
}

public sealed class MalformedRequestContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public MalformedRequestContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"email":123,"handle":"probe","displayName":"Probe","password":"Probe-Password-1!"}""")]
    [InlineData("")]
    public async Task Unreadable_request_bodies_are_client_errors_rather_than_server_errors(string body)
    {
        using var client = _factory.CreateDefaultClient();

        var response = await client.PostAsync("/api/auth/register", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Malformed request", json.RootElement.GetProperty("title").GetString());
    }
}
