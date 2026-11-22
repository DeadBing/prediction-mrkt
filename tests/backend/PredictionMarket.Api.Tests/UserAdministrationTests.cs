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
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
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
    // Administrator sessions are separate (ADR 0004). An email seeded as an administrator signs in through the
    // administrator endpoint, and that client then uses administrator CSRF tokens.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> AdminEmails = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, object> AdminClients = new();

    [Fact]
    public async Task Promotion_of_a_client_is_retired_and_changes_nothing()
    {
        await using var host = await Host.CreateAsync();
        var admin = await host!.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync();
        using var anonymous = host.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason })).StatusCode);
        using var client = host.Client();
        await LoginAsync(client, admin.Email);
        Assert.Equal(HttpStatusCode.Gone, (await client.PostAsJsonAsync(Route(candidate.Id), new { reason = Reason })).StatusCode);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(UserRole.User, (await db.Users.SingleAsync(x => x.Id == candidate.Id)).Role);
        Assert.False(await db.AdminAccounts.AnyAsync(x => x.Id == candidate.Id));
    }

    [Fact]
    public async Task A_client_session_never_reaches_an_administrator_endpoint()
    {
        await using var host = await Host.CreateAsync();
        var user = await host!.SeedUserAsync();
        using var client = host.Client();
        await LoginAsync(client, user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/clients/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Postgres_serializes_block_with_duplicate_delivery()
    {
        // The block command takes a PostgreSQL row lock; EF InMemory cannot execute it.
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true);
        var candidate = await host.SeedUserAsync();
        using var first = host.Client();
        using var second = host.Client();
        await LoginAsync(first, admin.Email);
        await LoginAsync(second, admin.Email);
        var responses = await Task.WhenAll(
            first.PostAsJsonAsync($"/api/admin/users/{candidate.Id}/block", new { reason = Reason }),
            second.PostAsJsonAsync($"/api/admin/users/{candidate.Id}/block", new { reason = Reason }));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.True((await db.Users.SingleAsync(x => x.Id == candidate.Id)).IsBlocked);
    }

    [Fact]
    public async Task Two_administrators_confirming_the_same_manual_result_open_one_challenge_window()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var author = await host.SeedUserAsync(superAdmin: true);
        var firstReviewer = await host.SeedUserAsync(superAdmin: true);
        var secondReviewer = await host.SeedUserAsync(superAdmin: true);
        using var propose = host.Client();
        using var first = host.Client();
        using var second = host.Client();
        await LoginAsync(propose, author.Email);
        await LoginAsync(first, firstReviewer.Email);
        await LoginAsync(second, secondReviewer.Email);
        var now = DateTimeOffset.UtcNow;
        var category = PredictionMarket.Domain.Catalog.Category.Create("review", "Review");
        var occurrence = PredictionMarket.Domain.Catalog.PredictionEvent.Create(category.Id, "race-review", "Race review", null, now.AddDays(-31));
        var market = ProfileEquityContractTests.CreateBinary(occurrence.Id, "confirm-once", now.AddDays(-31));
        market.Open(market.OpensAt);
        market.BeginClosing(market.ClosesAt);
        market.CompleteClosing(market.ClosesAt);
        await host.WithDbAsync(db => { db.AddRange(category, occurrence, market); return Task.CompletedTask; });
        var preview = await JsonOk(await propose.PostAsJsonAsync($"/api/admin/markets/{market.Id}/resolution-preview",
            new { winningOutcomeId = market.Outcomes[0].Id, @void = false, evidenceJson = "{}", sourceUrl = (string?)null }));
        var confirmUrl = $"/api/admin/resolutions/{preview.GetProperty("id").GetGuid()}/confirm";
        var results = await Task.WhenAll(first.PostAsync(confirmUrl, null), second.PostAsync(confirmUrl, null));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await host.WithDbAsync(async db => Assert.Equal(1, await db.OutboxMessages.CountAsync(e => e.MarketId == market.Id && e.Type == "market.resolution-confirmed")));
    }

    private static async Task LoginAsync(HttpClient client, string email)
    {
        var admin = AdminEmails.ContainsKey(email);
        if (admin) AdminClients.AddOrUpdate(client, new object());
        await CsrfAsync(client);
        var response = await client.PostAsJsonAsync(admin ? "/api/admin/auth/login" : "/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await CsrfAsync(client);
    }

    private static async Task CsrfAsync(HttpClient client)
    {
        var path = AdminClients.TryGetValue(client, out _) ? "/api/admin/auth/csrf" : "/api/auth/csrf";
        var token = await client.GetFromJsonAsync<JsonElement>(path);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("token").GetString());
    }

    private sealed partial class Host(WebApplicationFactory<Program> factory, string? adminConnection, string? databaseName) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public HttpClient Client() => Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        public static async Task<Host?> CreateAsync(bool postgres = false, bool mmPilot = false, bool smartLoad = false, bool smartMm = false)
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
                .UseSetting("AutomaticMarketMaking:Enabled", smartLoad || smartMm ? "true" : "false")
                .UseSetting("MarketMaker:Enabled", mmPilot ? "true" : "false")
                .UseSetting("MarketMaker:MaxPilotLossAtoms", mmPilot ? "10000000" : "0")
                .ConfigureTestServices(services =>
            {
                if (smartLoad) ConfigureLoadLimiters(services);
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

        public async Task<User> SeedUserAsync(bool admin = false, bool blocked = false, bool external = false, bool superAdmin = false,
            Guid? whiteLabelId = null)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var email = $"user-{Guid.NewGuid():N}@example.test";
            var user = whiteLabelId is { } brand
                ? User.RegisterNew(external ? Account.CreateExternal(email, now) : Account.CreateWithPassword(email, now), brand,
                    User.GeneratedHandle(Guid.NewGuid()), "Test user", now)
                : external ? User.RegisterExternal(email, "Test user", now) : User.Register(email, "Test user", now);
            if (!external) user.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<Account>>().HashPassword(user.Account!, Password), now);
            if (blocked) user.Block(now);
            db.AddRange(user, WalletAccount.CreateUser(user.Id, now));
            if (admin || superAdmin)
            {
                // A platform administrator with the same identifier and email, so audit actors read naturally.
                var account = superAdmin
                    ? AdminAccount.CreateSuperAdmin(email, "Test admin", WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, now)
                    : AdminAccount.Create(email, "Test admin", WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, null, now);
                account.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<AdminAccount>>().HashPassword(account, Password), now);
                db.AdminAccounts.Add(account);
                db.Entry(account).Property(x => x.Id).CurrentValue = user.Id;
                AdminEmails[email] = true;
            }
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
