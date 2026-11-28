using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Fact]
    public async Task Manual_review_dashboard_counts_the_entire_queue_and_a_signature_races_safely_with_rejection()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var author = await host.SeedUserAsync(superAdmin: true);
        var reviewer = await host.SeedUserAsync(superAdmin: true);
        using var first = host.Client();
        using var second = host.Client();
        await LoginAsync(first, author.Email);
        await LoginAsync(second, reviewer.Email);
        var now = DateTimeOffset.UtcNow;
        var category = Category.Create("review-race", "Review race");
        var markets = Enumerable.Range(1, 7).Select(index =>
        {
            var occurrence = PredictionEvent.Create(category.Id, $"review-{index}", $"Review {index}", null, now.AddDays(-31));
            var market = ProfileEquityContractTests.CreateBinary(occurrence.Id, $"manual-{index}", now.AddDays(-31));
            market.Open(market.OpensAt);
            market.BeginClosing(market.ClosesAt);
            market.CompleteClosing(market.ClosesAt);
            return (occurrence, market);
        }).ToArray();
        var target = markets[0].market;
        await host.WithDbAsync(async db =>
        {
            db.Add(category);
            foreach (var pair in markets) db.AddRange(pair.occurrence, pair.market);
            await db.SaveChangesAsync();
        });
        var dashboard = await second.GetFromJsonAsync<JsonElement>("/api/admin/dashboard");
        var queue = dashboard.GetProperty("queues").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "resolution");
        Assert.Equal(7, queue.GetProperty("count").GetInt32());
        Assert.Equal(5, dashboard.GetProperty("resolutions").GetArrayLength());
        var preview = await JsonOk(await first.PostAsJsonAsync($"/api/admin/markets/{target.Id}/resolution-preview",
            new ResolutionPreviewRequest(target.Outcomes[0].Id, false, "{\"note\":\"Official decision\"}", null, Guid.NewGuid())));
        var id = preview.GetProperty("id").GetGuid();
        var outcomes = await Task.WhenAll(second.PostAsync($"/api/admin/resolutions/{id}/confirm", null),
            first.PostAsJsonAsync($"/api/admin/resolutions/{id}/reject", new { reason = "Source revision received" }));
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, outcomes.Select(x => x.StatusCode).Order());
        await host.WithDbAsync(async db =>
        {
            var signed = outcomes[0].StatusCode == HttpStatusCode.OK;
            Assert.Equal(signed, await db.MarketResolutions.AnyAsync(x => x.Id == id && x.Status == ResolutionStatus.Confirmed));
            Assert.Equal(!signed, await db.Set<RejectedManualResolution>().AnyAsync(x => x.Id == id));
            Assert.Equal(signed ? 1 : 0, await db.OutboxMessages.CountAsync(x => x.Type == "market.resolution-confirmed" && x.MarketId == target.Id));
        });
    }

    [Fact]
    public async Task Manual_preview_rejection_preserves_old_evidence_and_only_the_new_proposal_can_be_signed()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var author = await host.SeedUserAsync(superAdmin: true);
        var reviewer = await host.SeedUserAsync(superAdmin: true);
        using var first = host.Client();
        using var second = host.Client();
        await LoginAsync(first, author.Email);
        await LoginAsync(second, reviewer.Email);
        var now = DateTimeOffset.UtcNow;
        var category = Category.Create("manual-review", "Manual review");
        var occurrence = PredictionEvent.Create(category.Id, "manual-review", "Manual review", null, now.AddDays(-31));
        var market = ProfileEquityContractTests.CreateBinary(occurrence.Id, "replace-result", now.AddDays(-31));
        market.Open(market.OpensAt); market.BeginClosing(market.ClosesAt); market.CompleteClosing(market.ClosesAt);
        var evidence = JsonSerializer.Serialize(new { sourceName = "Official record", note = new string('x', 600) + " final observation",
            sourceTimestamp = now.AddMinutes(-30), apiKey = "obsolete-test-key" });
        var original = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, market.Outcomes[0].Id, author.Id, evidence, null, now);
        foreach (var outcome in market.Outcomes) original.AddPayout(outcome.Id, outcome.Id == original.WinningOutcomeId ? 10000 : 0);
        const string previousMigration = "20261128113756_EconomicCalendarDiscovery";
        await host.WithDbAsync(async db =>
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(previousMigration);
            db.AddRange(category, occurrence, market, original);
            await db.SaveChangesAsync();
            await migrator.MigrateAsync();
        });
        var candidates = await second.GetFromJsonAsync<JsonElement>("/api/admin/resolutions/pending");
        var pending = candidates.EnumerateArray().Single(x => x.GetProperty("marketId").GetString() == market.Id.ToString());
        Assert.EndsWith(" final observation", pending.GetProperty("note").GetString());
        Assert.Equal("Official record", pending.GetProperty("sourceName").GetString());
        Assert.Equal(now.AddMinutes(-30), pending.GetProperty("sourceTimestamp").GetDateTimeOffset());
        var reject = $"/api/admin/resolutions/{original.Id}/reject";
        var reason = new { reason = "The signed official report lists the other outcome" };
        var rejections = await Task.WhenAll(second.PostAsJsonAsync(reject, reason), second.PostAsJsonAsync(reject, reason));
        Assert.All(rejections, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var history = await second.GetFromJsonAsync<JsonElement>($"/api/admin/markets/{market.Id}/resolution-rejections");
        var archived = Assert.Single(history.EnumerateArray());
        Assert.Equal(author.Id, archived.GetProperty("proposedByAdminId").GetGuid());
        Assert.Equal(reviewer.Id, archived.GetProperty("rejectedByAdminId").GetGuid());
        Assert.DoesNotContain("obsolete-test-key", archived.GetProperty("evidenceJson").GetString());
        Assert.Equal(original.Payouts.Select(p => p.Id).Order(),
            JsonDocument.Parse(archived.GetProperty("payoutsJson").GetString()!).RootElement.EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Order());
        var preview = $"/api/admin/markets/{market.Id}/resolution-preview";
        var request = new ResolutionPreviewRequest(market.Outcomes[1].Id, false, evidence, null, Guid.NewGuid(), original.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(preview,
            request with { EvidenceJson = "{\"note\":\"first\",\"note\":\"second\"}" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await first.PostAsJsonAsync(preview, request with { ExpectedRejectedProposalId = null })).StatusCode);
        var responses = await Task.WhenAll(first.PostAsJsonAsync(preview, request), first.PostAsJsonAsync(preview, request));
        var ids = (await Task.WhenAll(responses.Select(JsonOk))).Select(x => x.GetProperty("id").GetGuid()).Distinct().ToArray();
        var newId = Assert.Single(ids);
        Assert.NotEqual(original.Id, newId);
        Assert.Equal(HttpStatusCode.Conflict, (await first.PostAsJsonAsync(preview, request with { Void = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsync($"/api/admin/resolutions/{original.Id}/confirm", null)).StatusCode);
        var confirm = $"/api/admin/resolutions/{newId}/confirm";
        Assert.Equal(HttpStatusCode.Conflict, (await first.PostAsync(confirm, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync(confirm, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync(confirm, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync($"/api/admin/resolutions/{newId}/reject", reason)).StatusCode);
        var audit = await second.GetFromJsonAsync<JsonElement>("/api/admin/audit");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("entityId").GetString() == newId.ToString() &&
            x.GetProperty("actorType").GetString() == "admin" && x.GetProperty("actor").GetString() == reviewer.Id.ToString() &&
            x.GetProperty("action").GetString() == "confirm");
        Assert.Contains(audit.EnumerateArray(), x => x.GetProperty("entityId").GetString() == original.Id.ToString() &&
            x.GetProperty("actor").GetString() == reviewer.Id.ToString() && x.GetProperty("action").GetString() == "reject");
        await host.WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.OutboxMessages.CountAsync(x => x.MarketId == market.Id && x.Type == "market.resolution-confirmed"));
            var baseline = await db.MarketResolutions.SingleAsync(x => x.MarketId == market.Id);
            Assert.Equal(market.Outcomes[1].Id, baseline.WinningOutcomeId);
            Assert.Equal(ResolutionStatus.Confirmed, baseline.Status);
            var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(previousMigration));
            Assert.Contains("Rejected manual resolution history exists", downgrade.MessageText);
            var mutation = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE rejected_manual_resolutions SET \"Reason\" = 'changed' WHERE \"Id\" = {original.Id}"));
            Assert.Contains("immutable", mutation.MessageText);
        });
    }
}
