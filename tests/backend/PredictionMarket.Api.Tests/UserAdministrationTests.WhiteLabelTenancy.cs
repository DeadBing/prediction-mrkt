using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

/// <summary>ADR 0004: clients, sessions, administrators and catalog visibility are scoped to one white label.</summary>
public sealed partial class UserAdministrationTests
{
    private const string Header = "X-Premarex-White-Label";

    [Fact]
    public async Task Registration_on_a_brand_binds_the_client_and_a_second_brand_is_joined_with_the_same_password()
    {
        await using var host = await Host.CreateAsync();
        await host!.SeedTreasuryAsync();
        var first = await host.SeedWhiteLabelAsync("first-brand");
        var second = await host.SeedWhiteLabelAsync("second-brand");
        var email = $"tenant-{Guid.NewGuid():N}@example.test";

        using var onFirst = host.BrandClient(first);
        await CsrfAsync(onFirst);
        var registered = await onFirst.PostAsJsonAsync("/api/auth/register", new { email, handle = "tenant_one", displayName = "Tenant", password = Password });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var firstClient = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var onSecond = host.BrandClient(second);
        await CsrfAsync(onSecond);
        var again = await onSecond.PostAsJsonAsync("/api/auth/register", new { email, handle = "tenant_one", displayName = "Tenant", password = Password });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("account_exists_join_required", (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var login = await onSecond.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Conflict, login.StatusCode);
        Assert.Equal("white_label_join_required", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await onSecond.PostAsJsonAsync("/api/auth/join", new { email, password = "Wrong-password-943!" })).StatusCode);
        var joined = await onSecond.PostAsJsonAsync("/api/auth/join", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        var secondClient = (await joined.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(firstClient, secondClient);
        // A repeated join signs in to the same client instead of creating another one.
        await CsrfAsync(onSecond);
        Assert.Equal(secondClient, (await (await onSecond.PostAsJsonAsync("/api/auth/join", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var clients = await db.Users.Where(x => x.NormalizedEmail == email.ToUpperInvariant()).ToListAsync();
        Assert.Equal(2, clients.Count);
        Assert.Single(clients.Select(x => x.AccountId).Distinct());
        Assert.Equal(first, clients.Single(x => x.Id == firstClient).WhiteLabelId);
        Assert.Equal(second, clients.Single(x => x.Id == secondClient).WhiteLabelId);
        // Every client receives its own wallet and welcome grant.
        var clientIds = clients.Select(c => (Guid?)c.Id).ToArray();
        Assert.Equal(2, await db.WalletAccounts.CountAsync(x => clientIds.Contains(x.OwnerUserId) && x.AvailableAtoms > 0));
        Assert.Single(await db.Accounts.Where(x => x.NormalizedEmail == email.ToUpperInvariant()).ToListAsync());
    }

    [Fact]
    public async Task A_session_is_anonymous_on_another_white_label_and_rejected_once_its_white_label_is_deactivated()
    {
        await using var host = await Host.CreateAsync();
        await host!.SeedTreasuryAsync();
        var brand = await host.SeedWhiteLabelAsync("session-brand", host: "session.example.test");
        using var client = host.BrandClient(brand);
        await CsrfAsync(client);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register",
            new { email = $"session-{Guid.NewGuid():N}@example.test", handle = "session_user", displayName = "Session", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        using (var platformRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"))
        {
            platformRequest.Headers.Remove(Header);
            platformRequest.Headers.Add(Header, "platform");
            client.DefaultRequestHeaders.Remove(Header);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(platformRequest)).StatusCode);
            client.DefaultRequestHeaders.Add(Header, brand.ToString());
        }
        // The session itself survived the request made for another white label.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        await host.WithDbAsync(async db =>
        {
            var label = await db.WhiteLabels.SingleAsync(x => x.Id == brand);
            label.Activate(DateTimeOffset.UtcNow);
            label.Suspend(DateTimeOffset.UtcNow);
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        using var visitor = host.BrandClient(brand);
        await CsrfAsync(visitor);
        var refused = await visitor.PostAsJsonAsync("/api/auth/register",
            new { email = $"late-{Guid.NewGuid():N}@example.test", handle = "late_user", displayName = "Late", password = Password });
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal("white_label_unavailable", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/whitelabels/preview/{brand}")).StatusCode);
    }

    [Fact]
    public async Task A_white_label_administrator_reaches_only_its_own_clients_whatever_the_request_names()
    {
        await using var host = await Host.CreateAsync();
        var own = await host!.SeedWhiteLabelAsync("own-brand");
        var other = await host.SeedWhiteLabelAsync("other-brand");
        var ownClient = await host.SeedUserAsync(whiteLabelId: own);
        var otherClient = await host.SeedUserAsync(whiteLabelId: other);
        var platformClient = await host.SeedUserAsync();
        Guid otherDocument = Guid.Empty, otherChat = Guid.Empty;
        await host.WithDbAsync(db =>
        {
            var document = VerificationDocument.Submit(otherClient.Id, DocumentType.Passport, "AB123", "DE", "passport.pdf",
                "application/pdf", "%PDF-1.4"u8.ToArray(), null, DateTimeOffset.UtcNow);
            var chat = SupportConversation.Open(otherClient.Id, "Other brand chat", DateTimeOffset.UtcNow);
            db.AddRange(document, chat);
            otherDocument = document.Id; otherChat = chat.Id;
            return Task.CompletedTask;
        });
        var owner = await host.SeedAdminAsync(own, AdminPermissions.OwnerRoleId);
        using var client = host.Client();
        await LoginAsync(client, owner.Email);

        var users = await client.GetFromJsonAsync<JsonElement>($"/api/admin/clients/users?whiteLabelId={other}");
        var ids = users.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([ownClient.Id], ids);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/admin/clients/documents/{otherDocument}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/admin/clients/support/{otherChat}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/admin/users/{otherClient.Id}/unblock", new { reason = Reason })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/admin/clients/users/{platformClient.Id}/details",
            new { country = "DE", phone = (string?)null, isPartner = false, note = (string?)null, revision = 0, reason = Reason })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/admin/clients/crosses?userId={otherClient.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/admin/whitelabels/{other}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/admin/whitelabels/{own}")).StatusCode);
        // Platform operations are not part of any white-label role.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/trading-fees")).StatusCode);

        var platformAdmin = await host.SeedUserAsync(admin: true);
        using var platform = host.Client();
        await LoginAsync(platform, platformAdmin.Email);
        var filtered = await platform.GetFromJsonAsync<JsonElement>($"/api/admin/clients/users?whiteLabelId={other}");
        Assert.Equal([otherClient.Id], filtered.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray());
    }

    [Fact]
    public async Task Roles_limit_sections_and_administrators_cannot_escalate_or_leave_their_white_label()
    {
        await using var host = await Host.CreateAsync();
        var own = await host!.SeedWhiteLabelAsync("roles-brand");
        var other = await host.SeedWhiteLabelAsync("roles-other");
        var support = await host.SeedAdminAsync(own, AdminPermissions.SupportRoleId);
        using var supportClient = host.Client();
        await LoginAsync(supportClient, support.Email);
        Assert.Equal(HttpStatusCode.OK, (await supportClient.GetAsync("/api/admin/clients/support")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await supportClient.GetAsync("/api/admin/clients/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await supportClient.GetAsync("/api/admin/administrators")).StatusCode);

        var owner = await host.SeedAdminAsync(own, AdminPermissions.OwnerRoleId);
        using var ownerClient = host.Client();
        await LoginAsync(ownerClient, owner.Email);
        var me = await ownerClient.GetFromJsonAsync<JsonElement>("/api/admin/auth/me");
        Assert.Equal(own, me.GetProperty("whiteLabelId").GetGuid());
        Assert.DoesNotContain(me.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()), x => x!.StartsWith("platform.", StringComparison.Ordinal));

        // An Owner adds staff to its own white label; a requested white label is ignored.
        var created = await ownerClient.PostAsJsonAsync("/api/admin/administrators", new
        {
            email = $"staff-{Guid.NewGuid():N}@example.test", displayName = "Staff", password = Password,
            roleId = AdminPermissions.FinanceRoleId, whiteLabelId = other
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var staffId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await host.WithDbAsync(async db => Assert.Equal(own, (await db.AdminAccounts.SingleAsync(x => x.Id == staffId)).WhiteLabelId));
        // Only the super admin assigns an Owner, and nobody grants a permission they do not hold.
        var ownerAssignment = await ownerClient.PostAsJsonAsync("/api/admin/administrators", new
        {
            email = $"owner-{Guid.NewGuid():N}@example.test", displayName = "Second owner", password = Password, roleId = AdminPermissions.OwnerRoleId
        });
        Assert.Equal(HttpStatusCode.Forbidden, ownerAssignment.StatusCode);
        var platformRole = await ownerClient.PostAsJsonAsync("/api/admin/roles", new { name = "Escalation", permissions = new[] { AdminPermissions.PlatformMarkets } });
        Assert.Equal(HttpStatusCode.Forbidden, platformRole.StatusCode);
        var custom = await ownerClient.PostAsJsonAsync("/api/admin/roles", new { name = "Chats only", permissions = new[] { AdminPermissions.SupportRead } });
        Assert.Equal(HttpStatusCode.Created, custom.StatusCode);
        var otherAdmin = await host.SeedAdminAsync(other, AdminPermissions.SupportRoleId);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PutAsJsonAsync($"/api/admin/administrators/{otherAdmin.Id}",
            new { status = "Disabled" })).StatusCode);

        var super = await host.SeedUserAsync(superAdmin: true);
        using var superClient = host.Client();
        await LoginAsync(superClient, super.Email);
        var superOwner = await superClient.PostAsJsonAsync("/api/admin/administrators", new
        {
            email = $"owner-{Guid.NewGuid():N}@example.test", displayName = "Owner", password = Password,
            roleId = AdminPermissions.OwnerRoleId, whiteLabelId = other
        });
        Assert.Equal(HttpStatusCode.Created, superOwner.StatusCode);

        // A disabled administrator loses its session on the next request.
        Assert.Equal(HttpStatusCode.OK, (await superClient.PutAsJsonAsync($"/api/admin/administrators/{support.Id}", new { status = "Disabled" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await supportClient.GetAsync("/api/admin/clients/support")).StatusCode);
    }

    [Fact]
    public async Task An_administrator_cannot_take_over_or_disable_a_peer_who_holds_permissions_it_lacks()
    {
        await using var host = await Host.CreateAsync();
        var own = await host!.SeedWhiteLabelAsync("takeover-brand");
        var owner = await host.SeedAdminAsync(own, AdminPermissions.OwnerRoleId);
        using var ownerClient = host.Client();
        await LoginAsync(ownerClient, owner.Email);
        var brandRole = await ownerClient.PostAsJsonAsync("/api/admin/roles",
            new { name = "Brand settings", permissions = new[] { AdminPermissions.WhiteLabelSettingsManage } });
        Assert.Equal(HttpStatusCode.Created, brandRole.StatusCode);
        var brandRoleId = (await brandRole.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var brandManager = await host.SeedAdminAsync(own, brandRoleId);
        var support = await host.SeedAdminAsync(own, AdminPermissions.SupportRoleId);

        // WL Admin manages administrators but does not hold brand settings.
        var wlAdmin = await host.SeedAdminAsync(own, AdminPermissions.WhiteLabelAdminRoleId);
        using var wlAdminClient = host.Client();
        await LoginAsync(wlAdminClient, wlAdmin.Email);

        var reset = await wlAdminClient.PostAsJsonAsync($"/api/admin/administrators/{brandManager.Id}/password", new { password = Password + "x" });
        Assert.Equal(HttpStatusCode.Forbidden, reset.StatusCode);
        Assert.Equal("admin_target_more_privileged", (await reset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var disable = await wlAdminClient.PutAsJsonAsync($"/api/admin/administrators/{brandManager.Id}", new { status = "Disabled" });
        Assert.Equal(HttpStatusCode.Forbidden, disable.StatusCode);
        await host.WithDbAsync(async db =>
        {
            var unchanged = await db.AdminAccounts.AsNoTracking().SingleAsync(x => x.Id == brandManager.Id);
            Assert.Equal(brandManager.PasswordHash, unchanged.PasswordHash);
            Assert.Equal(AdminAccountStatus.Active, unchanged.Status);
        });

        // An administrator whose permissions are a subset of the actor's can still be managed.
        Assert.Equal(HttpStatusCode.OK, (await wlAdminClient.PostAsJsonAsync($"/api/admin/administrators/{support.Id}/password",
            new { password = Password + "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wlAdminClient.PutAsJsonAsync($"/api/admin/administrators/{support.Id}",
            new { status = "Disabled" })).StatusCode);
    }

    [Fact]
    public async Task Hidden_catalog_items_leave_the_white_label_lists_and_block_new_buy_orders_only()
    {
        await using var host = await Host.CreateAsync();
        await host!.SeedTreasuryAsync();
        var brand = await host.SeedWhiteLabelAsync("catalog-brand");
        Guid hiddenEvent = Guid.Empty, visibleEvent = Guid.Empty, hiddenMarket = Guid.Empty, hiddenOutcome = Guid.Empty;
        await host.WithDbAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;
            var shown = Category.Create($"shown-{Guid.NewGuid():N}", "Shown");
            var hidden = Category.Create($"hidden-{Guid.NewGuid():N}", "Hidden");
            var visible = PredictionEvent.Create(shown.Id, $"visible-{Guid.NewGuid():N}", "Visible", null, now);
            var concealed = PredictionEvent.Create(hidden.Id, $"concealed-{Guid.NewGuid():N}", "Concealed", null, now);
            var market = Market.Create(concealed.Id, $"concealed-{Guid.NewGuid():N}", "Concealed market", "Rules",
                MarketTemplate.ManualBinary, now.AddHours(-1), now.AddDays(1), now.AddHours(-2));
            var yes = market.AddOutcome("yes", "YES", 5_000, 0); market.AddOutcome("no", "NO", 5_000, 1); market.Open(now.AddHours(-1));
            var visibleMarket = Market.Create(visible.Id, $"visible-{Guid.NewGuid():N}", "Visible market", "Rules",
                MarketTemplate.ManualBinary, now.AddHours(-1), now.AddDays(1), now.AddHours(-2));
            visibleMarket.AddOutcome("yes", "YES", 5_000, 0); visibleMarket.AddOutcome("no", "NO", 5_000, 1); visibleMarket.Open(now.AddHours(-1));
            var access = WhiteLabelCategoryAccess.Create(brand, hidden.Id, now);
            access.SetEnabledByTenant(false, now);
            db.AddRange(shown, hidden, visible, concealed, market, visibleMarket, access);
            hiddenEvent = concealed.Id; visibleEvent = visible.Id; hiddenMarket = market.Id; hiddenOutcome = yes.Id;
            return Task.CompletedTask;
        });

        using var visitor = host.BrandClient(brand);
        var events = (await visitor.GetFromJsonAsync<JsonElement>("/api/catalog/events")).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(visibleEvent, events);
        Assert.DoesNotContain(hiddenEvent, events);
        using var platformVisitor = host.Client();
        var platformEvents = (await platformVisitor.GetFromJsonAsync<JsonElement>("/api/catalog/events")).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(hiddenEvent, platformEvents);
        // A market reached by its ID stays readable, so a holder can always exit.
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/api/markets/{hiddenMarket}")).StatusCode);

        await CsrfAsync(visitor);
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsJsonAsync("/api/auth/register",
            new { email = $"buyer-{Guid.NewGuid():N}@example.test", handle = "hidden_buyer", displayName = "Buyer", password = Password })).StatusCode);
        await CsrfAsync(visitor);
        var buy = await visitor.PostAsJsonAsync("/api/orders", new
        {
            marketId = hiddenMarket, outcomeId = hiddenOutcome, side = "Buy", timeInForce = "GoodTillCancelled",
            limitPriceAtoms = 5_000, quantity = 1, clientOrderId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.Conflict, buy.StatusCode);
        Assert.Equal("market_not_available", (await buy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    private sealed partial class Host
    {
        public HttpClient BrandClient(Guid whiteLabelId)
        {
            var client = Client();
            client.DefaultRequestHeaders.Add(Header, whiteLabelId.ToString());
            return client;
        }

        public async Task WithDbAsync(Func<PredictionMarketDbContext, Task> action)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            await action(db);
            await db.SaveChangesAsync();
        }

        public Task SeedTreasuryAsync() => WithDbAsync(async db =>
        {
            if (await db.WalletAccounts.AnyAsync(x => x.Kind == WalletAccountKind.Treasury)) return;
            var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", DateTimeOffset.UtcNow);
            treasury.Credit(100_000_000_000, DateTimeOffset.UtcNow);
            db.WalletAccounts.Add(treasury);
        });

        public async Task<Guid> SeedWhiteLabelAsync(string slug, string? host = null)
        {
            var label = WhiteLabel.Create($"{slug}-{Guid.NewGuid():N}"[..40], slug, host, "ru", DateTimeOffset.UtcNow);
            await WithDbAsync(db => { db.WhiteLabels.Add(label); return Task.CompletedTask; });
            return label.Id;
        }

        public async Task<AdminAccount> SeedAdminAsync(Guid whiteLabelId, Guid roleId)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var email = $"wl-admin-{Guid.NewGuid():N}@example.test";
            var admin = AdminAccount.Create(email, "White-label admin", whiteLabelId, roleId, null, DateTimeOffset.UtcNow);
            admin.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<AdminAccount>>().HashPassword(admin, Password), DateTimeOffset.UtcNow);
            db.AdminAccounts.Add(admin);
            await db.SaveChangesAsync();
            AdminEmails[email] = true;
            return admin;
        }
    }
}
