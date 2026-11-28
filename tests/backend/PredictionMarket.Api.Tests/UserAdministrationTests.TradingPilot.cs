using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    private const string TradingPilotUrl = "/api/admin/trading-pilot";

    [Fact]
    public async Task Trading_pilot_dashboard_requires_platform_operations_and_distinguishes_missing_and_invalid_reports()
    {
        await using var host = await Host.CreateAsync();
        var path = Path.Combine(Path.GetTempPath(), $"pilot-{Guid.NewGuid():N}.json");
        host!.Factory.Services.GetRequiredService<IConfiguration>()["TradingPilot:ReportPath"] = path;
        using var client = host.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(TradingPilotUrl)).StatusCode);
        var brand = await host.SeedWhiteLabelAsync("pilot-role");
        var owner = await host.SeedAdminAsync(brand, AdminPermissions.OwnerRoleId);
        using var brandClient = host.Client();
        await LoginAsync(brandClient, owner.Email);
        Assert.Equal(HttpStatusCode.Forbidden, (await brandClient.GetAsync(TradingPilotUrl)).StatusCode);

        var admin = await host.SeedUserAsync(superAdmin: true);
        await LoginAsync(client, admin.Email);
        using var missing = await client.GetAsync(TradingPilotUrl);
        Assert.True(missing.Headers.CacheControl?.NoStore);
        Assert.Equal("Disabled", (await JsonOk(missing)).GetProperty("status").GetString());
        try
        {
            foreach (var invalid in new[] { "{", "{}", new string(' ', 256 * 1024 + 1) })
            {
                await File.WriteAllTextAsync(path, invalid);
                using var broken = await client.GetAsync(TradingPilotUrl);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, broken.StatusCode);
                Assert.True(broken.Headers.CacheControl?.NoStore);
                var body = await broken.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("trading_pilot_report_unavailable", body.GetProperty("error").GetString());
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("Running", 299, 1, "Running")]
    [InlineData("Running", 300, 1, "Stale")]
    [InlineData("Running", 0, 0, "Cleanup")]
    [InlineData("Cleanup", 300, -1, "Stale")]
    [InlineData("Completed", 300, -1, "Completed")]
    public async Task Trading_pilot_dashboard_uses_the_deadline_and_heartbeat(string status, int ageSeconds,
        int remainingSeconds, string expected)
    {
        await using var host = await Host.CreateAsync();
        await using var scope = host!.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var now = DateTimeOffset.UtcNow;
        var run = new TradingPilotDashboard.Snapshot(status, now.AddDays(-30), now.AddSeconds(remainingSeconds),
            now.AddSeconds(-ageSeconds), [], 0, 0, 0, []);
        Assert.Equal(expected, (await TradingPilotDashboard.BuildAsync(run, db, now, default)).Status);
    }

    [Fact]
    public async Task Trading_pilot_dashboard_postgres_counts_whole_execution_groups_and_only_pilot_fees()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var admin = await host.SeedUserAsync(superAdmin: true);
        var first = await host.SeedUserAsync();
        var second = await host.SeedUserAsync();
        var participant = await host.SeedUserAsync();
        var other = await host.SeedUserAsync();
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        var now = start.AddMinutes(55);
        Guid[] botWallets = [];
        await host.WithDbAsync(async db =>
        {
            var wallets = await db.WalletAccounts.Where(w => w.OwnerUserId != null)
                .ToDictionaryAsync(w => w.OwnerUserId!.Value, w => w.Id);
            var botA = wallets[first.Id];
            var botB = wallets[second.Id];
            var outsider = wallets[participant.Id];
            botWallets = [botA, botB];
            var category = Category.Create("pilot", "Pilot");
            var occurrence = PredictionEvent.Create(category.Id, "pilot", "Pilot", null, start);
            var market = Market.Create(occurrence.Id, "pilot-market", "Pilot", "Test rules", MarketTemplate.ManualBinary,
                start.AddHours(-2), now.AddHours(1), start.AddHours(-3));
            var yes = market.AddOutcome("yes", "Yes", 4000, 0);
            var no = market.AddOutcome("no", "No", 6000, 1);
            market.Open(start.AddHours(-2));
            var profile = TradingFeeProfile.Create(category.Id, 1, 0.04m, 0.01m, admin.Id, start);
            db.AddRange(category, occurrence, market, profile);
            long sequence = 0;
            Order Place(Guid wallet, Guid outcome, OrderSide side, int price, DateTimeOffset at)
            {
                var order = Order.Create(wallet, market.Id, outcome, side, OrderTimeInForce.GoodTillCancelled,
                    OrderSource.Limit, price, 1, Guid.NewGuid(), ++sequence, at);
                db.Add(order);
                return order;
            }
            void Mint(Guid makerWallet, Guid takerWallet, DateTimeOffset at)
            {
                var maker = Place(makerWallet, yes.Id, OrderSide.Buy, 4000, at);
                var taker = Place(takerWallet, no.Id, OrderSide.Buy, 6000, at);
                var group = Guid.NewGuid();
                var index = 0;
                foreach (var order in new[] { maker, taker })
                {
                    var leg = Fill.CreateCompleteSet(maker, taker, order, order.LimitPriceAtoms, 1, at, index++, group);
                    leg.ApplyFees(profile);
                    order.ApplyFill(1, at);
                    db.Add(leg);
                }
            }
            Mint(botA, botB, start.AddMinutes(-1)); // Outside the run.
            Mint(botA, botB, start);
            Mint(botA, outsider, now); // Both legs contribute to gross, only the maker fee belongs to a bot.
            Mint(outsider, wallets[other.Id], now);
            var sell = Place(botB, yes.Id, OrderSide.Sell, 4000, now);
            var buy = Place(outsider, yes.Id, OrderSide.Buy, 4000, now);
            var trade = Fill.Create(sell, buy, 1, now);
            trade.ApplyFees(profile);
            sell.ApplyFill(1, now);
            buy.ApplyFill(1, now);
            db.Add(trade);
            Place(botB, no.Id, OrderSide.Buy, 4000, now);
        });

        var path = Path.Combine(Path.GetTempPath(), $"pilot-{Guid.NewGuid():N}.json");
        host.Factory.Services.GetRequiredService<IConfiguration>()["TradingPilot:ReportPath"] = path;
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new {
                status = "Completed", startsAt = start, endsAt = now.AddMinutes(-1), updatedAt = now,
                walletIds = botWallets, markets = 1, eligibleNow = 0, rejections = 2, recent = Array.Empty<object>()
            }));
            using var client = host.Client();
            await LoginAsync(client, admin.Email);
            var report = await JsonOk(await client.GetAsync(TradingPilotUrl));
            Assert.Equal("Completed", report.GetProperty("status").GetString());
            Assert.Equal(2, report.GetProperty("accounts").GetInt32());
            Assert.Equal(5, report.GetProperty("orders").GetInt32());
            Assert.Equal(3, report.GetProperty("trades").GetInt32());
            Assert.Equal(1, report.GetProperty("botVsBotTrades").GetInt32());
            Assert.Equal(2, report.GetProperty("botVsOtherTrades").GetInt32());
            Assert.Equal(24_000, report.GetProperty("volumeAtoms").GetInt64());
            Assert.Equal(168, report.GetProperty("feesAtoms").GetInt64());
            Assert.False(report.TryGetProperty("walletIds", out _));
        }
        finally { File.Delete(path); }
    }
}
