using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    private const string Password = "Test-only-password-943!";
    private const string Reason = "Назначение второго оператора";
    private static string Route(Guid id) => $"/api/admin/users/{id}/promote-admin";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Promotion_is_audited_idempotent_and_requires_fresh_password_login(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres);
        if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync();
        var third = await host.SeedUserAsync();
        using var adminClient = host.Client();
        using var candidateClient = host.Client();
        await LoginAsync(adminClient, admin.Email);
        await LoginAsync(candidateClient, candidate.Email);

        var response = await adminClient.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Admin", body.GetProperty("role").GetString());
        Assert.True(body.GetProperty("changed").GetBoolean());
        var repeated = await adminClient.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.False((await repeated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changed").GetBoolean());

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var audit = await db.OutboxMessages.SingleAsync(x => x.Type == "admin.user-role-action");
            using var payload = JsonDocument.Parse(audit.PayloadJson);
            Assert.Equal(admin.Id, payload.RootElement.GetProperty("actorId").GetGuid());
            Assert.Equal(candidate.Id, payload.RootElement.GetProperty("entityId").GetGuid());
            Assert.Equal("User", payload.RootElement.GetProperty("before").GetString());
            Assert.Equal("Admin", payload.RootElement.GetProperty("after").GetString());
            Assert.Equal(Reason, payload.RootElement.GetProperty("reason").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await candidateClient.GetAsync("/api/auth/me")).StatusCode);
        await LoginAsync(candidateClient, candidate.Email);
        var users = await candidateClient.GetFromJsonAsync<JsonElement>("/api/admin/users");
        var row = users.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == candidate.Id);
        Assert.Equal("Admin", row.GetProperty("role").GetString());
        Assert.True(row.GetProperty("passwordLoginEnabled").GetBoolean());
        Assert.False(row.TryGetProperty("passwordHash", out _));
        Assert.Equal(HttpStatusCode.OK, (await candidateClient.PostAsJsonAsync(Route(third.Id), new { reason = Reason })).StatusCode);
    }

    [Fact]
    public async Task Promotion_requires_admin_authentication_and_csrf()
    {
        await using var host = await Host.CreateAsync();
        var admin = await host!.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync();
        using var anonymous = host.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason })).StatusCode);
        using var user = host.Client();
        await LoginAsync(user, candidate.Email);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason })).StatusCode);
        using var actor = host.Client();
        await LoginAsync(actor, admin.Email);
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var rejected = await actor.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("csrf_validation_failed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await CsrfAsync(actor);
        // A token for another authenticated identity must not authorize this admin's request either.
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        actor.DefaultRequestHeaders.Add("X-CSRF-TOKEN", user.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN"));
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason })).StatusCode);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(UserRole.User, (await db.Users.SingleAsync(x => x.Id == candidate.Id)).Role);
        Assert.False(await db.OutboxMessages.AnyAsync(x => x.Type == "admin.user-role-action"));
    }

    [Theory]
    [InlineData("blocked", HttpStatusCode.Conflict, "user_blocked")]
    [InlineData("external", HttpStatusCode.Conflict, "admin_password_login_required")]
    [InlineData("reason", HttpStatusCode.BadRequest, "admin_reason_required")]
    [InlineData("missing", HttpStatusCode.NotFound, "user_not_found")]
    public async Task Invalid_promotions_do_not_change_role_or_write_audit(string scenario, HttpStatusCode status, string error)
    {
        await using var host = await Host.CreateAsync();
        var admin = await host!.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync(blocked: scenario == "blocked", external: scenario == "external");
        using var client = host.Client();
        await LoginAsync(client, admin.Email);
        var response = await client.PostAsJsonAsync(Route(scenario == "missing" ? Guid.NewGuid() : candidate.Id),
            new { reason = scenario == "reason" ? "---" : Reason });
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(error, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(UserRole.User, (await db.Users.SingleAsync(x => x.Id == candidate.Id)).Role);
        Assert.False(await db.OutboxMessages.AnyAsync(x => x.Type == "admin.user-role-action"));
    }

    [Theory]
    [InlineData("block")]
    [InlineData("promote-admin")]
    public async Task Postgres_serializes_promotion_with_block_and_duplicate_delivery(string competingAction)
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync();
        using var first = host.Client();
        using var second = host.Client();
        await LoginAsync(first, admin.Email);
        await LoginAsync(second, admin.Email);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        await using var barrier = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await db.Users.FromSqlRaw(AdminReadEndpoints.BlockUserLockSql, candidate.Id).SingleAsync();
        var promotion = first.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason });
        var competing = second.PostAsJsonAsync($"/api/admin/users/{candidate.Id}/{competingAction}", new { reason = Reason });
        try
        {
            await Task.Delay(150);
            Assert.False(promotion.IsCompleted);
            Assert.False(competing.IsCompleted);
        }
        finally { await barrier.CommitAsync(); }
        var responses = await Task.WhenAll(promotion, competing).WaitAsync(TimeSpan.FromSeconds(20));
        db.ChangeTracker.Clear();
        var saved = await db.Users.SingleAsync(x => x.Id == candidate.Id);
        if (competingAction == "block")
        {
            Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.False(saved.Role == UserRole.Admin && saved.IsBlocked);
        }
        else
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Equal(UserRole.Admin, saved.Role);
            Assert.Equal(1, await db.OutboxMessages.CountAsync(x => x.Type == "admin.user-role-action"));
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

    private sealed class Host(WebApplicationFactory<Program> factory, string? adminConnection, string? databaseName) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public HttpClient Client() => Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        public static async Task<Host?> CreateAsync(bool postgres = false, bool mmPilot = false)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
            if (postgres && string.IsNullOrWhiteSpace(configured)) return null;
            var name = $"prediction_admin_test_{Guid.NewGuid():N}";
            var adminConnection = postgres ? new NpgsqlConnectionStringBuilder(configured!) { Database = "postgres", Pooling = false }.ConnectionString : null;
            var connection = postgres ? new NpgsqlConnectionStringBuilder(configured!) { Database = name }.ConnectionString : null;
            if (postgres)
            {
                await using var admin = new NpgsqlConnection(adminConnection);
                await admin.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
                await command.ExecuteNonQueryAsync();
            }
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
                .UseSetting("MarketMaker:Enabled", mmPilot ? "true" : "false")
                .UseSetting("MarketMaker:MaxPilotLossAtoms", mmPilot ? "10000000" : "0")
                .ConfigureTestServices(services =>
            {
                services.RemoveAll<PredictionMarketDbContext>();
                services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
                services.AddDbContext<PredictionMarketDbContext>(options =>
                {
                    if (postgres) options.UseNpgsql(connection!);
                    else options.UseInMemoryDatabase(name).ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                });
            }));
            var result = new Host(factory, adminConnection, postgres ? name : null);
            try
            {
                if (postgres)
                {
                    await using var scope = factory.Services.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>().Database.MigrateAsync();
                }
                return result;
            }
            catch { await result.DisposeAsync(); throw; }
        }

        public async Task<User> SeedUserAsync(bool admin = false, bool blocked = false, bool external = false, bool superAdmin = false)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var email = $"user-{Guid.NewGuid():N}@example.test";
            var user = external ? User.RegisterExternal(email, "Test user", now) : User.Register(email, "Test user", now);
            if (!external) user.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, Password), now);
            if (admin) user.PromoteToAdmin(now);
            if (superAdmin) user.PromoteToSuperAdmin(now);
            if (blocked) user.Block(now);
            db.AddRange(user, WalletAccount.CreateUser(user.Id, now));
            await db.SaveChangesAsync();
            return user;
        }

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            if (databaseName is null) return;
            await using var connection = new NpgsqlConnection(adminConnection);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
