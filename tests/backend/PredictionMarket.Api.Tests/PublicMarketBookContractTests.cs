using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class PublicMarketBookContractTests
{
    [Theory]
    [InlineData(MarketTemplate.ManualBinary, 3)]
    [InlineData(MarketTemplate.MutuallyExclusive, 0)]
    public async Task Book_preserves_direct_mm_bids_but_only_exposes_eligible_participants_for_complete_sets(MarketTemplate template, long expectedParticipantQuantity)
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "mixed-book", "Mixed book", "Immutable rules", template,
            now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var user = User.RegisterExternal("participant@example.test", "Participant", now);
        var blocked = User.RegisterExternal("blocked@example.test", "Blocked", now);
        blocked.Block(now);
        var participantWallet = WalletAccount.CreateUser(user.Id, now);
        var blockedWallet = WalletAccount.CreateUser(blocked.Id, now);
        var mm = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM", now);
        var blockedLogin = User.RegisterExternal("login@example.test", "Blocked login", now);
        var label = WhiteLabel.Create("other-brand", "Other", "brand.example.test", "ru", now);
        var tenantClient = User.RegisterNew(Account.CreateExternal("tenant@example.test", now), label.Id, "tenant", "Tenant", now);
        var loginWallet = WalletAccount.CreateUser(blockedLogin.Id, now);
        var tenantWallet = WalletAccount.CreateUser(tenantClient.Id, now);
        db.AddRange(market, user, blocked, participantWallet, blockedWallet, mm, label, tenantClient, blockedLogin, loginWallet, tenantWallet);
        db.Orders.AddRange(
            Order.Create(participantWallet.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_900, 3, Guid.NewGuid(), 1, now),
            Order.Create(mm.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 4_900, 10, Guid.NewGuid(), 2, now),
            Order.Create(blockedWallet.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_900, 4, Guid.NewGuid(), 3, now),
            Order.Create(loginWallet.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 7, Guid.NewGuid(), 4, now),
            Order.Create(tenantWallet.Id, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_500, 2, Guid.NewGuid(), 5, now));
        await db.SaveChangesAsync();
        blockedLogin.Account!.Block(now);
        label.Disable(now);
        await db.SaveChangesAsync();
        var response = await Endpoints.GetMarketBookAsync(market.Id, new DefaultHttpContext(), db, CancellationToken.None);
        var book = Assert.IsType<MarketBookResponse>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
        var bid = Assert.Single(book.Outcomes[0].Bids);
        Assert.Equal(13, bid.Quantity);
        Assert.Empty(book.Outcomes[0].Asks);
        Assert.Equal(expectedParticipantQuantity, bid.ParticipantQuantity);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(bid, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(expectedParticipantQuantity, json.RootElement.GetProperty("participantQuantity").GetInt64());
        var policy = AutomaticTradingProfile.Create("Market", market.Id);
        db.Add(policy);
        foreach (var enabled in new[] { false, true })
        {
            policy.Update(JsonSerializer.Serialize(new { tradingMode = "P2POnly", p2pEnabled = enabled }), enabled ? 2 : 1, now);
            await db.SaveChangesAsync();
            var snapshot = await Endpoints.GetMarketBookAsync(market.Id, new DefaultHttpContext(), db, default);
            var levels = Assert.IsType<MarketBookResponse>(Assert.IsAssignableFrom<IValueHttpResult>(snapshot).Value).Outcomes[0];
            if (enabled) Assert.Equal(3, Assert.Single(levels.Bids).Quantity);
            else Assert.Empty(levels.Bids);
            Assert.Empty(levels.Asks);
        }
    }

    [Fact]
    public async Task Recovery_snapshot_is_no_store_versioned_and_contains_only_the_latest_fifty_trades()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"public-book-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 11, 9, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "live-book", "Live book", "Immutable public rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        market.IncrementBookVersion(now);
        market.IncrementBookVersion(now);

        var seller = User.RegisterExternal("seller@example.test", "Seller", now);
        var buyer = User.RegisterExternal("buyer@example.test", "Buyer", now);
        var sellerWallet = WalletAccount.CreateUser(seller.Id, now);
        var buyerWallet = WalletAccount.CreateUser(buyer.Id, now);
        db.AddRange(seller, buyer, sellerWallet, buyerWallet);
        var sellerId = sellerWallet.Id;
        var buyerId = buyerWallet.Id;
        var maker = Order.Create(sellerId, market.Id, yes.Id, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_200, 100, Guid.NewGuid(), 1, now);
        var taker = Order.Create(buyerId, market.Id, yes.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_500, 100, Guid.NewGuid(), 2, now);
        var secondBid = Order.Create(buyerId, market.Id, yes.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 7, Guid.NewGuid(), 3, now);
        var fills = Enumerable.Range(0, 55)
            .Select(index => Fill.Create(maker, taker, 1, now.AddSeconds(index)))
            .ToArray();
        db.Markets.Add(market);
        db.Orders.AddRange(maker, taker, secondBid);
        db.Fills.AddRange(fills);
        await db.SaveChangesAsync();
        var context = new DefaultHttpContext();

        var result = await Endpoints.GetMarketBookAsync(market.Id, context, db, CancellationToken.None);

        var payload = Assert.IsType<MarketBookResponse>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(market.Id, payload.MarketId);
        Assert.Equal(2, payload.BookVersion);
        Assert.Equal(2, payload.Outcomes.Count);
        Assert.Equal(4_500, Assert.Single(payload.Outcomes[0].Bids, level => level.PriceAtoms == 4_500).PriceAtoms);
        Assert.Equal(50, payload.RecentTrades.Count);
        Assert.Equal(fills[54].Id, payload.RecentTrades[0].Id);
        Assert.Equal(fills[5].Id, payload.RecentTrades[^1].Id);

        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.Converters.Add(new JsonStringEnumConverter());
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload, jsonOptions));
        Assert.False(json.RootElement.TryGetProperty("BookVersion", out _));
        Assert.Equal(2, json.RootElement.GetProperty("bookVersion").GetInt64());
        var serializedTrades = json.RootElement.GetProperty("recentTrades");
        Assert.Equal(50, serializedTrades.GetArrayLength());
        var serializedTrade = serializedTrades[0];
        Assert.False(serializedTrade.TryGetProperty("Id", out _));
        Assert.Equal(fills[54].Id, serializedTrade.GetProperty("id").GetGuid());
        Assert.Equal(yes.Id, serializedTrade.GetProperty("outcomeId").GetGuid());
        Assert.Equal("Trade", serializedTrade.GetProperty("kind").GetString());
        Assert.NotEqual(Guid.Empty, serializedTrade.GetProperty("executionGroupId").GetGuid());
        Assert.Equal(4_200, serializedTrade.GetProperty("priceAtoms").GetInt32());
        Assert.Equal(taker.BookSequence, serializedTrade.GetProperty("matchSequence").GetInt64());
        Assert.Equal(0, serializedTrade.GetProperty("executionIndex").GetInt32());
    }
}
