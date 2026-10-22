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
    public async Task Mm_model_preview_requires_super_admin_and_csrf_and_returns_explicit_unavailability()
    {
        await using var host = await Host.CreateAsync();
        var super = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var ordinary = await host.SeedUserAsync(admin: true);
        using var anonymous = host.Client(); using var actor = host.Client(); using var limited = host.Client();
        await LoginAsync(actor, super.Email); await LoginAsync(limited, ordinary.Email);
        var route = $"/api/admin/markets/{Guid.NewGuid()}/market-maker/valuation";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(route, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync(route, new { })).StatusCode);
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(route, new { })).StatusCode);
        await LoginAsync(actor, super.Email);
        var response = await actor.PostAsJsonAsync(route, new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("available").GetBoolean());
        Assert.Equal("mm_model_market_not_found", json.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("valuation").ValueKind);
    }

    [Fact]
    public async Task Mm_capital_routes_require_admin_and_csrf_before_mutations()
    {
        await using var host = await Host.CreateAsync();
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        var limited = await host.SeedUserAsync(admin: true);
        var route = $"/api/admin/markets/{Guid.NewGuid()}/market-maker/capital";
        using var anonymous = host.Client();
        using var participant = host.Client();
        using var actor = host.Client();
        using var ordinaryAdmin = host.Client();
        await LoginAsync(participant, user.Email);
        await LoginAsync(actor, admin.Email);
        await LoginAsync(ordinaryAdmin, limited.Email);
        actor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        foreach (var suffix in new[] { "/proposals", $"/proposals/{Guid.NewGuid()}/confirm", $"/proposals/{Guid.NewGuid()}/valuation" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(route + suffix, new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await participant.PostAsJsonAsync(route + suffix, new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ordinaryAdmin.PostAsJsonAsync(route + suffix, new { })).StatusCode);
            var rejected = await actor.PostAsJsonAsync(route + suffix, new { });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("csrf_validation_failed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await participant.GetAsync(route)).StatusCode);
    }

    [Theory]
    [InlineData(MarketTemplate.ManualBinary)]
    [InlineData(MarketTemplate.PriceDirection)]
    [InlineData(MarketTemplate.MutuallyExclusive)]
    [InlineData(MarketTemplate.EconomicRelease)]
    [InlineData(MarketTemplate.NaturalEarthquake)]
    [InlineData(MarketTemplate.NaturalWeather)]
    [InlineData(MarketTemplate.FootballMatch)]
    public async Task Mm_capital_http_contract_preserves_atoms_and_single_super_administrator_approval(MarketTemplate template)
    {
        await using var host = await Host.CreateAsync(postgres: true, mmPilot: true);
        if (host is null) return;
        var proposer = await host.SeedUserAsync(admin: true, superAdmin: true);
        var approver = await host.SeedUserAsync(admin: true, superAdmin: true);
        Guid marketId;
        Dictionary<Guid, int> probabilities;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var category = Category.Create($"mm-api-{Guid.NewGuid():N}", "MM API test");
            var ev = PredictionEvent.Create(category.Id, $"mm-api-{Guid.NewGuid():N}", "MM API test", null, now);
            var market = Market.Create(ev.Id, $"mm-api-{Guid.NewGuid():N}", "MM API test", "Immutable API test rules",
                MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
            market.AddOutcome("yes", "Yes", 5000, 0); market.AddOutcome("no", "No", 5000, 1);
            probabilities = market.Outcomes.ToDictionary(x => x.Id, x => x.InitialProbabilityBps);
            var legacy = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "Legacy collateral", now); legacy.Credit(500_000, now);
            var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", now); treasury.Credit(2_000_000, now);
            db.AddRange(category, ev, market, legacy, treasury, MarketMakerConfig.Create(market.Id, legacy.Id, now));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IMarketProvisioningService>().OpenAsync(market.Id);
            db.Entry(market).Property(x => x.Template).CurrentValue = template;
            await db.SaveChangesAsync();
            marketId = market.Id;
        }
        using var first = host.Client(); using var second = host.Client();
        await LoginAsync(first, proposer.Email); await LoginAsync(second, approver.Email);
        var route = $"/api/admin/markets/{marketId}/market-maker/capital";
        var empty = await first.GetAsync(route);
        Assert.Equal("no-store", empty.Headers.CacheControl!.ToString());
        Assert.Equal(JsonValueKind.Null, (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("capital").ValueKind);
        var evidenceAt = DateTimeOffset.UtcNow;
        var request = new MarketMakerCapitalRequest(Guid.NewGuid(), 1_000_000, 100_000, 20, 200, 3, 100, 10, 200_000, 100, "Approve isolated API pilot",
            new MarketMakerFairValue("Independent API test evidence", evidenceAt, evidenceAt.AddMinutes(15), probabilities));
        var proposed = await first.PostAsJsonAsync(route + "/proposals", request);
        Assert.Equal(HttpStatusCode.OK, proposed.StatusCode);
        var body = await proposed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(proposer.Id, body.GetProperty("proposedBy").GetGuid());
        Assert.Equal(0, body.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(1_000_000, body.GetProperty("request").GetProperty("capitalAtoms").GetInt64());
        Assert.False(body.GetProperty("request").TryGetProperty("replacesProposalId", out _));
        Assert.Equal(TimeSpan.Zero, body.GetProperty("createdAt").GetDateTimeOffset().Offset);
        if (template == MarketTemplate.ManualBinary)
        {
            var refresh = await first.PostAsJsonAsync(route + $"/proposals/{request.Id}/valuation", request with { Id = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
            Assert.True(refresh.Headers.CacheControl!.NoStore);
            Assert.Equal("mm_capital_invalid_proposal", (await refresh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
            var unchanged = await first.GetFromJsonAsync<JsonElement>(route);
            Assert.Equal(request.Id, unchanged.GetProperty("pendingProposal").GetProperty("id").GetGuid());
            Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("capital").ValueKind);
        }
        var confirm = route + $"/proposals/{request.Id}/confirm";
        var selfApproval = await first.PostAsJsonAsync(confirm, new { });
        Assert.Equal(HttpStatusCode.OK, selfApproval.StatusCode);
        var approved = await first.PostAsJsonAsync(confirm, new { });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(proposer.Id, (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmedBy").GetGuid());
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
        Assert.Equal(request.FairValue!.ValidUntil, monitor.GetProperty("fairValueValidUntil").GetDateTimeOffset());
        Assert.Equal(capital.GetProperty("accountId").GetGuid(), monitor.GetProperty("config").GetProperty("systemAccountId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsJsonAsync(confirm, new { })).StatusCode);
        Assert.Equal(request.FairValue!.ValidUntil, capital.GetProperty("fairValue").GetProperty("validUntil").GetDateTimeOffset());
        var settings = new MarketMakerConfiguration(capital.GetProperty("accountId").GetGuid(), true,
            MaxCashBudgetAtoms: 200_000, MaxInventoryPerOutcome: 100, Reason: "Start reviewed valuation");
        var mmRoute = $"/api/admin/markets/{marketId}/market-maker";
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var categoryId = await (from market in db.Markets join occurrence in db.Events on market.EventId equals occurrence.Id
                where market.Id == marketId select occurrence.CategoryId).SingleAsync();
            var central = await db.SystemTradingSettings.SingleAsync();
            var global = RiskProfile.Create(null, 1, proposer.Id, now, 1_000_000, 1_000_000, 1_000_000,
                10_000_000, 100_000_000, 1_000_000, 1_000_000, 1_000_000);
            var categoryProfile = RiskProfile.Create(categoryId, 1, proposer.Id, now, null, null, null, null, null, null, null, null);
            central.Update(SystemTradingSettings.ExchangeWithMm, global.Id, 3, 4, now);
            db.AddRange(global, categoryProfile, MarketMakingCategorySettings.Create(categoryId, true, categoryProfile.Id, now));
            await db.SaveChangesAsync();
        }
        var started = await first.PutAsJsonAsync(mmRoute, settings);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.True((await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refreshed").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsJsonAsync(mmRoute + "/kill-switch", new { active = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.PutAsJsonAsync(mmRoute, settings with { Enabled = false, Reason = "Operator stopped pilot" })).StatusCode);
        await using var auditScope = host.Factory.Services.CreateAsyncScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var confirmedAudit = await auditDb.OutboxMessages.SingleAsync(x => x.Type == "admin.mm-capital-confirmed");
        var metadata = AdminActionAudit.ReadMetadata(confirmedAudit.PayloadJson);
        Assert.NotNull(metadata);
        Assert.Equal(proposer.Id, metadata.ActorId);
        Assert.Equal(marketId.ToString(), metadata.EntityId);
        Assert.Equal(request.Reason, metadata.Reason);
        var switches = await auditDb.OutboxMessages.Where(x => x.Type == "admin.mm-switch").OrderBy(x => x.OccurredAt).ToArrayAsync();
        Assert.Equal(3, switches.Length);
        var switchActors = switches.Select(x => AdminActionAudit.ReadMetadata(x.PayloadJson)!.ActorId).ToArray();
        Assert.Equal(new[] { proposer.Id, approver.Id, proposer.Id }, switchActors);
        Assert.Equal("Emergency MM stop", AdminActionAudit.ReadMetadata(switches[1].PayloadJson)!.Reason);
        using var switchJson = JsonDocument.Parse(switches[1].PayloadJson);
        using var beforeSwitch = JsonDocument.Parse(switchJson.RootElement.GetProperty("before").GetString()!);
        using var afterSwitch = JsonDocument.Parse(switchJson.RootElement.GetProperty("after").GetString()!);
        Assert.False(beforeSwitch.RootElement.GetProperty("KillSwitch").GetBoolean());
        Assert.True(afterSwitch.RootElement.GetProperty("KillSwitch").GetBoolean());
    }
}
