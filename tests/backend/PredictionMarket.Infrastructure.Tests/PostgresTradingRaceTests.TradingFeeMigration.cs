using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Trading_fee_migration_fresh_and_upgrade_preserve_legacy_fills_and_reservations(bool upgrade)
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        Guid? legacyFillId = null; Guid? legacyBuyId = null; Guid? legacyBuyerId = null;
        if (upgrade)
        {
            await using (var migrate = database.CreateDbContext())
                await migrate.Database.MigrateAsync("20261009095628_MarketMakingControl");
            await using var old = database.CreateDbContext(legacySchema: true);
            var category = Category.Create("legacy-fees", "Legacy fees");
            var occurrence = PredictionEvent.Create(category.Id, "legacy-fees", "Legacy fees", null, Now);
            var market = Market.Create(occurrence.Id, "legacy-fees", "Legacy fee market", "Immutable old rules", MarketTemplate.ManualBinary,
                Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0); var no = market.AddOutcome("no", "No", 5000, 1); market.Open(Now);
            var buyerUser = User.RegisterExternal("fee-legacy-buyer@example.test", "Buyer", Now);
            var sellerUser = User.RegisterExternal("fee-legacy-seller@example.test", "Seller", Now);
            var buyer = WalletAccount.CreateUser(buyerUser.Id, Now); buyer.Credit(100_000, Now); buyer.Reserve(50_000, Now); buyer.ConsumeReserved(10_000, Now);
            var seller = WalletAccount.CreateUser(sellerUser.Id, Now); seller.Credit(10_000, Now);
            var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Old collateral", Now); collateralWallet.Credit(100_000, Now);
            var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id); collateral.Split(10);
            var buy = Order.Create(buyer.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5000, 10,
                Guid.NewGuid(), 1, Now);
            var sell = Order.Create(seller.Id, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5000, 2,
                Guid.NewGuid(), 2, Now);
            var fill = Fill.Create(buy, sell, 2, Now); buy.ApplyFill(2, Now); sell.ApplyFill(2, Now);
            var buyerYes = Position.Create(buyer.Id, yes.Id); buyerYes.Acquire(2, 10_000);
            var sellerYes = Position.Create(seller.Id, yes.Id); sellerYes.Acquire(8, 40_000);
            var sellerNo = Position.Create(seller.Id, no.Id); sellerNo.Acquire(10, 50_000);
            var journal = LedgerJournal.Create(LedgerJournalType.Fill, fill.Id.ToString(), $"fill:{fill.Id}", Now)
                .Add(buyer.Id, LedgerBucket.Reserved, -10_000).Add(seller.Id, LedgerBucket.Available, 10_000);
            old.AddRange(category, occurrence, market, buyerUser, sellerUser, buyer, seller, collateralWallet, collateral,
                buy, sell, fill, buyerYes, sellerYes, sellerNo, journal);
            await old.SaveChangesAsync(); legacyFillId = fill.Id; legacyBuyId = buy.Id; legacyBuyerId = buyer.Id;
        }
        await using var db = database.CreateDbContext(); await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0.04m, (await db.TradingFeeProfiles.SingleAsync()).TakerFeeRate);
        Assert.Equal(WalletAccountKind.TradingFeeRevenue, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).Kind);
        if (upgrade)
        {
            var fill = await db.Fills.SingleAsync(x => x.Id == legacyFillId);
            Assert.Null(fill.FeeProfileId); Assert.Equal(0, fill.BuyerFeeAtoms); Assert.Equal(0, fill.SellerFeeAtoms);
            Assert.Null((await db.Orders.SingleAsync(x => x.Id == legacyBuyId)).ReservedAtoms);
            Assert.Equal(40_000, (await db.WalletAccounts.SingleAsync(x => x.Id == legacyBuyerId)).ReservedAtoms);
            var cancellation = await Service(db).CancelAsync(legacyBuyerId!.Value, legacyBuyId!.Value);
            Assert.Equal(40_000, cancellation!.ReleasedAtoms);
            Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == legacyBuyerId)).ReservedAtoms);
            await AssertBalancedJournalsAsync(db);
        }
    }
}
