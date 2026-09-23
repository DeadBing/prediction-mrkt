using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Theory]
    [InlineData(false, 0)] [InlineData(true, 0)]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 2)] [InlineData(true, 2)]
    [InlineData(false, 3)] [InlineData(true, 3)]
    public async Task Client_risk_shared_sessions_use_last_activity_with_inclusive_boundaries(bool postgres, int boundary)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var first = await host.SeedUserAsync(); var second = await host.SeedUserAsync();
        // PostgreSQL timestamps have microsecond precision.
        var now = new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);
        var lastActive = boundary switch { 1 => now.AddDays(-30), 2 => now.AddDays(-30).AddTicks(-10), 3 => now.AddTicks(10), _ => now };
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var old = ClientSession.Create(first.Id, "192.0.2.10", "Chrome/1", "Password", "same-device", now.AddDays(-45));
        old.Touch(lastActive);
        db.ClientSessions.AddRange(old, ClientSession.Create(second.Id, "192.0.2.10", "Chrome/1", "Password", "same-device", now));
        if (!await db.ClientRiskRules.AnyAsync()) db.ClientRiskRules.AddRange(
            ClientRiskRule.Create("shared_ip", 2, RiskSeverity.Medium), ClientRiskRule.Create("shared_device", 2, RiskSeverity.High));
        await db.SaveChangesAsync();
        await ClientRiskMonitor.EvaluateAsync(db, now, CancellationToken.None);
        foreach (var rule in new[] { "shared_ip", "shared_device" })
            Assert.Equal(boundary <= 1 ? 2 : 0, await db.ClientRiskAlerts.CountAsync(x => x.RuleCode == rule));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Client_risk_repeat_evaluation_allows_review_but_material_changes_and_second_reviews_conflict(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var first = await host.SeedUserAsync(); var second = await host.SeedUserAsync();
        var now = DateTimeOffset.UtcNow;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            db.ClientSessions.AddRange(ClientSession.Create(first.Id, "192.0.2.20", "Chrome/1", "Password", "first-device", now),
                ClientSession.Create(second.Id, "192.0.2.20", "Chrome/1", "Password", "second-device", now));
            if (!await db.ClientRiskRules.AnyAsync()) db.ClientRiskRules.Add(ClientRiskRule.Create("shared_ip", 2, RiskSeverity.Medium));
            await db.SaveChangesAsync(); await ClientRiskMonitor.EvaluateAsync(db, now, CancellationToken.None);
        }
        using var client = host.Client(); await LoginAsync(client, admin.Email);
        var loaded = await JsonOk(await client.GetAsync($"{Clients}/risk?userId={first.Id}&riskType=shared_ip"));
        var row = loaded.GetProperty("items")[0]; var id = row.GetProperty("id").GetGuid(); var revision = row.GetProperty("revision").GetInt64();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            await ClientRiskMonitor.EvaluateAsync(db, now.AddMinutes(1), CancellationToken.None);
            var observed = await db.ClientRiskAlerts.SingleAsync(x => x.Id == id);
            Assert.Equal(revision, observed.Revision);
            Assert.True(observed.LastSeenAt >= now.AddSeconds(59));
        }
        var review = await JsonOk(await client.PostAsJsonAsync($"{Clients}/risk/{id}/review", new { status = "Reviewed", reason = "Operator checked shared network", revision }));
        Assert.Equal(revision + 1, review.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{Clients}/risk/{id}/review", new { status = "Dismissed", reason = "Competing operator decision", revision })).StatusCode);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var rule = await db.ClientRiskRules.SingleAsync(x => x.Code == "shared_ip");
            rule.Configure(1, true, RiskSeverity.Critical); await db.SaveChangesAsync();
            await ClientRiskMonitor.EvaluateAsync(db, now.AddMinutes(2), CancellationToken.None);
            var changed = await db.ClientRiskAlerts.SingleAsync(x => x.Id == id);
            Assert.Equal(revision + 2, changed.Revision); Assert.Equal(RiskStatus.Reviewed, changed.Status);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{Clients}/risk/{id}/review", new { status = "Dismissed", reason = "Outdated risk assessment", revision = revision + 1 })).StatusCode);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Client_risk_concurrent_observation_does_not_clobber_an_operator_decision(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var user = await host.SeedUserAsync();
        await using var observerScope = host.Factory.Services.CreateAsyncScope(); await using var operatorScope = host.Factory.Services.CreateAsyncScope();
        var observerDb = observerScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var operatorDb = operatorScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = DateTimeOffset.UtcNow;
        var observed = ClientRiskAlert.Create(user.Id, "shared_ip", "rule=shared_ip; threshold=2", RiskSeverity.Medium, now);
        observerDb.ClientRiskAlerts.Add(observed); await observerDb.SaveChangesAsync();
        var reviewed = await operatorDb.ClientRiskAlerts.SingleAsync(x => x.Id == observed.Id);
        observed.Observe(observed.Evidence, observed.Severity, now.AddMinutes(1));
        reviewed.Review(RiskStatus.Reviewed, admin.Id, "Network checked by operator");
        await observerDb.SaveChangesAsync(); await operatorDb.SaveChangesAsync();
        observerDb.ChangeTracker.Clear(); operatorDb.ChangeTracker.Clear();
        observed = await observerDb.ClientRiskAlerts.SingleAsync(x => x.Id == observed.Id);
        reviewed = await operatorDb.ClientRiskAlerts.SingleAsync(x => x.Id == observed.Id);
        Assert.True(observed.LastSeenAt >= now.AddSeconds(59)); Assert.Equal(RiskStatus.Reviewed, observed.Status);
        observed.Observe(observed.Evidence, observed.Severity, now.AddMinutes(2));
        reviewed.Review(RiskStatus.Dismissed, admin.Id, "Second operator assessment");
        await operatorDb.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => observerDb.SaveChangesAsync());
        observerDb.ChangeTracker.Clear();
        Assert.Equal(RiskStatus.Dismissed, (await observerDb.ClientRiskAlerts.SingleAsync(x => x.Id == observed.Id)).Status);
    }
}
