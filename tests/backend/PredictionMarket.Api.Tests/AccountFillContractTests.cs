using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class AccountFillContractTests
{
    [Fact]
    public async Task Fill_history_contains_market_and_outcome_context_without_counterparty_identifiers()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"account-fills-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "context-market", "Context market", "Public trading rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes, it happens", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var sell = Order.Create(sellerId, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 4_100, 3, Guid.NewGuid(), 1, now);
        var buy = Order.Create(buyerId, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 4_500, 3, Guid.NewGuid(), 2, now.AddSeconds(1));
        var fill = Fill.Create(sell, buy, 2, now.AddSeconds(2));
        var profile = TradingFeeProfile.Create(null, 7, 0.04m, 0.01m, null, now);
        fill.ApplyFees(profile);
        db.Markets.Add(market);
        db.Orders.AddRange(sell, buy);
        db.Fills.Add(fill);
        db.TradingFeeProfiles.Add(profile);
        await db.SaveChangesAsync();

        var buyerRows = await AccountEndpoints.LoadFillsAsync(buyerId, 200, db, CancellationToken.None);
        var sellerRows = await AccountEndpoints.LoadFillsAsync(sellerId, 200, db, CancellationToken.None);
        var unrelatedRows = await AccountEndpoints.LoadFillsAsync(Guid.NewGuid(), 200, db, CancellationToken.None);

        var buyerFill = Assert.Single(buyerRows);
        Assert.Equal(fill.Id, buyerFill.Id);
        Assert.Equal(market.Id, buyerFill.MarketId);
        Assert.Equal("context-market", buyerFill.MarketSlug);
        Assert.Equal("Context market", buyerFill.MarketTitle);
        Assert.Equal(yes.Id, buyerFill.OutcomeId);
        Assert.Equal("Yes, it happens", buyerFill.OutcomeTitle);
        Assert.Equal(OrderSide.Buy, buyerFill.Side);
        Assert.False(buyerFill.IsMaker);
        Assert.Equal(fill.BuyerFeeAtoms, buyerFill.FeeAtoms);
        Assert.Equal(0.04m, buyerFill.AppliedFeeRate);
        Assert.Equal(profile.Id, buyerFill.FeeProfileId);
        Assert.Equal(7, buyerFill.FeeProfileRevision);
        Assert.Equal(OrderSide.Sell, Assert.Single(sellerRows).Side);
        Assert.True(sellerRows[0].IsMaker);
        Assert.Equal(fill.SellerFeeAtoms, sellerRows[0].FeeAtoms);
        Assert.Equal(0.01m, sellerRows[0].AppliedFeeRate);
        Assert.Empty(unrelatedRows);

        var contractProperties = typeof(AccountFillResponse).GetProperties().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("BuyerAccountId", contractProperties);
        Assert.DoesNotContain("SellerAccountId", contractProperties);
        Assert.DoesNotContain("BuyOrderId", contractProperties);
        Assert.DoesNotContain("SellOrderId", contractProperties);
        Assert.DoesNotContain("MakerOrderId", contractProperties);
        Assert.DoesNotContain("TakerOrderId", contractProperties);
    }

    [Fact]
    public async Task Complete_set_fill_history_exposes_each_participant_only_as_buyer_of_own_leg()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"account-mint-fills-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "mint-context", "Mint context", "Complete-set public rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        var no = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var maker = Order.Create(Guid.NewGuid(), market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 5_200, 2, Guid.NewGuid(), 1, now);
        var taker = Order.Create(Guid.NewGuid(), market.Id, no.Id, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
            OrderSource.Quick, 5_000, 2, Guid.NewGuid(), 2, now);
        var groupId = Guid.NewGuid();
        var makerFill = Fill.CreateCompleteSet(maker, taker, maker, 5_200, 2, now, 0, groupId);
        var takerFill = Fill.CreateCompleteSet(maker, taker, taker, 4_800, 2, now, 1, groupId);
        db.Markets.Add(market);
        db.Orders.AddRange(maker, taker);
        db.Fills.AddRange(makerFill, takerFill);
        await db.SaveChangesAsync();

        var makerRow = Assert.Single(await AccountEndpoints.LoadFillsAsync(maker.AccountId, 200, db, CancellationToken.None));
        var takerRow = Assert.Single(await AccountEndpoints.LoadFillsAsync(taker.AccountId, 200, db, CancellationToken.None));

        Assert.Equal(yes.Id, makerRow.OutcomeId);
        Assert.Equal(OrderSide.Buy, makerRow.Side);
        Assert.True(makerRow.IsMaker);
        Assert.Equal(no.Id, takerRow.OutcomeId);
        Assert.Equal(OrderSide.Buy, takerRow.Side);
        Assert.False(takerRow.IsMaker);
    }
}
