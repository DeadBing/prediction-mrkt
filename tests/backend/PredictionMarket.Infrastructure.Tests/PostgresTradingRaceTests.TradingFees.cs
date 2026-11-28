using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Settlement;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resting_and_zero_fee_orders_can_commit_while_the_revenue_wallet_is_locked(bool enableFees)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        if (enableFees) await ResetDefaultFeesAsync(database);
        await using var holder = database.CreateDbContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await holder.WalletAccounts.FromSqlInterpolated(
            $"""SELECT * FROM wallet_accounts WHERE "Id" = {WalletAccount.TradingFeeRevenueId} FOR UPDATE""").SingleAsync();
        await using var db = database.CreateDbContext();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = Service(db);
        var resting = await service.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 1), timeout.Token);
        Assert.Empty(resting.Fills);
        if (!enableFees)
        {
            var matched = await service.PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1), timeout.Token);
            Assert.Equal(0, Assert.Single(matched.Fills).FeeAtoms);
        }
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Trading_fee_default_mint_direct_buy_sell_history_and_retry_balance_exactly()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await ResetDefaultFeesAsync(database);
        await using var db = database.CreateDbContext();
        var commands = Service(db);
        await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
        var mintCommand = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 6000, 2);
        var mint = await commands.PlaceAsync(mintCommand);
        Assert.Equal(200, Assert.Single(mint.Fills).FeeAtoms);
        Assert.Equal(0.04m, mint.Fills[0].AppliedFeeRate);
        Assert.Equal(mint.OrderId, (await commands.PlaceAsync(mintCommand)).OrderId);
        Assert.Equal(2, await db.Fills.CountAsync());
        Assert.Equal(20_000, (await db.MarketCollaterals.SingleAsync()).LockedAtoms);
        Assert.Equal(89_800, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.SecondWalletId)).AvailableAtoms);
        Assert.Equal(10_200, (await db.Positions.SingleAsync(x => x.AccountId == seed.SecondWalletId && x.OutcomeId == seed.YesOutcomeId)).CostBasisAtoms);

        await commands.PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Sell, 5000, 1));
        var buy = await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 6000, 1));
        Assert.Equal(100, Assert.Single(buy.Fills).FeeAtoms);
        await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 6000, 1));
        var sellCommand = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Sell, 6000, 1);
        var sell = await commands.PlaceAsync(sellCommand);
        Assert.Equal(96, Assert.Single(sell.Fills).FeeAtoms);
        Assert.Equal(0.04m, sell.Fills[0].AppliedFeeRate);
        Assert.Equal(sell.OrderId, (await commands.PlaceAsync(sellCommand)).OrderId);
        Assert.Equal(396, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
        Assert.Equal(3, await db.LedgerJournals.CountAsync(x => x.Type == LedgerJournalType.TradingFee));
        var revenue = await new EfTradingFeeService(db, new FixedTimeProvider(Now)).GetRevenueAsync();
        Assert.Equal(396, revenue.TotalRevenueAtoms); Assert.Equal(31_000, revenue.TotalTradingVolumeAtoms);
        Assert.Equal(396m / 31_000, revenue.EffectiveFeeRate);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Trading_fee_future_category_rate_change_tops_up_legacy_maker_or_skips_without_borrowing()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await ResetDefaultFeesAsync(database);
        Guid makerId;
        await using (var db = database.CreateDbContext())
        {
            var result = await Service(db).PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
            makerId = result.OrderId;
            var maker = await db.Orders.SingleAsync(x => x.Id == makerId);
            db.Entry(maker).Property(x => x.ReservedAtoms).CurrentValue = null;
            var wallet = await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId);
            var unrelatedHold = wallet.AvailableAtoms;
            wallet.Reserve(unrelatedHold, Now);
            db.LedgerJournals.Add(LedgerJournal.Create(LedgerJournalType.OrderReserve, "unrelated-hold", "unrelated-hold", Now)
                .Add(wallet.Id, LedgerBucket.Available, -unrelatedHold).Add(wallet.Id, LedgerBucket.Reserved, unrelatedHold));
            await db.SaveChangesAsync();
        }
        await using (var db = database.CreateDbContext())
        {
            var actor = TestAdmins.Platform("fees-super@example.test", "Fee admin", Now, superAdmin: true); db.AdminAccounts.Add(actor);
            await db.SaveChangesAsync();
            var category = await db.Categories.SingleAsync();
            var current = await new EfTradingFeeService(db, new FixedTimeProvider(Now)).GetSettingsAsync(actor.Id);
            await new EfTradingFeeService(db, new FixedTimeProvider(Now)).UpdateSettingsAsync(actor.Id,
                new(current.Revision, 0.04m, 0m, [new(category.Id, null, 0.02m)]));
            var skipped = await Service(db).PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1)
                with { TimeInForce = OrderTimeInForce.ImmediateOrCancel });
            Assert.Empty(skipped.Fills);
            Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.SecondWalletId)).ReservedAtoms);
            var wallet = await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId); wallet.Credit(100, Now); await db.SaveChangesAsync();
        }
        await using (var db = database.CreateDbContext())
        {
            var execution = await Service(db).PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1));
            Assert.Equal(100, Assert.Single(execution.Fills).FeeAtoms);
            var fill = await db.Fills.SingleAsync(x => x.BuyOrderId == makerId);
            Assert.Equal(50, fill.BuyerFeeAtoms); Assert.Equal(0.02m, fill.MakerFeeRate);
            var remaining = await db.Orders.SingleAsync(x => x.Id == makerId);
            Assert.Equal(5050, remaining.ReservedAtoms);
            var cancelled = await Service(db).CancelAsync(seed.FirstWalletId, makerId);
            Assert.Equal(5050, cancelled!.ReleasedAtoms);
            Assert.Equal(90_000, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
            await AssertBalancedJournalsAsync(db);
        }
    }

    [Fact]
    public async Task Trading_fee_concurrent_identical_commands_charge_once_and_stale_confirmation_is_rejected()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync(); await ResetDefaultFeesAsync(database);
        await using (var makerDb = database.CreateDbContext())
            await Service(makerDb).PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
        var command = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 2);
        var start = NewStartSignal();
        var first = PlaceAfterStartAsync(database, start.Task, command);
        var second = PlaceAfterStartAsync(database, start.Task, command);
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Equal(results[0].OrderId, results[1].OrderId);
        await using var db = database.CreateDbContext();
        Assert.Equal(200, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(1, await db.LedgerJournals.CountAsync(x => x.Type == LedgerJournalType.TradingFee));
        var error = await Assert.ThrowsAsync<DomainException>(() => Service(db).PlaceAsync(command with
        { ClientOrderId = Guid.NewGuid(), ExpectedFeeProfileId = Guid.NewGuid(), ExpectedFeeProfileRevision = 0 }));
        Assert.Equal("trading_fee_profile_changed", error.Message);
        await AssertBalancedJournalsAsync(db);
    }

    private static PlaceOrderCommand FeeOrder(Guid walletId, SeededMarket seed, Guid outcomeId, OrderSide side, int price, long quantity) =>
        new(walletId, seed.MarketId, outcomeId, side, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, price, quantity, Guid.NewGuid());

    [Fact]
    public async Task Trading_fee_fragmented_partial_fills_round_individually_and_release_exact_remainder()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await using var db = database.CreateDbContext();
        var profile = TradingFeeProfile.Create(null, 1, 0.0001m, 0m, null, Now);
        db.TradingFeeProfiles.Add(profile); (await db.TradingFeeSettings.SingleAsync()).Update(profile.Id, 1); await db.SaveChangesAsync();
        var commands = Service(db);
        var maker = await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 3));
        var taker = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1);
        var first = await commands.PlaceAsync(taker);
        var second = await commands.PlaceAsync(taker with { ClientOrderId = Guid.NewGuid() });
        Assert.Equal(1, Assert.Single(first.Fills).FeeAtoms); Assert.Equal(1, Assert.Single(second.Fills).FeeAtoms);
        Assert.Equal(1, TradingFeeCalculator.Calculate(5000, 2, 0.0001m));
        var cancelled = await commands.CancelAsync(seed.FirstWalletId, maker.OrderId);
        Assert.Equal(5000, cancelled!.ReleasedAtoms);
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
        Assert.Equal(2, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Trading_fee_settings_race_serializes_snapshot_and_keeps_old_partial_fill_profile()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var seed = await database.SeedMarketAsync(); await ResetDefaultFeesAsync(database);
        Guid actorId;
        await using (var db = database.CreateDbContext())
        {
            var actor = TestAdmins.Platform("fees-race-super@example.test", "Fee administrator", Now, superAdmin: true);
            db.AdminAccounts.Add(actor); await db.SaveChangesAsync(); actorId = actor.Id;
            await Service(db).PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
        }
        var start = NewStartSignal();
        var place = Task.Run(async () =>
        {
            await start.Task; await using var db = database.CreateDbContext();
            try { return await Service(db).PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1)
                with { ExpectedFeeProfileId = TradingFeeProfile.DefaultId, ExpectedFeeProfileRevision = 0 }); }
            catch (DomainException error) { Assert.Equal("trading_fee_profile_changed", error.Message); return null; }
        });
        var update = Task.Run(async () =>
        {
            await start.Task; await using var db = database.CreateDbContext();
            return await new EfTradingFeeService(db, new FixedTimeProvider(Now)).UpdateSettingsAsync(actorId, new(0, 0.08m, 0.02m, []));
        });
        start.SetResult(); await update; var oldExecution = await place;
        await using var verify = database.CreateDbContext();
        await Service(verify).PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, oldExecution is null ? 2 : 1));
        var fills = await verify.Fills.ToListAsync();
        Assert.All(fills.Where(x => x.FeeProfileRevision == 0), fill =>
        { Assert.Equal(TradingFeeProfile.DefaultId, fill.FeeProfileId); Assert.Equal(0.04m, fill.TakerFeeRate); Assert.Equal(0m, fill.MakerFeeRate); });
        Assert.All(fills.Where(x => x.FeeProfileRevision == 1), fill =>
        { Assert.Equal(0.08m, fill.TakerFeeRate); Assert.Equal(0.02m, fill.MakerFeeRate); });
        Assert.Equal(oldExecution is null ? 500 : 350,
            (await verify.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Trading_fee_mm_fees_reduce_realized_profit_and_settlement_adds_no_trading_fee()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var fees = TradingFeeProfile.Create(null, 1, 0.04m, 0.02m, seed.AdminId, Now);
        db.TradingFeeProfiles.Add(fees); (await db.TradingFeeSettings.SingleAsync()).Update(fees.Id, 1); await db.SaveChangesAsync();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var prior = await db.Positions.AsNoTracking().SingleAsync(x => x.AccountId == seed.AccountId && x.OutcomeId == seed.YesId);
        var commands = new EfOrderCommandService(db, new PredictionMarket.Application.Trading.OrderMatchingEngine(), clock, MakerRuntime);
        var result = await commands.PlaceAsync(MakerTaker(seed));
        var resultFill = Assert.Single(result.Fills); var fill = await db.Fills.SingleAsync(x => x.Id == resultFill.FillId);
        Assert.Equal(TradingFeeCalculator.Calculate(fill.PriceAtoms, fill.Quantity, 0.04m), fill.BuyerFeeAtoms);
        Assert.Equal(TradingFeeCalculator.Calculate(fill.PriceAtoms, fill.Quantity, 0.02m), fill.SellerFeeAtoms);
        var releasedBasis = (long)((decimal)prior.CostBasisAtoms * fill.Quantity / prior.Quantity);
        Assert.Equal(fill.GrossAtoms - fill.SellerFeeAtoms - releasedBasis,
            (await db.PositionMovements.SingleAsync(x => x.Reference == $"fill:{fill.Id}")).RealizedPnlAtoms);
        var revenue = (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms;
        var feeJournals = await db.LedgerJournals.CountAsync(x => x.Type == LedgerJournalType.TradingFee);
        clock.SetUtcNow(Now.AddHours(1));
        await new PredictionMarket.Infrastructure.Automation.EfMarketLifecycleAutomationService(db, commands, clock,
            NullLogger<PredictionMarket.Infrastructure.Automation.EfMarketLifecycleAutomationService>.Instance).RunCycleAsync(10);
        db.ChangeTracker.Clear(); var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, seed.YesId, seed.AdminId,
            "{\"source\":\"fee-settlement-test\"}", null, clock.GetUtcNow());
        resolution.AddPayout(seed.YesId, 10000); resolution.AddPayout(seed.NoId, 0); resolution.Confirm(clock.GetUtcNow());
        market.BeginResolving(clock.GetUtcNow()); db.MarketResolutions.Add(resolution); await db.SaveChangesAsync();
        clock.SetUtcNow(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow));
        var settlement = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);
        await settlement.SettleAsync(market.Id); Assert.True((await settlement.SettleAsync(market.Id)).AlreadyTerminal);
        Assert.Equal(revenue, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(feeJournals, await db.LedgerJournals.CountAsync(x => x.Type == LedgerJournalType.TradingFee));
        Assert.True((await settlement.ReconcileAsync(market.Id)).IsValid);
        await AssertBalancedJournalsAsync(db);
    }

    private static async Task ResetDefaultFeesAsync(RaceDatabase database)
    {
        await using var db = database.CreateDbContext();
        var settings = await db.TradingFeeSettings.SingleAsync(); settings.Update(TradingFeeProfile.DefaultId, 0);
        await db.SaveChangesAsync();
    }
}
