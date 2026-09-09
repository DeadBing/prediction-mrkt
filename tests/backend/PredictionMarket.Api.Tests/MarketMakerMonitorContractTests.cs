using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class MarketMakerMonitorContractTests
{
    [Fact]
    public async Task Monitor_returns_persisted_error_heartbeat_quotes_and_exact_market_bid_reservations()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = new DateTimeOffset(2026, 9, 9, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "mm-monitor", "MM monitor", "Immutable rules", MarketTemplate.ManualBinary,
            now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var mm = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM", now);
        mm.Credit(100_000, now);
        mm.Reserve(49_000, now);
        var position = Position.Create(mm.Id, yes.Id);
        position.Mint(10);
        position.Reserve(2);
        var config = MarketMakerConfig.Create(market.Id, mm.Id, now);
        config.Update(true, 200, 3, 100, 10, 100_000, 100, now);
        var state = MarketMakerState.Create(market.Id, now);
        state.RecordSuccess(0, now.AddSeconds(-20));
        state.RecordError("cleanup pending", now);
        db.AddRange(market, mm, position, config, state,
            Order.Create(mm.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
                OrderSource.MarketMaker, 4_900, 10, Guid.NewGuid(), 1, now),
            Order.Create(mm.Id, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
                OrderSource.MarketMaker, 5_100, 2, Guid.NewGuid(), 2, now));
        await db.SaveChangesAsync();
        var runtime = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["MarketMaker:Enabled"] = "true" }).Build();
        var context = new DefaultHttpContext();
        var result = await AdminEndpoints.GetMarketMakerAsync(market.Id, context, db, runtime, new Clock(now), CancellationToken.None);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var root = json.RootElement;
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.True(root.GetProperty("runtimeEnabled").GetBoolean());
        Assert.True(root.GetProperty("acceptsOrders").GetBoolean());
        Assert.Equal(2, root.GetProperty("activeQuotes").GetInt32());
        Assert.Equal(49_000, root.GetProperty("reservedQuoteAtoms").GetInt64());
        Assert.Equal(now, root.GetProperty("observedAt").GetDateTimeOffset());
        Assert.Equal(now.AddSeconds(-20), root.GetProperty("state").GetProperty("lastRefreshAt").GetDateTimeOffset());
        Assert.Equal("cleanup pending", root.GetProperty("state").GetProperty("lastError").GetString());
        Assert.Equal(2, root.GetProperty("inventories")[0].GetProperty("reservedQuantity").GetInt64());
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
