using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    private static readonly IConfiguration SmartRuntime = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["AutomaticMarketMaking:Enabled"] = "true" }).Build();

    [Fact]
    public async Task Automatic_market_override_cannot_extend_global_user_amount_or_shorten_its_window()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedSmartAsync(database, clock, userCap: 15_000);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        var snapshot = await control.SaveAsync(seed.AdminId, new(1, "Market", seed.MarketId,
            SmartOverrides(new { maxMmExposurePerUserAtoms = 90_000, userExposureWindowSeconds = 1 }), true, "Review local user limit"));
        Assert.Equal(15_000, snapshot.Markets.Single().Effective.MaxMmExposurePerUserAtoms);
        var result = await commands.PlaceAsync(SmartBuy(seed, 10));
        Assert.Equal(2, result.FilledQuantity);
        clock.SetUtcNow(Now.AddSeconds(2));
        Assert.Equal(0, (await commands.PlaceAsync(SmartBuy(seed, 10))).FilledQuantity);
        var page = await control.HistoryAsync(seed.AdminId, seed.MarketId, null, 0, 100);
        Assert.Equal(result.Fills.Count, page.Items.Count(i => i.FillId.HasValue));
        Assert.All(page.Items.Where(i => i.FillId.HasValue), i => Assert.Equal("SmartMM", i.LiquiditySource));
    }

    [Fact]
    public async Task Smart_automatic_first_thousand_vusd_order_is_capped_replayed_and_fully_collateralized()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext(); var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var command = SmartBuy(seed, 1000);
        var result = await commands.PlaceAsync(command);
        Assert.InRange(result.FilledQuantity, 100, 200);
        Assert.True(result.Fills.Sum(x => x.GrossAtoms) <= 1_000_000);
        Assert.Equal(OrderStatus.PartiallyFilled, result.Status);
        Assert.All(result.Fills, fill => Assert.Equal((long)decimal.Ceiling(fill.GrossAtoms * .02m), fill.FeeAtoms));
        var replay = await commands.PlaceAsync(command);
        Assert.Equal(result.OrderId, replay.OrderId); Assert.Equal(result.FilledQuantity, replay.FilledQuantity);
        var state = await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId);
        Assert.Equal(result.FilledQuantity, state.NetYesContracts); Assert.Equal(0, state.NetNoContracts);
        Assert.True(LmsrQuoteEngine.YesProbability(state.B, state.InitialYesPriceBps, state.NetYesContracts, 0) > .5);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        Assert.Equal(result.Fills.Count, await db.AutomaticExecutionRecords.CountAsync(x => x.LiquiditySource == "SmartMM"));
        await AssertSmartCollateralAsync(db, seed.MarketId);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Smart_automatic_p2p_precedes_cheaper_lmsr_and_fok_failure_leaves_makers_unchanged()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock, maxPerOrder: 15_000);
        await using var db = database.CreateDbContext();
        var other = User.RegisterExternal($"smart-p2p-{Guid.NewGuid():N}@example.test", "Other", Now);
        var otherWallet = WalletAccount.CreateUser(other.Id, Now); otherWallet.Credit(1_000_000, Now);
        db.AddRange(other, otherWallet); await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var maker = await commands.PlaceAsync(new(otherWallet.Id, seed.MarketId, seed.NoId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4000, 2, Guid.NewGuid()));
        Assert.Equal(0, maker.FilledQuantity);
        var beforeWallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.ParticipantAccountId);
        var fok = await commands.PlaceAsync(SmartBuy(seed, 10) with { TimeInForce = OrderTimeInForce.FillOrKill });
        Assert.Equal(OrderStatus.Cancelled, fok.Status); Assert.Empty(fok.Fills);
        Assert.Equal(0, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == maker.OrderId)).FilledQuantity);
        Assert.Equal(0, (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId)).NetYesContracts);
        Assert.Equal(beforeWallet.AvailableAtoms, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.ParticipantAccountId)).AvailableAtoms);
        var result = await commands.PlaceAsync(SmartBuy(seed, 4) with { TimeInForce = OrderTimeInForce.FillOrKill });
        Assert.Equal(4, result.FilledQuantity);
        Assert.Equal(6000, result.Fills[0].PriceAtoms); // Participant liquidity is checked before cheaper company liquidity.
        Assert.Equal(2, (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId)).NetYesContracts);
        Assert.Equal(2, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == maker.OrderId)).FilledQuantity);
        await AssertSmartCollateralAsync(db, seed.MarketId); await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Smart_automatic_concurrent_user_cap_and_ioc_remainders_are_atomic()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock, userCap: 15_000);
        async Task<PlaceOrderResult> Buy()
        {
            await using var context = database.CreateDbContext();
            return await new EfOrderCommandService(context, new(), clock, SmartRuntime).PlaceAsync(
                SmartBuy(seed, 10) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel });
        }
        var results = await Task.WhenAll(Buy(), Buy());
        Assert.Equal(2, results.Sum(x => x.FilledQuantity));
        Assert.All(results, x => Assert.Equal(OrderStatus.Cancelled, x.Status));
        await using var db = database.CreateDbContext();
        Assert.True(await db.AutomaticExecutionRecords.Where(x => x.LiquiditySource == "SmartMM").SumAsync(x => x.GrossAtoms) <= 15_000);
        Assert.Equal(0, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.ParticipantAccountId)).ReservedAtoms);
        await AssertSmartCollateralAsync(db, seed.MarketId); await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Smart_automatic_cross_market_risk_ceiling_is_shared_under_concurrent_commands()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedSmartAsync(database, clock); var second = await SeedSmartAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            var commands = new EfOrderCommandService(setup, new(), clock, SmartRuntime);
            var control = new EfAutomaticTradingControlService(setup, commands, SmartRuntime, clock);
            await control.SaveAsync(first.AdminId, new(2, "Global", null, SmartOverrides(new
            { tradingMode = "Automatic", automaticEnabled = true, globalRiskLimitAtoms = 9800 }), true,
                "Reduce shared risk before simultaneous orders"));
        }
        async Task<PlaceOrderResult> Buy(MakerMarket seed)
        {
            await using var db = database.CreateDbContext();
            return await new EfOrderCommandService(db, new(), clock, SmartRuntime).PlaceAsync(SmartBuy(seed, 2));
        }
        var results = await Task.WhenAll(Buy(first), Buy(second));
        Assert.Equal(2, results.Sum(x => x.FilledQuantity));
        await using var verify = database.CreateDbContext();
        Assert.Equal(9800, (await MarketMakingControlReadModel.ReadRisksAsync(verify, default)).Sum(x => x.Risk.WorstLossAtoms));
        Assert.Equal(2, await verify.AutomaticExecutionRecords.Where(x => x.LiquiditySource == "SmartMM").SumAsync(x => x.Quantity));
        await AssertSmartCollateralAsync(verify, first.MarketId); await AssertSmartCollateralAsync(verify, second.MarketId);
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Smart_automatic_rechecks_cutoff_after_slow_locked_planning_reads()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var blocker = new NpgsqlConnection(database.ConnectionString); await blocker.OpenAsync();
        await using var held = await blocker.BeginTransactionAsync();
        await using (var block = new NpgsqlCommand("LOCK TABLE automatic_execution_records IN ACCESS EXCLUSIVE MODE", blocker, held))
            await block.ExecuteNonQueryAsync();
        await using var trading = database.CreateDbContext("smart-planner-cutoff");
        var commands = new EfOrderCommandService(trading, new(), clock, SmartRuntime);
        var request = SmartBuy(seed, 2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = commands.PlaceAsync(request, timeout.Token);
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "smart-planner-cutoff", "Lock", null));
            clock.SetUtcNow(Now.AddHours(1));
        }
        finally { await held.CommitAsync(); }
        var failure = await Assert.ThrowsAsync<DomainException>(() => pending);
        Assert.Contains("not open", failure.Message);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.Orders.AnyAsync(x => x.ClientOrderId == request.ClientOrderId));
        Assert.Empty(await verify.Fills.ToArrayAsync());
        Assert.Equal(0, (await verify.AutomaticMarketStates.SingleAsync(x => x.MarketId == seed.MarketId)).NetYesContracts);
        Assert.Equal(0, (await verify.WalletAccounts.SingleAsync(x => x.Id == seed.ParticipantAccountId)).ReservedAtoms);
        await AssertSmartCollateralAsync(verify, seed.MarketId); await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Smart_automatic_p2p_switch_preserves_risk_positions_and_runtime_off_keeps_participant_trading()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext(); var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        Assert.Equal(3, (await commands.PlaceAsync(SmartBuy(seed, 3))).FilledQuantity);
        var before = (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single(x => x.MarketId == seed.MarketId);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await control.SaveAsync(seed.AdminId, new(1, "Market", seed.MarketId,
            SmartOverrides(new { tradingMode = "P2POnly" }), false, "Switch to participant trading"));
        var unfilled = await commands.PlaceAsync(SmartBuy(seed, 3) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel });
        Assert.Empty(unfilled.Fills);
        var after = (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single(x => x.MarketId == seed.MarketId);
        Assert.Equal(before.Risk.WorstLossAtoms, after.Risk.WorstLossAtoms);
        Assert.Equal(3, (await db.Positions.AsNoTracking().SingleAsync(x => x.AccountId == seed.ParticipantAccountId && x.OutcomeId == seed.YesId)).Quantity);
        await AssertSmartCollateralAsync(db, seed.MarketId); await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Smart_automatic_standby_uses_implied_book_and_reenters_when_real_depth_disappears(bool blockMakerLogin)
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext(); var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await control.SaveAsync(seed.AdminId, new(1, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, minimumOrdersForEvaluation = 1, minimumP2pDepth = 5 }),
            true, "Evaluate fresh executable participant liquidity"));
        var other = User.RegisterExternal($"smart-book-{Guid.NewGuid():N}@example.test", "Book participant", Now);
        var wallet = WalletAccount.CreateUser(other.Id, Now); wallet.Credit(2_000_000, Now);
        db.AddRange(other, wallet); await db.SaveChangesAsync();
        await commands.PlaceAsync(new(wallet.Id, seed.MarketId, seed.YesId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4900, 30, Guid.NewGuid()));
        await commands.PlaceAsync(new(wallet.Id, seed.MarketId, seed.NoId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4900, 30, Guid.NewGuid()));
        await commands.PlaceAsync(SmartBuy(seed, 4));
        await commands.PlaceAsync(SmartBuy(seed, 4));
        Assert.Equal("Standby", (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId)).Status);
        Assert.Equal(0, await db.AutomaticExecutionRecords.CountAsync(x => x.LiquiditySource == "SmartMM"));
        if (blockMakerLogin)
        {
            (await db.Accounts.SingleAsync(x => x.Id == other.AccountId)).Block(Now);
            var eligible = User.RegisterExternal("fresh-depth@example.test", "Fresh maker", Now);
            var eligibleWallet = WalletAccount.CreateUser(eligible.Id, Now); eligibleWallet.Credit(50_000, Now);
            db.AddRange(eligible, eligibleWallet); await db.SaveChangesAsync();
            await commands.PlaceAsync(new(eligibleWallet.Id, seed.MarketId, seed.NoId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4900, 4, Guid.NewGuid()));
            var p2p = await commands.PlaceAsync(SmartBuy(seed, 4));
            Assert.Equal(4, p2p.FilledQuantity);
            Assert.Equal("Active", (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId)).Status);
        }
        var result = await commands.PlaceAsync(SmartBuy(seed, 40));
        Assert.Equal(40, result.FilledQuantity);
        var state = await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId);
        Assert.Equal("Active", state.Status); Assert.Equal(blockMakerLogin ? 40 : 18, state.NetYesContracts);
        await AssertSmartCollateralAsync(db, seed.MarketId); await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Smart_automatic_unfilled_p2p_remainder_reactivates_despite_inflated_legacy_fee_topup_depth()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext(); var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await control.SaveAsync(seed.AdminId, new(1, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, minimumP2pDepth = 5 }), true,
            "Retain standby while checking actual participant execution"));
        var user = User.RegisterExternal($"smart-legacy-depth-{Guid.NewGuid():N}@example.test", "Legacy liquidity", Now);
        var wallet = WalletAccount.CreateUser(user.Id, Now); wallet.Credit(89_500, Now);
        db.AddRange(user, wallet);
        var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        // These are valid pre-fee BUY orders: gross-only holds, no new fee snapshot. A later legacy
        // rate update requires 12,495 atoms extra per order, but their shared wallet has only 16,000 free.
        foreach (var outcome in new[] { seed.NoId, seed.NoId, seed.YesId })
        {
            market.IncrementBookVersion(Now);
            var resting = Order.Create(wallet.Id, market.Id, outcome, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
                OrderSource.Limit, 4900, 5, Guid.NewGuid(), market.BookVersion, Now);
            resting.SetReservedAtoms(24_500); wallet.Reserve(24_500, Now); db.Orders.Add(resting);
            var journal = LedgerJournal.Create(LedgerJournalType.OrderReserve, resting.Id.ToString(), $"reserve:{resting.Id}", Now)
                .Add(wallet.Id, LedgerBucket.Available, -24_500).Add(wallet.Id, LedgerBucket.Reserved, 24_500);
            journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
        }
        var oldFees = await db.TradingFeeSettings.SingleAsync();
        var updatedFees = TradingFeeProfile.Create(null, oldFees.Revision + 1, 1m, 1m, seed.AdminId, Now);
        db.TradingFeeProfiles.Add(updatedFees); oldFees.Update(updatedFees.Id, updatedFees.Revision);
        (await db.AutomaticMarketStates.SingleAsync(x => x.MarketId == market.Id)).SetStatus("Standby", null, Now);
        await db.SaveChangesAsync();

        var result = await commands.PlaceAsync(SmartBuy(seed, 10));

        Assert.Equal(10, result.FilledQuantity);
        Assert.Equal(5, (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == market.Id)).NetYesContracts);
        Assert.Equal("Active", (await db.AutomaticMarketStates.AsNoTracking().SingleAsync(x => x.MarketId == market.Id)).Status);
        Assert.Equal(5, await db.AutomaticExecutionRecords.Where(x => x.LiquiditySource == "SmartMM").SumAsync(x => x.Quantity));
        await AssertSmartCollateralAsync(db, seed.MarketId); await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Smart_automatic_daily_stop_survives_runtime_restart_and_utc_rollover_until_explicit_recovery()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            // Fixture has a multi-day observation period so only the daily accounting boundary changes.
            setup.Entry(await setup.Markets.SingleAsync(x => x.Id == seed.MarketId)).Property(x => x.ClosesAt).CurrentValue = Now.AddDays(3);
            setup.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
                PositionMovementType.Trade, 1, "smart-historical-realized-loss", Now.AddMinutes(-1), -100));
            await setup.SaveChangesAsync();
            var commands = new EfOrderCommandService(setup, new(), clock, SmartRuntime);
            var control = new EfAutomaticTradingControlService(setup, commands, SmartRuntime, clock);
            await control.SaveAsync(seed.AdminId, new(1, "Global", null, SmartOverrides(new
            { tradingMode = "Automatic", automaticEnabled = true, dailyStopLossAtoms = 100 }), true, "Set daily loss control"));
            Assert.Empty((await commands.PlaceAsync(SmartBuy(seed, 2) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel })).Fills);
        }
        clock.SetUtcNow(Now.AddDays(1));
        await using var db = database.CreateDbContext();
        var disabled = new EfOrderCommandService(db, new(), clock, new ConfigurationBuilder().Build());
        Assert.Empty((await disabled.PlaceAsync(SmartBuy(seed, 2) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel })).Fills);
        Assert.Equal("automatic_global_daily_stop_loss", (await db.AutomaticMarketStates.AsNoTracking().SingleAsync()).StopReason);
        var active = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        Assert.Empty((await active.PlaceAsync(SmartBuy(seed, 2) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel })).Fills);
        var settings = new EfAutomaticTradingControlService(db, active, SmartRuntime, clock);
        await settings.SaveAsync(seed.AdminId, new(2, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = false, dailyStopLossAtoms = 100 }), false, "Explicit loss stop recovery off"));
        var saved = await settings.SaveAsync(seed.AdminId, new(3, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, dailyStopLossAtoms = 100 }), true, "Explicit loss stop recovery on"));
        var stop = Assert.Single(saved.LossStops!);
        Assert.Empty((await active.PlaceAsync(SmartBuy(seed, 2) with { TimeInForce = OrderTimeInForce.ImmediateOrCancel })).Fills);
        await settings.ResetLossStopAsync(seed.AdminId, new("Global", null, stop.StopId, "Verified daily loss ended"));
        Assert.Equal(2, (await active.PlaceAsync(SmartBuy(seed, 2))).FilledQuantity);
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData("Global")]
    [InlineData("Category")]
    [InlineData("Market")]
    public async Task Loss_stop_reset_targets_one_trigger_without_changing_modes_or_bypassing_the_gates(string scope)
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var settings = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        var categoryId = await (from market in db.Markets join occurrence in db.Events on market.EventId equals occurrence.Id
                                where market.Id == seed.MarketId select occurrence.CategoryId).SingleAsync();
        await settings.SaveAsync(seed.AdminId, new(1, "Category", categoryId, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, dailyStopLossAtoms = 100, monthlyStopLossAtoms = 200 }), true, "Confirm the scoped pilot"));
        var configured = await settings.SaveAsync(seed.AdminId, new(2, "Global", null, SmartOverrides(new
        { tradingMode = "ClassicMm", dailyStopLossAtoms = 100, monthlyStopLossAtoms = 200 }), true, "Keep global Classic MM"));
        if (scope == "Market")
            configured = await settings.SaveAsync(seed.AdminId, new(configured.Revision, scope, seed.MarketId,
                SmartOverrides(new { dailyStopLossAtoms = 100, monthlyStopLossAtoms = 200 }), true, "Set market loss ceilings"));

        Guid? scopeId = scope == "Market" ? seed.MarketId : scope == "Category" ? categoryId : null;
        var stopKey = AutomaticTradingProfile.Key(scope, scopeId);
        var stopReason = $"automatic_{scope.ToLowerInvariant()}_daily_stop_loss";
        var other = scope == "Global"
            ? AutomaticLossStop.Create(AutomaticTradingProfile.Key("Category", categoryId), "automatic_category_daily_stop_loss", Now)
            : AutomaticLossStop.Create("Global", "automatic_global_daily_stop_loss", Now);
        if (scope == "Market") await db.Database.MigrateAsync("20261122174331_OutboxDispatchLeases");
        (await db.AutomaticMarketStates.SingleAsync()).SetStatus("RiskLimited", stopReason, Now);
        db.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
            PositionMovementType.Trade, 1, "daily-reset-limit", Now, -100));
        await db.SaveChangesAsync();
        if (scope == "Market") await db.Database.MigrateAsync();
        var stop = await db.Set<AutomaticLossStop>().AsNoTracking().SingleAsync(x => x.ScopeKey == stopKey);
        Assert.NotEqual(Guid.Empty, stop.StopId);
        Assert.Equal(stopReason, stop.Reason);
        Assert.Equal(Now, stop.TriggeredAt);
        db.Add(other);
        await db.SaveChangesAsync();

        var request = new AutomaticLossStopResetRequest(scope, scopeId, stop.StopId, "Reconcile the selected stop");
        Assert.Equal("automatic_loss_stop_changed", (await Assert.ThrowsAsync<DomainException>(() =>
            settings.ResetLossStopAsync(seed.AdminId, request with { StopId = Guid.NewGuid() }))).Message);
        Assert.Equal("automatic_loss_stop_limit_reached", (await Assert.ThrowsAsync<DomainException>(() =>
            settings.ResetLossStopAsync(seed.AdminId, request))).Message);
        db.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
            PositionMovementType.Trade, 1, "monthly-reset-limit", Now, -100));
        await db.SaveChangesAsync();
        clock.SetUtcNow(Now.AddDays(1));
        Assert.Equal("automatic_loss_stop_limit_reached", (await Assert.ThrowsAsync<DomainException>(() =>
            settings.ResetLossStopAsync(seed.AdminId, request))).Message);

        clock.SetUtcNow(Now.AddMonths(1));
        (await db.PlatformSafetyStates.SingleAsync()).StopForReconciliationDrift(seed.MarketId, ["test drift"], clock.GetUtcNow());
        await db.SaveChangesAsync();
        Assert.Equal("platform_safe_stop", (await Assert.ThrowsAsync<DomainException>(() => settings.ResetLossStopAsync(seed.AdminId, request))).Message);
        (await db.PlatformSafetyStates.SingleAsync()).Recover(seed.AdminId, "Confirm reconciliation before reset", clock.GetUtcNow());
        await db.SaveChangesAsync();
        var result = await settings.ResetLossStopAsync(seed.AdminId, request);
        Assert.Equal(configured.Revision, result.Revision);
        Assert.Equal("ClassicMm", result.Profiles.Single(p => p.Scope == "Global").Effective.TradingMode);
        Assert.Equal("Automatic", Assert.Single(result.Markets).TradingMode);
        Assert.Equal(other.StopId, Assert.Single(result.LossStops!).StopId);
        Assert.Null((await db.AutomaticMarketStates.AsNoTracking().SingleAsync()).StopReason);
        Assert.Single(await db.OutboxMessages.Where(x => x.Type == "admin.automatic-loss-stop-reset").ToArrayAsync());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Smart_automatic_yes_and_no_settlement_match_scenario_results_and_are_idempotent(bool yesWins)
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now); var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext(); var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        Assert.Equal(4, (await commands.PlaceAsync(SmartBuy(seed, 4))).FilledQuantity);
        Assert.Equal(2, (await commands.PlaceAsync(SmartBuy(seed, 2) with { OutcomeId = seed.NoId })).FilledQuantity);
        var risk = (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single(x => x.MarketId == seed.MarketId).Risk;
        var expectedPnl = risk.Outcomes.Single(x => x.OutcomeId == (yesWins ? seed.YesId : seed.NoId)).ProfitLossAtoms;
        var sumBefore = await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms);
        clock.SetUtcNow(Now.AddHours(1));
        var lifecycle = new EfMarketLifecycleAutomationService(db, commands, clock, NullLogger<EfMarketLifecycleAutomationService>.Instance);
        Assert.Equal(1, (await lifecycle.RunCycleAsync(10)).MarketsClosed);
        db.ChangeTracker.Clear();
        var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, yesWins ? seed.YesId : seed.NoId,
            seed.AdminId, "{\"source\":\"smart-settlement-fixture\"}", null, clock.GetUtcNow());
        resolution.AddPayout(seed.YesId, yesWins ? 10000 : 0); resolution.AddPayout(seed.NoId, yesWins ? 0 : 10000);
        resolution.Confirm(clock.GetUtcNow()); market.BeginResolving(clock.GetUtcNow()); db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();
        clock.SetUtcNow(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow));
        var controls = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await controls.SaveAsync(seed.AdminId, new(1, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, dailyStopLossAtoms = 1 }), true, "Protect settlement loss"));
        var settlements = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);
        Assert.False((await settlements.SettleAsync(market.Id)).AlreadyTerminal);
        Assert.True((await settlements.SettleAsync(market.Id)).AlreadyTerminal);
        Assert.True((await settlements.ReconcileAsync(market.Id)).IsValid);
        Assert.Equal(5_000_000 + expectedPnl, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.AccountId)).AvailableAtoms);
        Assert.Equal(expectedPnl, await db.PositionMovements.Where(x => x.FromAccountId == seed.AccountId).SumAsync(x => x.RealizedPnlAtoms ?? 0));
        var held = (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single(r => r.MarketId == seed.MarketId);
        Assert.Equal(Math.Max(0, -expectedPnl), held.Risk.WorstLossAtoms);
        if (expectedPnl < 0)
        {
            Assert.Contains(await db.Set<AutomaticLossStop>().ToArrayAsync(), x => x.ScopeKey == "Global");
            clock.SetUtcNow(clock.GetUtcNow().AddDays(1));
            var marketState = await db.AutomaticMarketStates.AsNoTracking().SingleAsync();
            await controls.SaveAsync(seed.AdminId, new(2, "Global", null, SmartOverrides(new
            { tradingMode = "Automatic", automaticEnabled = false, dailyStopLossAtoms = 1 }), false, "Explicit global disable"));
            var snapshot = await controls.SaveAsync(seed.AdminId, new(3, "Global", null, SmartOverrides(new
            { tradingMode = "Automatic", automaticEnabled = true, dailyStopLossAtoms = 1, lmsrB = 300 }), true, "Explicit global recovery"));
            var stop = Assert.Single(snapshot.LossStops!, x => x.Scope == "Global");
            await controls.ResetLossStopAsync(seed.AdminId, new("Global", null, stop.StopId, "Reviewed the settled inventory"));
            Assert.Empty(await db.Set<AutomaticLossStop>().ToArrayAsync());
            Assert.Equal(marketState.B, (await db.AutomaticMarketStates.AsNoTracking().SingleAsync()).B);
        }
        await new EfMarketMakerCapitalService(db, commands, SmartRuntime, clock).ReturnSettledAsync(10);
        var returnedRisk = (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).SingleOrDefault(r => r.MarketId == seed.MarketId);
        Assert.Equal(held.Risk.WorstLossAtoms, returnedRisk?.Risk.WorstLossAtoms ?? 0);
        Assert.Equal(sumBefore, await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms));
        await AssertBalancedJournalsAsync(db);
    }

    private static async Task<MakerMarket> SeedSmartAsync(RaceDatabase database, MutableTimeProvider clock,
        long maxPerOrder = 1_000_000, long userCap = 10_000_000)
    {
        var seed = await SeedMakerAsync(database, clock, approveCapital: false);
        await using var db = database.CreateDbContext();
        (await db.WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury)).Credit(10_000_000, Now);
        (await db.WalletAccounts.SingleAsync(x => x.Id == seed.ParticipantAccountId)).Credit(20_000_000, Now);
        await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        var revision = await db.AutomaticTradingProfiles.Where(x => x.Scope == "Global").Select(x => (long?)x.Revision).SingleOrDefaultAsync() ?? 0;
        var request = new AutomaticTradingFundingRequest(revision, Guid.NewGuid(), 5_000_000, 5_000_000, 400, "Fund Smart fixture collateral");
        await control.FundAsync(seed.AdminId, seed.MarketId, request);
        await control.FundAsync(seed.AdminId, seed.MarketId, request); // Funding replay must not mint twice.
        await control.SaveAsync(seed.AdminId, new(revision, "Global", null, SmartOverrides(new
        { tradingMode = "Automatic", automaticEnabled = true, maxMmFillPerOrderAtoms = maxPerOrder,
            maxMmExposurePerUserAtoms = userCap }), true, "Enable isolated Smart fixture"));
        return seed with { AccountId = (await db.MarketMakerCapitals.AsNoTracking().SingleAsync(x => x.MarketId == seed.MarketId)).AccountId };
    }

    private static Dictionary<string, JsonElement> SmartOverrides(object value) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;
    private static PlaceOrderCommand SmartBuy(MakerMarket seed, long quantity) => new(seed.ParticipantAccountId,
        seed.MarketId, seed.YesId, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 9900, quantity, Guid.NewGuid());
    private static async Task AssertSmartCollateralAsync(PredictionMarketDbContext db, Guid marketId)
    {
        var collateral = await db.MarketCollaterals.AsNoTracking().SingleAsync(x => x.MarketId == marketId);
        var ids = await db.Outcomes.Where(x => x.MarketId == marketId).Select(x => x.Id).ToArrayAsync();
        foreach (var id in ids) Assert.Equal(collateral.OutstandingSets, await db.Positions.Where(x => x.OutcomeId == id).SumAsync(x => x.Quantity));
        Assert.Equal(collateral.OutstandingSets * 10_000, collateral.LockedAtoms);
        Assert.All(await db.WalletAccounts.AsNoTracking().ToArrayAsync(), x => { Assert.True(x.AvailableAtoms >= 0); Assert.True(x.ReservedAtoms >= 0); });
    }
}
