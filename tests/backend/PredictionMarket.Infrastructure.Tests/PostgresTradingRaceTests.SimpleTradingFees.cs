using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task First_simple_fee_order_persists_profile_after_stale_approved_classic_quotes_are_cancelled()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var staleIds = await db.Orders.Where(x => x.MarketId == seed.MarketId && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).Select(x => x.Id).ToArrayAsync();
        Assert.NotEmpty(staleIds);
        // Reproduce the command's defensive cleanup path with approved quotes left from the old runtime.
        // Normal mode changes already cancel these quotes within their own transaction.
        (await db.SystemTradingSettings.SingleAsync()).Stop("Recover stale approved quotes", Now);
        var policy = AutomaticTradingProfile.Create("Global", null);
        policy.Update("{\"tradingMode\":\"P2POnly\",\"tradingFeeRate\":0.02}", 1, Now);
        db.AutomaticTradingProfiles.Add(policy); await db.SaveChangesAsync();
        var command = new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId,
            OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5000, 1, Guid.NewGuid());
        var result = await Service(db).PlaceAsync(command);
        Assert.Equal(OrderStatus.Open, result.Status); Assert.Empty(result.Fills);
        db.ChangeTracker.Clear();
        var saved = await db.Orders.SingleAsync(x => x.Id == result.OrderId);
        Assert.Equal(TradingFeeModel.ExecutedNotional, saved.FeeModel);
        Assert.Equal(5100, saved.ReservedAtoms);
        Assert.True(await db.TradingFeeProfiles.AnyAsync(x => x.Id == saved.FeeProfileId && x.MarketId == seed.MarketId));
        Assert.All(await db.Orders.Where(x => staleIds.Contains(x.Id)).ToArrayAsync(), x => Assert.Equal(OrderStatus.Cancelled, x.Status));
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.AccountId)).ReservedAtoms);
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(result.OrderId, (await Service(db).PlaceAsync(command)).OrderId);
        Assert.Equal(5100, (await Service(db).CancelAsync(seed.ParticipantAccountId, result.OrderId))!.ReleasedAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Simple_fee_switch_preserves_legacy_orders_and_snapshots_new_order_rates_across_updates()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync(); await ResetDefaultFeesAsync(database);
        await using var db = database.CreateDbContext();
        var commands = Service(db);
        var legacy = await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 4));
        var global = AutomaticTradingProfile.Create("Global", null); global.Update("{}", 1, Now);
        var market = AutomaticTradingProfile.Create("Market", seed.MarketId);
        market.Update("{\"tradingMode\":\"P2POnly\",\"tradingFeeRate\":0.02}", 1, Now);
        db.AutomaticTradingProfiles.AddRange(global, market); await db.SaveChangesAsync();
        var first = await commands.PlaceAsync(FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 2));
        Assert.Equal(200, Assert.Single(first.Fills).FeeAtoms);
        var legacyFill = await db.Fills.SingleAsync(x => x.BuyOrderId == legacy.OrderId);
        Assert.Equal(0, legacyFill.BuyerFeeAtoms);
        Assert.Equal(TradingFeeModel.ProbabilityWeighted, legacyFill.BuyerFeeModel);
        await commands.CancelAsync(seed.FirstWalletId, legacy.OrderId);

        var simpleMaker = await commands.PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
        var savedMaker = await db.Orders.SingleAsync(x => x.Id == simpleMaker.OrderId);
        var makerProfileId = savedMaker.FeeProfileId;
        Assert.Equal(10_200, savedMaker.ReservedAtoms);
        // Cancellation deliberately clears tracking; fetch the live rows before changing policy.
        global = await db.AutomaticTradingProfiles.SingleAsync(x => x.Scope == "Global");
        market = await db.AutomaticTradingProfiles.SingleAsync(x => x.Scope == "Market" && x.ScopeId == seed.MarketId);
        global.Update("{}", 2, Now); market.Update("{\"tradingMode\":\"P2POnly\",\"tradingFeeRate\":0.03}", 2, Now);
        await db.SaveChangesAsync();
        var secondCommand = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 1);
        var second = await commands.PlaceAsync(secondCommand);
        Assert.Equal(150, Assert.Single(second.Fills).FeeAtoms);
        Assert.Equal(second.OrderId, (await commands.PlaceAsync(secondCommand)).OrderId);
        var makerFill = await db.Fills.SingleAsync(x => x.BuyOrderId == simpleMaker.OrderId);
        Assert.Equal(100, makerFill.BuyerFeeAtoms);
        Assert.Equal(.02m, makerFill.BuyerAppliedFeeRate);
        Assert.Equal(makerProfileId, makerFill.BuyerFeeProfileId);
        Assert.NotEqual(makerProfileId, second.Fills[0].FeeProfileId);
        Assert.Equal(5_100, (await commands.CancelAsync(seed.FirstWalletId, simpleMaker.OrderId))!.ReleasedAtoms);
        Assert.Equal(450, (await db.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
        Assert.Equal(30_000, (await db.MarketCollaterals.SingleAsync()).LockedAtoms);
        var admin = TestAdmins.Platform("p2p-history@example.test", "History reader", Now, true);
        db.Add(admin);
        await db.SaveChangesAsync();
        var controls = new EfAutomaticTradingControlService(db, commands, SmartRuntime, new FixedTimeProvider(Now));
        var history = await controls.HistoryAsync(admin.Id, seed.MarketId, "P2P", 0, 50);
        Assert.Equal(4, history.Total);
        Assert.Equal(4, history.Items.Select(x => x.FillId).Distinct().Count());
        Assert.Equal(450, history.Items.Sum(x => x.FeeAtoms));
        Assert.Contains(history.Items, x => x.OrderId == legacy.OrderId && x.FillId == legacyFill.Id && x.FeeAtoms == 0);
        Assert.All(history.Items, x => Assert.Null(x.RiskBeforeAtoms));
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Simple_fee_concurrent_replay_persists_one_profile_and_charges_each_executed_side_once()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await using (var setup = database.CreateDbContext())
        {
            var policy = AutomaticTradingProfile.Create("Global", null);
            policy.Update("{\"tradingMode\":\"P2POnly\",\"tradingFeeRate\":0.02}", 1, Now);
            setup.AutomaticTradingProfiles.Add(policy); await setup.SaveChangesAsync();
            await Service(setup).PlaceAsync(FeeOrder(seed.FirstWalletId, seed, seed.NoOutcomeId, OrderSide.Buy, 5000, 2));
        }
        var command = FeeOrder(seed.SecondWalletId, seed, seed.YesOutcomeId, OrderSide.Buy, 5000, 2);
        var start = NewStartSignal();
        var first = PlaceAfterStartAsync(database, start.Task, command);
        var second = PlaceAfterStartAsync(database, start.Task, command);
        start.SetResult(); var results = await Task.WhenAll(first, second);
        Assert.Equal(results[0].OrderId, results[1].OrderId);
        await using var verify = database.CreateDbContext();
        Assert.Equal(1, await verify.TradingFeeProfiles.CountAsync(x => x.MarketId == seed.MarketId));
        Assert.Equal(2, await verify.Fills.CountAsync(x => x.MarketId == seed.MarketId));
        Assert.Equal(400, (await verify.WalletAccounts.SingleAsync(x => x.Id == WalletAccount.TradingFeeRevenueId)).AvailableAtoms);
        Assert.Equal(0, await verify.WalletAccounts.Where(x => x.Id == seed.FirstWalletId || x.Id == seed.SecondWalletId).SumAsync(x => x.ReservedAtoms));
        await AssertBalancedJournalsAsync(verify);
    }
}
