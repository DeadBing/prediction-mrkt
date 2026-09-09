using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Fact]
    public async Task Mm_capital_routes_require_admin_and_csrf_before_mutations()
    {
        await using var host = await Host.CreateAsync();
        var admin = await host!.SeedUserAsync(admin: true);
        var user = await host.SeedUserAsync();
        var route = $"/api/admin/markets/{Guid.NewGuid()}/market-maker/capital";
        using var anonymous = host.Client();
        using var participant = host.Client();
        using var actor = host.Client();
        await LoginAsync(participant, user.Email);
        await LoginAsync(actor, admin.Email);
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        foreach (var suffix in new[] { "/proposals", $"/proposals/{Guid.NewGuid()}/confirm" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(route + suffix, new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await participant.PostAsJsonAsync(route + suffix, new { })).StatusCode);
            var rejected = await actor.PostAsJsonAsync(route + suffix, new { });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("csrf_validation_failed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await participant.GetAsync(route)).StatusCode);
    }

    [Fact]
    public async Task Mm_capital_http_contract_preserves_atoms_and_independent_administrator_approval()
    {
        await using var host = await Host.CreateAsync(postgres: true, mmPilot: true);
        if (host is null) return;
        var proposer = await host.SeedUserAsync(admin: true);
        var approver = await host.SeedUserAsync(admin: true);
        Guid marketId;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var category = Category.Create($"mm-api-{Guid.NewGuid():N}", "MM API test");
            var ev = PredictionEvent.Create(category.Id, $"mm-api-{Guid.NewGuid():N}", "MM API test", null, now);
            var market = Market.Create(ev.Id, $"mm-api-{Guid.NewGuid():N}", "MM API test", "Immutable API test rules",
                MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
            market.AddOutcome("yes", "Yes", 5000, 0); market.AddOutcome("no", "No", 5000, 1);
            var legacy = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "Legacy collateral", now); legacy.Credit(500_000, now);
            var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", now); treasury.Credit(2_000_000, now);
            db.AddRange(category, ev, market, legacy, treasury, MarketMakerConfig.Create(market.Id, legacy.Id, now));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IMarketProvisioningService>().OpenAsync(market.Id);
            marketId = market.Id;
        }
        using var first = host.Client(); using var second = host.Client();
        await LoginAsync(first, proposer.Email); await LoginAsync(second, approver.Email);
        var route = $"/api/admin/markets/{marketId}/market-maker/capital";
        var empty = await first.GetAsync(route);
        Assert.Equal("no-store", empty.Headers.CacheControl!.ToString());
        Assert.Equal(JsonValueKind.Null, (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("capital").ValueKind);
        var request = new MarketMakerCapitalRequest(Guid.NewGuid(), 1_000_000, 100_000, 20, 200, 3, 100, 10, 200_000, 100, "Approve isolated API pilot");
        var proposed = await first.PostAsJsonAsync(route + "/proposals", request);
        Assert.Equal(HttpStatusCode.OK, proposed.StatusCode);
        var body = await proposed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(proposer.Id, body.GetProperty("proposedBy").GetGuid());
        Assert.Equal(0, body.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(1_000_000, body.GetProperty("request").GetProperty("capitalAtoms").GetInt64());
        Assert.Equal(TimeSpan.Zero, body.GetProperty("createdAt").GetDateTimeOffset().Offset);
        var confirm = route + $"/proposals/{request.Id}/confirm";
        var selfApproval = await first.PostAsJsonAsync(confirm, new { });
        Assert.Equal(HttpStatusCode.BadRequest, selfApproval.StatusCode);
        Assert.Equal("mm_capital_second_admin_required", (await selfApproval.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        var approved = await second.PostAsJsonAsync(confirm, new { });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(approver.Id, (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmedBy").GetGuid());
        var snapshot = await first.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("pendingProposal").ValueKind);
        var capital = snapshot.GetProperty("capital");
        Assert.Equal(1_000_000, capital.GetProperty("fundedAtoms").GetInt64());
        Assert.Equal(800_000, capital.GetProperty("availableAtoms").GetInt64());
        Assert.Equal(0, capital.GetProperty("risk").GetProperty("worstLossAtoms").GetInt64());
        Assert.Equal(2, capital.GetProperty("risk").GetProperty("outcomes").GetArrayLength());
        Assert.Equal(100_000, snapshot.GetProperty("pilotUsedRiskAtoms").GetInt64());
        Assert.True(snapshot.GetProperty("runtimeEnabled").GetBoolean());
        var monitor = await first.GetFromJsonAsync<JsonElement>($"/api/admin/markets/{marketId}/market-maker");
        Assert.False(monitor.GetProperty("config").GetProperty("enabled").GetBoolean());
        Assert.Equal(capital.GetProperty("accountId").GetGuid(), monitor.GetProperty("config").GetProperty("systemAccountId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsJsonAsync(confirm, new { })).StatusCode);
        await using var auditScope = host.Factory.Services.CreateAsyncScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var confirmedAudit = await auditDb.OutboxMessages.SingleAsync(x => x.Type == "admin.mm-capital-confirmed");
        var metadata = AdminActionAudit.ReadMetadata(confirmedAudit.PayloadJson);
        Assert.NotNull(metadata);
        Assert.Equal(approver.Id, metadata.ActorId);
        Assert.Equal(marketId.ToString(), metadata.EntityId);
        Assert.Equal(request.Reason, metadata.Reason);
    }
}
