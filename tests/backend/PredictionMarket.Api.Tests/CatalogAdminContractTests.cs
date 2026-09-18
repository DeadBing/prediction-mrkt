using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class CatalogAdminContractTests
{
    private const string Password = "Test-only-password-943!";

    [Fact]
    public async Task An_admin_creates_a_category_with_an_optional_subcategory_and_binds_an_event()
    {
        await using var host = await Host.CreateAsync();
        using var client = host.Client();
        await LoginAsync(client, (await host.SeedAdminAsync()).Email);

        var created = await client.PostAsJsonAsync("/api/admin/categories", new
        {
            title = "Natural",
            subcategoryTitle = "Weather"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var categoryId = createdBody.GetProperty("id").GetGuid();
        var weatherId = createdBody.GetProperty("subcategoryId").GetGuid();

        var earthquakes = await client.PostAsJsonAsync($"/api/admin/categories/{categoryId}/subcategories", new { title = "Earthquakes" });
        Assert.Equal(HttpStatusCode.Created, earthquakes.StatusCode);

        var catalog = await client.GetFromJsonAsync<JsonElement>("/api/admin/categories");
        var natural = catalog.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == categoryId);
        Assert.Equal("natural", natural.GetProperty("slug").GetString());
        Assert.Equal(2, natural.GetProperty("subcategories").GetArrayLength());

        var duplicate = await client.PostAsJsonAsync("/api/admin/categories", new { title = "Natural" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("category_slug_taken", (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var sports = await client.PostAsJsonAsync("/api/admin/categories", new { title = "Sports" });
        var sportsId = (await sports.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var mismatch = await client.PostAsJsonAsync("/api/admin/events", new
        {
            categoryId = sportsId,
            subcategoryId = weatherId,
            slug = "mci-liv",
            title = "Manchester City vs Liverpool",
            description = (string?)null,
            imageUrl = (string?)null,
            startsAt = (DateTimeOffset?)null
        });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Equal("subcategory_category_mismatch", (await mismatch.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var createdEvent = await client.PostAsJsonAsync("/api/admin/events", new
        {
            categoryId,
            subcategoryId = weatherId,
            slug = "london-20260920",
            title = "Temperature in London — September 20",
            description = (string?)null,
            imageUrl = (string?)null,
            startsAt = (DateTimeOffset?)null
        });
        Assert.Equal(HttpStatusCode.Created, createdEvent.StatusCode);
        var eventId = (await createdEvent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var adminEvent = await client.GetFromJsonAsync<JsonElement>($"/api/admin/events/{eventId}");
        Assert.Equal("Weather", adminEvent.GetProperty("subcategory").GetString());
        Assert.Equal(weatherId, adminEvent.GetProperty("subcategoryId").GetGuid());

        var publicEvent = await client.GetFromJsonAsync<JsonElement>($"/api/events/{eventId}");
        Assert.Equal(weatherId, publicEvent.GetProperty("subcategoryId").GetGuid());
    }

    [Fact]
    public async Task Category_mutations_require_admin_authentication_and_csrf()
    {
        await using var host = await Host.CreateAsync();
        var admin = await host.SeedAdminAsync();
        var user = await host.SeedUserAsync();
        using var anonymous = host.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/admin/categories", new { title = "Sports" })).StatusCode);
        using var participant = host.Client();
        await LoginAsync(participant, user.Email);
        Assert.Equal(HttpStatusCode.Forbidden, (await participant.PostAsJsonAsync("/api/admin/categories", new { title = "Sports" })).StatusCode);
        using var actor = host.Client();
        await LoginAsync(actor, admin.Email);
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var rejected = await actor.PostAsJsonAsync("/api/admin/categories", new { title = "Sports" });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("csrf_validation_failed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(false, true, true, "category_inactive")]
    [InlineData(false, true, false, "category_inactive")]
    [InlineData(true, false, true, "subcategory_inactive")]
    [InlineData(true, false, false, null)]
    [InlineData(true, true, true, null)]
    public async Task Event_creation_rechecks_active_catalog_membership(
        bool categoryActive, bool childActive, bool assignChild, string? error)
    {
        await using var host = await Host.CreateAsync();
        using var client = host.Client();
        await LoginAsync(client, (await host.SeedAdminAsync()).Email);
        var created = await client.PostAsJsonAsync("/api/admin/categories", new { title = "Natural", subcategoryTitle = "Weather" });
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var categoryId = body.GetProperty("id").GetGuid();
        var childId = body.GetProperty("subcategoryId").GetGuid();
        // An operator can deactivate a row after another admin has loaded the wizard.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/admin/categories/{categoryId}",
            new { title = "Natural", isActive = categoryActive })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/admin/categories/{categoryId}/subcategories/{childId}",
            new { title = "Weather", isActive = childActive })).StatusCode);
        var adminCategories = await client.GetFromJsonAsync<JsonElement>("/api/admin/categories");
        var category = Assert.Single(adminCategories.EnumerateArray());
        Assert.Equal(categoryActive, category.GetProperty("isActive").GetBoolean());
        Assert.Equal(childActive, category.GetProperty("subcategories")[0].GetProperty("isActive").GetBoolean());
        var response = await client.PostAsJsonAsync("/api/admin/events", new
        {
            categoryId, subcategoryId = assignChild ? childId : (Guid?)null,
            slug = "london", title = "London temperature", description = (string?)null,
            imageUrl = (string?)null, startsAt = (DateTimeOffset?)null
        });
        Assert.Equal(error is null ? HttpStatusCode.Created : HttpStatusCode.BadRequest, response.StatusCode);
        if (error is not null)
        {
            Assert.Equal(error, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
            Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/admin/events")).GetArrayLength());
        }
    }

    private static async Task LoginAsync(HttpClient client, string email)
    {
        await CsrfAsync(client);
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await CsrfAsync(client);
    }

    private static async Task CsrfAsync(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("token").GetString());
    }

    private sealed class Host(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        public static Task<Host> CreateAsync()
        {
            var name = $"catalog-admin-{Guid.NewGuid():N}";
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<PredictionMarketDbContext>();
                services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
                services.AddDbContext<PredictionMarketDbContext>(options => options
                    .UseInMemoryDatabase(name)
                    .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
            }));
            return Task.FromResult(new Host(factory));
        }

        public async Task<User> SeedAdminAsync() => await SeedUserAsync(admin: true);

        public async Task<User> SeedUserAsync(bool admin = false)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var email = $"user-{Guid.NewGuid():N}@example.test";
            var user = User.Register(email, "Test user", now);
            user.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, Password), now);
            if (admin) user.PromoteToAdmin(now);
            db.AddRange(user, WalletAccount.CreateUser(user.Id, now));
            await db.SaveChangesAsync();
            return user;
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }
}
