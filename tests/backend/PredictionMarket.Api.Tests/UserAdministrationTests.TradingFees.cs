using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trading_fee_public_order_rejects_a_stale_profile_as_conflict_without_economic_mutation(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres);
        if (host is null) return;
        var user = await host.SeedUserAsync();
        Guid marketId, outcomeId, accountId;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var category = Category.Create("stale-fee-api", "Stale fee API");
            var occurrence = PredictionEvent.Create(category.Id, "stale-fee-api", "Stale fee API", null, now);
            var market = Market.Create(occurrence.Id, "stale-fee-api", "Stale fee API", "Public trading fee rules",
                MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
            outcomeId = market.AddOutcome("yes", "Yes", 5000, 0).Id;
            market.AddOutcome("no", "No", 5000, 1); market.Open(now);
            var wallet = await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == user.Id);
            wallet.Credit(100_000, now); accountId = wallet.Id;
            db.AddRange(category, occurrence, market); await db.SaveChangesAsync(); marketId = market.Id;
        }
        using var client = host.Client(); await LoginAsync(client, user.Email);
        var request = new PlaceOrderRequest(marketId, outcomeId, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            5000, 2, Guid.NewGuid(), Guid.NewGuid(), 0);
        var response = await client.PostAsJsonAsync("/api/orders", request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(409, problem.GetProperty("status").GetInt32());
        Assert.Equal("trading_fee_profile_changed", problem.GetProperty("detail").GetString());
        await using var verifyScope = host.Factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var after = await verify.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == accountId);
        Assert.Equal(100_000, after.AvailableAtoms); Assert.Equal(0, after.ReservedAtoms);
        Assert.False(await verify.Orders.AnyAsync(x => x.AccountId == accountId));
        Assert.False(await verify.Fills.AnyAsync(x => x.MarketId == marketId));
        Assert.False(await verify.LedgerEntries.AnyAsync(x => x.AccountId == accountId));
        Assert.False(await verify.OutboxMessages.AnyAsync(x => x.MarketId == marketId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trading_fee_settings_require_super_admin_csrf_and_current_revision(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres);
        if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true);
        var super = await host.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        Guid categoryId;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var category = Category.Create("fees-api", "Fees API"); db.Add(category);
            await db.SaveChangesAsync(); categoryId = category.Id;
        }
        using var anonymous = host.Client(); using var regular = host.Client(); using var privileged = host.Client(); using var participant = host.Client();
        await LoginAsync(regular, admin.Email); await LoginAsync(privileged, super.Email); await LoginAsync(participant, user.Email);
        const string route = "/api/admin/trading-fees";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await participant.GetAsync(route)).StatusCode);
        var read = await regular.GetAsync(route);
        Assert.Equal("no-store", read.Headers.CacheControl!.ToString());
        var initial = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(initial.GetProperty("settings").GetProperty("canEdit").GetBoolean());
        Assert.Equal(0.04m, initial.GetProperty("settings").GetProperty("takerFeeRate").GetDecimal());
        Assert.Equal(0m, initial.GetProperty("settings").GetProperty("makerFeeRate").GetDecimal());
        Assert.Equal(0, initial.GetProperty("revenue").GetProperty("totalRevenueAtoms").GetInt64());
        Assert.Equal(0m, initial.GetProperty("revenue").GetProperty("effectiveFeeRate").GetDecimal());
        Assert.Equal(TimeSpan.Zero, initial.GetProperty("revenue").GetProperty("todayStart").GetDateTimeOffset().Offset);
        var request = new TradingFeeSettingsRequest(0, 0.05m, 0.01m, [new(categoryId, null, 0m)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await regular.PutAsJsonAsync(route, request)).StatusCode);
        privileged.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var csrfRejected = await privileged.PutAsJsonAsync(route, request);
        Assert.Equal(HttpStatusCode.BadRequest, csrfRejected.StatusCode);
        Assert.Equal("csrf_validation_failed", (await csrfRejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await CsrfAsync(privileged);
        var response = await privileged.PutAsJsonAsync(route, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await response.Content.ReadFromJsonAsync<JsonElement>();
        var settings = saved.GetProperty("settings");
        Assert.True(settings.GetProperty("canEdit").GetBoolean());
        Assert.Equal(1, settings.GetProperty("revision").GetInt64());
        Assert.Equal(0.05m, settings.GetProperty("takerFeeRate").GetDecimal());
        var categoryRow = settings.GetProperty("categories").EnumerateArray().Single(x => x.GetProperty("categoryId").GetGuid() == categoryId);
        Assert.Equal(JsonValueKind.Null, categoryRow.GetProperty("takerFeeRate").ValueKind);
        Assert.Equal(0m, categoryRow.GetProperty("makerFeeRate").GetDecimal());
        Assert.Equal(0.05m, categoryRow.GetProperty("effectiveTakerFeeRate").GetDecimal());
        Assert.Equal(0m, categoryRow.GetProperty("effectiveMakerFeeRate").GetDecimal());
        var stale = await privileged.PutAsJsonAsync(route, request);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("trading_fee_settings_revision_conflict", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await using var auditScope = host.Factory.Services.CreateAsyncScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Single(await auditDb.OutboxMessages.Where(x => x.Type == "admin.trading-fee-settings").ToListAsync());
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.000001")]
    [InlineData("0.0000001")]
    public async Task Trading_fee_settings_reject_invalid_rates_without_writing_audit(string rate)
    {
        await using var host = await Host.CreateAsync();
        var super = await host!.SeedUserAsync(admin: true, superAdmin: true);
        using var client = host.Client(); await LoginAsync(client, super.Email);
        var rejected = await client.PutAsJsonAsync("/api/admin/trading-fees", new TradingFeeSettingsRequest(0, decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture), 0, []));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("trading_fee_rate_invalid", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>().OutboxMessages.AnyAsync(x => x.Type == "admin.trading-fee-settings"));
    }
}
