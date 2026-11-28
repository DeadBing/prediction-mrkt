using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Classic_monitor_includes_loss_on_third_outcome_in_worst_company_scenario()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, outcomeCount: 3);
        await using var db = database.CreateDbContext();
        var placed = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(placed.Refreshed, placed.Error);
        var third = await db.Outcomes.Where(x => x.MarketId == seed.MarketId && x.SortOrder == 2).Select(x => x.Id).SingleAsync();
        var ask = await db.Orders.Where(x => x.AccountId == seed.AccountId && x.OutcomeId == third && x.Side == OrderSide.Sell &&
            x.Status == OrderStatus.Open).MinAsync(x => x.LimitPriceAtoms);
        var commands = new EfOrderCommandService(db, new(), clock, MakerRuntime);
        var bought = await commands.PlaceAsync(SmartBuy(seed, 1) with { OutcomeId = third, LimitPriceAtoms = ask });
        Assert.Equal(1, bought.FilledQuantity);
        var controls = new EfAutomaticTradingControlService(db, commands, MakerRuntime, clock);
        var view = (await controls.GetAsync(seed.AdminId)).Markets.Single(m => m.MarketId == seed.MarketId);
        Assert.Equal(ask, view.ResultYesAtoms);
        Assert.Equal(ask, view.ResultNoAtoms);
        Assert.Equal(ask - MarketConstants.PayoutAtoms, view.WorstCaseCompanyPnlAtoms);
    }

    [Fact]
    public async Task Classic_zero_category_stop_limit_disables_only_the_category()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var category = await db.MarketMakingCategorySettings.SingleAsync();
        var limits = RiskProfile.Create(category.CategoryId, 2, seed.AdminId, Now, null, null, null, null, null, null, 0, null);
        db.Add(limits); category.Update(true, limits.Id, Now);
        await db.SaveChangesAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, default);
        Assert.True(await MarketMakingControlReadModel.EnforceAutomaticStopsAsync(db, Now, default));
        await tx.CommitAsync();
        Assert.Equal("mm_positive_limits_required", (await db.MarketMakingCategorySettings.AsNoTracking().SingleAsync()).StopReason);
        Assert.Equal(SystemTradingSettings.ExchangeWithMm, (await db.SystemTradingSettings.AsNoTracking().SingleAsync()).Mode);
    }

    [Fact]
    public async Task Classic_batch_holds_all_resting_participant_wallets_before_placing_its_first_quote()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new(), clock, MakerRuntime);
        var resting = await commands.PlaceAsync(SmartBuy(seed, 1) with { LimitPriceAtoms = 100 });
        Assert.Equal(OrderStatus.Open, resting.Status);
        var inspected = false;
        var observe = new InterceptingMakerCommands(commands, async _ =>
        {
            if (inspected) return;
            await using var probe = new NpgsqlConnection(database.ConnectionString);
            await probe.OpenAsync();
            await using var check = new NpgsqlCommand("SELECT 1 FROM wallet_accounts WHERE \"Id\" = @account FOR UPDATE NOWAIT", probe);
            check.Parameters.AddWithValue("account", seed.ParticipantAccountId);
            var locked = await Assert.ThrowsAsync<PostgresException>(async () => await check.ExecuteScalarAsync());
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, locked.SqlState);
            inspected = true;
        });
        var refreshed = await Maker(db, clock, observe).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(refreshed.Refreshed, refreshed.Error);
        Assert.True(inspected);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == resting.OrderId)).Status);
    }

    [Fact]
    public async Task Concurrent_order_identity_on_two_markets_accepts_one_command_and_replays_that_command()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedMakerAsync(database, clock, approveCapital: false);
        var second = await SeedMakerAsync(database, clock, approveCapital: false);
        var a = SmartBuy(first, 1) with { LimitPriceAtoms = 1000 };
        var b = a with { MarketId = second.MarketId, OutcomeId = second.YesId };
        async Task<(PlaceOrderResult? Order, string? Error)> Submit(PlaceOrderCommand command)
        {
            await using var db = database.CreateDbContext();
            try { return (await new EfOrderCommandService(db, new(), clock, MakerRuntime).PlaceAsync(command), null); }
            catch (DomainException error) { return (null, error.Message); }
        }
        var attempts = await Task.WhenAll(Submit(a), Submit(b));
        Assert.Single(attempts, x => x.Order is not null);
        Assert.Equal("Client order id is already used by a different order request.", Assert.Single(attempts, x => x.Error is not null).Error);
        var winner = attempts[0].Order is not null ? a : b;
        Assert.Equal(attempts.Single(x => x.Order is not null).Order!.OrderId, (await Submit(winner)).Order!.OrderId);
        await using var check = database.CreateDbContext();
        Assert.Equal(1, await check.Orders.CountAsync(x => x.AccountId == a.AccountId && x.ClientOrderId == a.ClientOrderId));
        await AssertBalancedJournalsAsync(check);
    }

    [Fact]
    public async Task Smart_preview_matches_execution_without_waiting_for_settings_or_changing_an_order()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedSmartAsync(database, clock);
        await using var writer = database.CreateDbContext();
        await using var db = database.CreateDbContext();
        var orders = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var command = SmartBuy(seed, 23);
        var count = await db.Orders.CountAsync();
        var messages = await db.OutboxMessages.CountAsync();
        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.AccountId);
        var state = await db.AutomaticMarketStates.AsNoTracking().SingleAsync();
        PlaceOrderResult estimate;
        await using (var tx = await writer.Database.BeginTransactionAsync())
        {
            await MarketMakingControlReadModel.AcquireExecutionLockAsync(writer, default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            estimate = await orders.PreviewAsync(command, timeout.Token);
            Assert.Equal(count, await db.Orders.CountAsync());
            Assert.Equal(messages, await db.OutboxMessages.CountAsync());
            Assert.Equal(wallet.AvailableAtoms, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.AccountId)).AvailableAtoms);
            Assert.Equal(state.Revision, (await db.AutomaticMarketStates.AsNoTracking().SingleAsync()).Revision);
            await tx.RollbackAsync();
        }
        var execution = await orders.PlaceAsync(command);
        Assert.Equal(execution.FilledQuantity, estimate.FilledQuantity);
        Assert.Equal(execution.Fills.Select(x => (x.PriceAtoms, x.Quantity, x.FeeAtoms)),
            estimate.Fills.Select(x => (x.PriceAtoms, x.Quantity, x.FeeAtoms)));
    }

    [Fact]
    public async Task Smart_tick_bands_preserve_each_whole_contract_price_in_both_directions()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext();
        var orders = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var policy = (await AutomaticMarketPolicy.LoadAsync(db, seed.MarketId, default)).Options;
        foreach (var (side, count, limit) in new[] { (OrderSide.Buy, 100, 9900), (OrderSide.Sell, 60, 100) })
        {
            var state = await db.AutomaticMarketStates.AsNoTracking().SingleAsync(s => s.MarketId == seed.MarketId);
            var expected = Enumerable.Range(0, count).Select(i => LmsrQuoteEngine.NextContractPrice(state.B,
                state.InitialYesPriceBps, state.NetYesContracts + (side == OrderSide.Buy ? i : -i), state.NetNoContracts,
                true, side, policy.MinimumPriceAtoms, policy.MaximumPriceAtoms, policy.PriceTickAtoms)).ToArray();
            var result = await orders.PlaceAsync(SmartBuy(seed, count) with { Side = side, LimitPriceAtoms = limit });
            Assert.Equal(count, result.FilledQuantity);
            Assert.Equal(expected, result.Fills.SelectMany(fill => Enumerable.Repeat((int?)fill.PriceAtoms, (int)fill.Quantity)));
        }
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(OrderTimeInForce.ImmediateOrCancel)]
    [InlineData(OrderTimeInForce.FillOrKill)]
    public async Task Smart_projected_loss_never_latches_and_realized_market_override_stays_local(OrderTimeInForce tif)
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var settings = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await settings.SaveAsync(seed.AdminId, new(1, "Market", seed.MarketId,
            SmartOverrides(new { dailyStopLossAtoms = 1 }), true, "Local stop for this market"));
        // A position with a recorded basis above its Smart selling price would realize a loss on sale.
        var inventory = await db.Positions.SingleAsync(x => x.AccountId == seed.AccountId && x.OutcomeId == seed.YesId);
        db.Entry(inventory).Property(x => x.CostBasisAtoms).CurrentValue = inventory.Quantity * 9_000;
        await db.SaveChangesAsync();
        var order = SmartBuy(seed, 2) with { TimeInForce = tif };
        Assert.Empty((await commands.PlaceAsync(order)).Fills);
        Assert.Empty(await db.Set<AutomaticLossStop>().ToArrayAsync());
        Assert.DoesNotContain("stop_loss", (await db.AutomaticMarketStates.AsNoTracking().SingleAsync()).StopReason ?? "");
        var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        var categoryId = await db.Events.Where(x => x.Id == market.EventId).Select(x => x.CategoryId).SingleAsync();
        db.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
            PositionMovementType.Trade, 1, "posted-market-loss", Now, -1));
        await db.SaveChangesAsync();
        Assert.Empty((await commands.PlaceAsync(SmartBuy(seed, 1) with { TimeInForce = tif })).Fills);
        var latch = Assert.Single(await db.Set<AutomaticLossStop>().ToArrayAsync());
        Assert.Equal(AutomaticTradingProfile.Key("Market", seed.MarketId), latch.ScopeKey);
        Assert.Equal("automatic_market_daily_stop_loss", latch.Reason);
        Assert.Null(await AutomaticLossLimits.ActiveAsync(db, categoryId, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Smart_global_policy_skips_unfunded_and_nonbinary_markets_and_keeps_classic_pilot_separate()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var nonbinary = await SeedMakerAsync(database, clock, approveCapital: false, outcomeCount: 3);
        var unfunded = await SeedMakerAsync(database, clock, approveCapital: false);
        var funded = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.Equal("P2POnly", (await AutomaticMarketPolicy.LoadAsync(db, nonbinary.MarketId, default)).Options.TradingMode);
        Assert.False(await db.AutomaticMarketStates.AnyAsync(s => s.MarketId == unfunded.MarketId || s.MarketId == nonbinary.MarketId));
        Assert.DoesNotContain(funded.MarketId, await AutomaticMarketPolicy.ClassicMarketsAsync(db, Now, default));
        await using (var blocker = database.CreateDbContext())
        await using (var tx = await blocker.Database.BeginTransactionAsync())
        {
            await MarketMakingControlReadModel.AcquireExecutionLockAsync(blocker, default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Equal(new MarketMakerBatchResult(0, 0, 0, 0), await Maker(db, clock).RefreshConfiguredMarketsAsync(100, timeout.Token));
        }
        Assert.DoesNotContain(funded.MarketId, await AutomaticMarketPolicy.ClassicApprovedCapital(db).Select(x => x.MarketId).ToArrayAsync());
        var settings = new EfAutomaticTradingControlService(db, new EfOrderCommandService(db, new(), clock, SmartRuntime), SmartRuntime, clock);
        var rejected = await Assert.ThrowsAsync<DomainException>(() => settings.SaveAsync(funded.AdminId,
            new(1, "Market", nonbinary.MarketId, SmartOverrides(new { tradingMode = "Automatic" }), true, "Target a nonbinary market")));
        Assert.Equal("automatic_binary_market_required", rejected.Message);
    }
}
