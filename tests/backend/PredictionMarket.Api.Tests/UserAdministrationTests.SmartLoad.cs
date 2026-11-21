using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    // Only the isolated load host substitutes ingress quotas. Authentication, CSRF, transactions
    // and economic limits run normally. No requests are made to an operator-supplied API.
    private static void ConfigureLoadLimiters(IServiceCollection services)
    {
        services.RemoveAll<IConfigureOptions<RateLimiterOptions>>();
        services.AddRateLimiter(options =>
        {
            foreach (var name in new[] { AuthPolicies.AuthRateLimit, AuthPolicies.OrderRateLimit,
                AuthPolicies.MediaRateLimit, AuthPolicies.HistoryRateLimit, AuthPolicies.WhiteLabelRateLimit })
                options.AddPolicy(name, _ => RateLimitPartition.GetNoLimiter("isolated-load"));
        });
    }

    private sealed class SmartLoadFactAttribute : FactAttribute
    {
        public SmartLoadFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("SMART_MM_HTTP_LOAD") != "1")
                Skip = "Set SMART_MM_HTTP_LOAD=1 for the 10,000-scenario HTTP/PostgreSQL run.";
        }
    }

    [SmartLoadFact]
    public async Task Smart_load_ten_thousand_authenticated_http_scenarios()
    {
        await using var host = await Host.CreateAsync(postgres: true, smartLoad: true);
        Assert.NotNull(host);
        var admin = await host.SeedUserAsync(admin: true, superAdmin: true);
        var first = await host.SeedUserAsync();
        var second = await host.SeedUserAsync();
        using var buyer = host.Client(); using var peer = host.Client();
        await LoginAsync(buyer, first.Email); await LoginAsync(peer, second.Email);
        var markets = await SeedSmartHttpMarketsAsync(host, admin.Id, first.Id, second.Id, [100, 200, 400, 700]);

        var elapsed = Stopwatch.StartNew();
        await Task.WhenAll(markets.Select(async market =>
        {
            for (var i = 0; i < 2500; i++)
            {
                var step = i % 4;
                var request = new PlaceOrderRequest(market.Market, step is 0 or 2 ? market.Yes : market.No,
                    OrderSide.Buy, step == 0 ? OrderTimeInForce.GoodTillCancelled : OrderTimeInForce.ImmediateOrCancel,
                    step == 0 ? 2000 : step == 1 ? 8000 : 9900, 1 + i / 4 % 4, Guid.NewGuid());
                var client = step == 1 ? peer : buyer;
                using var response = await client.PostAsJsonAsync("/api/orders", request);
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(step == 0 ? 0L : request.Quantity, result.GetProperty("filledQuantity").GetInt64());
            }
        }));
        await using var verification = host.Factory.Services.CreateAsyncScope();
        var verify = verification.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        Assert.Equal(10000, await verify.Orders.CountAsync(o => o.Source != OrderSource.MarketMaker));
        Assert.True(await verify.AutomaticExecutionRecords.AnyAsync(r => r.LiquiditySource == "P2P"));
        Assert.True(await verify.AutomaticExecutionRecords.AnyAsync(r => r.LiquiditySource == "SmartMM"));
        Assert.False(await verify.LedgerEntries.GroupBy(e => e.JournalId).AnyAsync(g => g.Sum(e => e.AmountAtoms) != 0));
        Console.WriteLine($"10,000 HTTP order scenarios, four concurrent markets, {elapsed.Elapsed.TotalSeconds:F1} seconds.");
    }

    [Fact]
    public async Task Automatic_order_preview_rolls_back_fills_fees_quotes_and_outbox_then_matches_submission()
    {
        await using var host = await Host.CreateAsync(postgres: true, smartMm: true);
        if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync(); var peer = await host.SeedUserAsync();
        var market = (await SeedSmartHttpMarketsAsync(host, admin.Id, user.Id, peer.Id, [200])).Single();
        using var client = host.Client(); await LoginAsync(client, user.Email);
        var request = new PlaceOrderRequest(market.Market, market.Yes, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, 6000, 25, Guid.NewGuid());
        async Task<(int Orders, int Fills, int Journals, int Outbox, long Sold, long Cash)> State()
        {
            await using var scope = host.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            return (await db.Orders.CountAsync(), await db.Fills.CountAsync(), await db.LedgerJournals.CountAsync(),
                await db.OutboxMessages.CountAsync(), (await db.AutomaticMarketStates.SingleAsync()).NetYesContracts,
                (await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == user.Id)).AvailableAtoms);
        }
        var before = await State();
        using var preview = await client.PostAsJsonAsync("/api/orders/preview", request);
        preview.EnsureSuccessStatusCode();
        Assert.True(preview.Headers.CacheControl!.NoStore);
        var estimate = await preview.Content.ReadFromJsonAsync<OrderExecutionEstimate>();
        Assert.NotNull(estimate); Assert.Equal(25, estimate.FilledQuantity); Assert.True(estimate.FeeAtoms > 0);
        Assert.Equal(before, await State());
        using var placed = await client.PostAsJsonAsync("/api/orders", request);
        placed.EnsureSuccessStatusCode();
        var fills = (await placed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("fills").EnumerateArray().ToArray();
        Assert.Equal(estimate.GrossAtoms, fills.Sum(f => f.GetProperty("grossAtoms").GetInt64()));
        Assert.Equal(estimate.FeeAtoms, fills.Sum(f => f.GetProperty("feeAtoms").GetInt64()));
        Assert.Equal(25, (await State()).Sold);
    }

    private static async Task<List<(Guid Market, Guid Yes, Guid No)>> SeedSmartHttpMarketsAsync(
        Host host, Guid adminId, Guid firstId, Guid secondId, int[] curves)
    {
        var markets = new List<(Guid Market, Guid Yes, Guid No)>();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var now = DateTimeOffset.UtcNow;
            var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Load Treasury", now);
            treasury.Credit(800_000_000, now);
            var category = Category.Create("load", "Load");
            db.AddRange(treasury, category);
            foreach (var id in new[] { firstId, secondId })
                (await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == id)).Credit(500_000_000, now);
            var controls = scope.ServiceProvider.GetRequiredService<IAutomaticTradingControlService>();
            await db.SaveChangesAsync();
            var limits = new { capitalAtoms = 800_000_000, globalRiskLimitAtoms = 50_000_000,
                categoryRiskLimitAtoms = 50_000_000, dailyVolumeLimitAtoms = 800_000_000, monthlyVolumeLimitAtoms = 800_000_000,
                maxMmExposurePerUserAtoms = 800_000_000, dailyStopLossAtoms = 50_000_000, monthlyStopLossAtoms = 50_000_000 };
            static Dictionary<string, JsonElement> Fields(object value) =>
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;
            var saved = await controls.SaveAsync(adminId, new(0, "Global", null, Fields(limits), false, "Load fixture limits"));
            foreach (int b in curves)
            {
                var occurrence = PredictionEvent.Create(category.Id, $"load-{b}", $"Load {b}", null, now);
                var market = Market.Create(occurrence.Id, $"load-{b}", "Load", "Test rules", MarketTemplate.ManualBinary,
                    now.AddHours(-1), now.AddDays(1), now.AddHours(-2));
                var yes = market.AddOutcome("yes", "Yes", 5000, 0); var no = market.AddOutcome("no", "No", 5000, 1);
                market.Open(now);
                var reserve = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, $"Load {b}", now);
                db.AddRange(occurrence, market, reserve, MarketCollateral.Create(market.Id, reserve.Id));
                await db.SaveChangesAsync();
                saved = await controls.SaveAsync(adminId, new(saved.Revision, "Market", market.Id, Fields(new { lmsrB = b }), false, "Prepare load curve"));
                await controls.FundAsync(adminId, market.Id, new(saved.Revision, Guid.NewGuid(), 100_000_000, 5_000_000, 8_000, "Fund load market"));
                saved = await controls.SaveAsync(adminId, new(saved.Revision, "Market", market.Id,
                    Fields(new { lmsrB = b, tradingMode = "Automatic", automaticEnabled = true }), true, "Activate funded load market"));
                markets.Add((market.Id, yes.Id, no.Id));
            }
        }

        return markets;
    }
}
