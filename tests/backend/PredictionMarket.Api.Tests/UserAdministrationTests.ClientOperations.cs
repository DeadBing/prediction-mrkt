using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Fact]
    public async Task Client_and_admin_uploads_share_one_document_quota_under_concurrency()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var user = await host.SeedUserAsync();
        var admin = await host.SeedUserAsync(admin: true);
        using var owner = host.Client();
        using var operatorClient = host.Client();
        await LoginAsync(owner, user.Email);
        await LoginAsync(operatorClient, admin.Email);

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = DateTimeOffset.UtcNow;
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\nTest document\n%%EOF");
        db.VerificationDocuments.AddRange(Enumerable.Range(1, 19).Select(i =>
            VerificationDocument.Submit(user.Id, DocumentType.Passport, $"TEST-{i:D4}", "GB", "identity.pdf",
                "application/pdf", bytes, null, now)));
        await db.SaveChangesAsync();

        using var ownerForm = NewForm("TEST-0020");
        using var adminForm = NewForm("TEST-0021");
        adminForm.Add(new StringContent(user.Id.ToString()), "userId");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.SqlQuery<Guid>(
            $"""SELECT "Id" AS "Value" FROM users WHERE "Id" = {user.Id} FOR UPDATE""").SingleAsync(ct);
        var ownerUpload = owner.PostAsync("/api/account/verification", ownerForm, ct);
        var adminUpload = operatorClient.PostAsync($"{Clients}/documents", adminForm, ct);

        await using var monitor = host.Factory.Services.CreateAsyncScope();
        var observer = monitor.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        while (await observer.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
            """).SingleAsync(ct) < 2)
            await Task.Delay(25, ct);

        await tx.CommitAsync(ct);
        using var first = await ownerUpload;
        using var second = await adminUpload;
        Assert.Contains(HttpStatusCode.OK, new[] { first.StatusCode, second.StatusCode });
        Assert.Contains(HttpStatusCode.TooManyRequests, new[] { first.StatusCode, second.StatusCode });
        Assert.Equal(20, await db.VerificationDocuments.CountAsync(x => x.UserId == user.Id, ct));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(x => x.Type == "client.operation" ||
            x.Type == "admin.client-operation", ct));

        MultipartFormDataContent NewForm(string number) => new()
        {
            { new StringContent("Passport"), "type" }, { new StringContent(number), "number" }, { new StringContent("GB"), "country" },
            { new ByteArrayContent(bytes), "file", "identity.pdf" }
        };
    }

    [Fact]
    public async Task Legacy_client_uploads_keep_their_actor_and_cannot_push_operator_actions_out_of_the_audit_window()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var admin = await host.SeedUserAsync(superAdmin: true);
        var customer = await host.SeedUserAsync();
        var now = DateTimeOffset.UtcNow;
        var action = AdminActionAudit.Administration(admin.Id, "category", Guid.NewGuid(), "create", "absent", "published", now);
        await host.WithDbAsync(db =>
        {
            db.OutboxMessages.Add(action);
            for (var i = 1; i <= 205; i++)
            {
                var at = now.AddMilliseconds(i);
                var payload = System.Text.Json.JsonSerializer.Serialize(new { actorId = customer.Id, entityType = "client-operation",
                    entityId = Guid.NewGuid(), action = "document-upload", before = "None", after = "Pending", reason = "Document submitted", timestamp = at });
                db.OutboxMessages.Add(PredictionMarket.Domain.Integration.OutboxMessage.CreateSystem("admin.client-operation", payload, at));
            }
            return Task.CompletedTask;
        });
        using var reader = host.Client();
        await LoginAsync(reader, admin.Email);
        var audit = await JsonOk(await reader.GetAsync("/api/admin/audit"));
        Assert.Contains(audit.EnumerateArray(), row => row.GetProperty("id").GetGuid() == action.Id && row.GetProperty("actorType").GetString() == "admin");
        Assert.Equal(20, audit.EnumerateArray().Count(row => row.GetProperty("actorType").GetString() == "client"));
    }

    private const string Clients = "/api/admin/clients";
    private static async Task<JsonElement> JsonOk(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_operations_reads_are_authorized_paginated_and_filter_before_paging(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync();
        using var anonymous = host.Client(); using var participant = host.Client(); using var client = host.Client();
        await LoginAsync(participant, user.Email); await LoginAsync(client, admin.Email);
        foreach (var resource in new[] { "users", "documents", "payments", "support", "sessions", "logins", "crosses", "risk", "risk/rules", "dashboard", "statistics" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Clients}/{resource}")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await participant.GetAsync($"{Clients}/{resource}")).StatusCode);
            await JsonOk(await client.GetAsync($"{Clients}/{resource}"));
        }
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            for (var i = 0; i < 205; i++)
            {
                var now = DateTimeOffset.UtcNow.AddDays(-1).AddSeconds(-i);
                var row = User.Register($"pagination-{i}@example.test", "Page user", now); row.SetPasswordHash("unused-test-hash", now);
                db.AddRange(row, WalletAccount.CreateUser(row.Id, now));
            }
            await db.SaveChangesAsync();
        }
        var page = await JsonOk(await client.GetAsync($"{Clients}/users?page=3&pageSize=100"));
        Assert.Equal(207, page.GetProperty("total").GetInt32()); Assert.Equal(7, page.GetProperty("items").GetArrayLength());
        var filtered = await JsonOk(await client.GetAsync($"{Clients}/users?email=pagination-204"));
        Assert.Single(filtered.GetProperty("items").EnumerateArray());
        var details = new { country = "RU", phone = "+79991234567", isPartner = true, note = "Client note", revision = 0, reason = "Verified client contact" };
        await JsonOk(await client.PutAsJsonAsync($"{Clients}/users/{user.Id}/details", details));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Clients}/users/{user.Id}/details", details)).StatusCode);
        var users = await JsonOk(await client.GetAsync($"{Clients}/users?country=RU&partner=true&hasDeposit=false"));
        Assert.Equal(user.Id, users.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Clients}/users?status=fictional")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Clients}/statistics?from=2026-09-23T00:00:00Z&to=2026-09-22T00:00:00Z")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Clients}/users/{user.Id}/details", details)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_documents_are_private_reviewed_with_concurrency_and_expiry(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync(); var stranger = await host.SeedUserAsync();
        using var client = host.Client(); using var owner = host.Client(); using var other = host.Client();
        await LoginAsync(client, admin.Email); await LoginAsync(owner, user.Email); await LoginAsync(other, stranger.Email);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Passport"), "type" }, { new StringContent("TEST-1234"), "number" }, { new StringContent("RU"), "country" },
            { new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4\nTest document\n%%EOF")), "file", "identity.pdf" }
        };
        var created = await JsonOk(await owner.PostAsync("/api/account/verification", form)); var id = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/account/verification/{id}/file")).StatusCode);
        var file = await client.GetAsync($"{Clients}/documents/{id}/file"); Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.True(file.Headers.CacheControl?.NoStore);
        Assert.True(file.Headers.CacheControl?.Private);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        var review = new { status = "Approved", reason = "Identity document checked", revision = 0 };
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/documents/{id}/review", review));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{Clients}/documents/{id}/review", review)).StatusCode);
        var users = await JsonOk(await client.GetAsync($"{Clients}/users?userId={user.Id}&verificationStatus=Approved"));
        Assert.Single(users.GetProperty("items").EnumerateArray());
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>(); var now = DateTimeOffset.UtcNow;
            db.VerificationDocuments.Add(VerificationDocument.Submit(stranger.Id, DocumentType.Passport, "OLD-123", "GB", "expired.pdf", "application/pdf", [1], now.AddDays(-1), now.AddDays(-2)));
            await db.SaveChangesAsync();
        }
        var expired = await JsonOk(await client.GetAsync($"{Clients}/documents?expired=true&status=Expired"));
        Assert.Single(expired.GetProperty("items").EnumerateArray());
        Assert.Equal("Expired", expired.GetProperty("items")[0].GetProperty("user").GetProperty("verificationStatus").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_support_replies_are_private_idempotent_and_close_is_terminal(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync(); var stranger = await host.SeedUserAsync();
        using var client = host.Client(); using var owner = host.Client(); using var other = host.Client();
        await LoginAsync(client, admin.Email); await LoginAsync(owner, user.Email); await LoginAsync(other, stranger.Email);
        var request = new { userId = stranger.Id, subject = "Help with an order", text = "Please check my order", idempotencyKey = "support-open-1" };
        var created = await JsonOk(await owner.PostAsJsonAsync("/api/account/support", request)); var id = created.GetProperty("id").GetGuid();
        Assert.Equal(id, (await JsonOk(await owner.PostAsJsonAsync("/api/account/support", request))).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/account/support/{id}")).StatusCode);
        var reply = new { text = "We are checking it", idempotencyKey = "support-reply-1" };
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/support/{id}/messages", reply));
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/support/{id}/messages", reply));
        var detail = await JsonOk(await owner.GetAsync($"/api/account/support/{id}"));
        Assert.False(detail.GetProperty("conversation").TryGetProperty("managerId", out _));
        Assert.All(detail.GetProperty("messages").EnumerateArray(), msg => {
            Assert.False(msg.TryGetProperty("authorId", out _));
            Assert.False(msg.TryGetProperty("idempotencyKey", out _));
        });
        Assert.Equal(2, detail.GetProperty("messages").GetArrayLength()); Assert.Equal(user.Id, detail.GetProperty("conversation").GetProperty("userId").GetGuid());
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/support/{id}/close", new { status = "Closed", reason = "Question fully answered", revision = detail.GetProperty("conversation").GetProperty("revision").GetInt64() }));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/account/support/{id}/messages", new { text = "Again", idempotencyKey = "after-close-1" })).StatusCode);
        var active = await JsonOk(await client.GetAsync($"{Clients}/support?history=false")); Assert.Empty(active.GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_payment_requests_do_not_credit_wallets_or_count_as_completed_cash_flow(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync();
        using var client = host.Client(); await LoginAsync(client, admin.Email);
        var request = new { userId = user.Id, direction = "Deposit", amountAtoms = 123456, method = "Bank", paymentAccount = "test-account", idempotencyKey = "deposit-request-1", reason = "Client requested a deposit" };
        var created = await JsonOk(await client.PostAsJsonAsync($"{Clients}/payments", request)); var id = created.GetProperty("id").GetGuid();
        Assert.Equal(id, (await JsonOk(await client.PostAsJsonAsync($"{Clients}/payments", request))).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Clients}/payments/{id}/review", new { status = "Completed", reason = "Attempt without provider", revision = 0 })).StatusCode);
        var stats = await JsonOk(await client.GetAsync($"{Clients}/statistics"));
        Assert.Equal(0, stats.GetProperty("metrics").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "deposits").GetProperty("value").GetDecimal());
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/payments/{id}/review", new { status = "Rejected", reason = "No payment provider configured", revision = 0 }));
        await using var scope = host.Factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == user.Id)).AvailableAtoms);
        Assert.Single(await db.ClientPayments.ToListAsync()); Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_sessions_record_logins_revoke_access_and_detect_account_crosses(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync(); var linked = await host.SeedUserAsync();
        using var client = host.Client(); using var owner = host.Client(); await LoginAsync(client, admin.Email); await LoginAsync(owner, user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "wrong" })).StatusCode);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>(); var now = DateTimeOffset.UtcNow;
            db.ClientSessions.AddRange(ClientSession.Create(user.Id, "192.0.2.10", "Chrome/1", "Password", "same-device", now), ClientSession.Create(linked.Id, "192.0.2.10", "Chrome/1", "Password", "same-device", now));
            if (!await db.ClientRiskRules.AnyAsync()) db.ClientRiskRules.Add(ClientRiskRule.Create("shared_ip", 2, RiskSeverity.Medium));
            await db.SaveChangesAsync();
        }
        var crosses = await JsonOk(await client.GetAsync($"{Clients}/crosses?userId={user.Id}"));
        Assert.Equal(2, crosses.GetProperty("total").GetInt32());
        await JsonOk(await client.PostAsJsonAsync($"{Clients}/risk/evaluate", new { }));
        var alerts = await JsonOk(await client.GetAsync($"{Clients}/risk?riskType=shared_ip")); Assert.Equal(2, alerts.GetProperty("total").GetInt32());
        var logins = await JsonOk(await client.GetAsync($"{Clients}/logins?userId={user.Id}&status=Failed")); Assert.Single(logins.GetProperty("items").EnumerateArray());
        var sessions = await JsonOk(await client.GetAsync($"{Clients}/sessions?userId={user.Id}"));
        foreach (var session in sessions.GetProperty("items").EnumerateArray())
            await JsonOk(await client.PostAsJsonAsync($"{Clients}/sessions/{session.GetProperty("id").GetGuid()}/revoke", new { status = "Revoked", reason = "Access review completed", revision = 0 }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/api/auth/me")).StatusCode);
        var online = await JsonOk(await client.GetAsync($"{Clients}/sessions?userId={user.Id}&online=true")); Assert.Empty(online.GetProperty("items").EnumerateArray());
    }
}
