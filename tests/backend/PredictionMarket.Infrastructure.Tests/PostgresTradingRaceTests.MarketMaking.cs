using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Central_mm_order_limit_clips_execution_and_preserves_participant_gtc_remainder()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        await SetCentralFixtureLimitsAsync(db, seed.AdminId, maxOrder: 10_200);
        var command = MakerTaker(seed) with { Quantity = 5, TimeInForce = OrderTimeInForce.GoodTillCancelled, Source = OrderSource.Limit };
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);

        var placed = await commands.PlaceAsync(command);

        Assert.Equal(2, placed.FilledQuantity);
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == placed.OrderId);
        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(3, order.RemainingQuantity);
        Assert.Equal(15_300, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.ParticipantAccountId)).ReservedAtoms);
        Assert.Equal(placed.OrderId, (await commands.PlaceAsync(command)).OrderId);
        Assert.True((await Maker(db, clock).RefreshMarketAsync(seed.MarketId)).Refreshed);
        Assert.Equal(3, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == placed.OrderId)).RemainingQuantity);
        Assert.Equal(10_200, await db.Fills.SumAsync(x => x.GrossAtoms));
        Assert.False(await db.Orders.AnyAsync(o => o.MarketId == order.MarketId && o.OutcomeId == order.OutcomeId &&
            o.Side == OrderSide.Sell && o.Source == OrderSource.MarketMaker && o.LimitPriceAtoms <= order.LimitPriceAtoms &&
            (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)));
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(4_900, 6, 10, 10)]
    [InlineData(4_700, 10, 10, 6)]
    public async Task Central_mm_smart_liquidity_supplements_binary_implied_participant_depth(int oppositePrice,
        long firstLevel, long secondLevel, long thirdLevel)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        await commands.PlaceAsync(new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.NoId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, oppositePrice, 4, Guid.NewGuid()));

        var refresh = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);

        Assert.True(refresh.Refreshed, refresh.Error);
        var asks = await db.Orders.AsNoTracking().Where(x => x.Source == OrderSource.MarketMaker &&
            x.OutcomeId == seed.YesId && x.Side == OrderSide.Sell && x.Status == OrderStatus.Open)
            .OrderBy(x => x.LimitPriceAtoms).ToArrayAsync();
        Assert.Equal([5_100, 5_200, 5_300], asks.Select(x => x.LimitPriceAtoms));
        Assert.Equal([firstLevel, secondLevel, thirdLevel], asks.Select(x => x.RemainingQuantity));
        Assert.Empty(await db.Fills.ToArrayAsync());
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Central_mm_refresh_reduces_existing_quotes_after_competitive_participant_liquidity_arrives()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        Assert.True((await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal(4, (await commands.PlaceAsync(MakerTaker(seed) with { Quantity = 4 })).FilledQuantity);
        var participantAsk = await commands.PlaceAsync(new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId,
            OrderSide.Sell, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_100, 4, Guid.NewGuid()));
        clock.SetUtcNow(Now.AddSeconds(1));

        Assert.True((await maker.RefreshMarketAsync(seed.MarketId)).Refreshed);

        Assert.Equal(6, (await db.Orders.AsNoTracking().SingleAsync(x => x.Source == OrderSource.MarketMaker &&
            x.OutcomeId == seed.YesId && x.Side == OrderSide.Sell && x.LimitPriceAtoms == 5_100 && x.Status == OrderStatus.Open)).RemainingQuantity);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == participantAsk.OrderId)).Status);
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Central_mm_global_volume_is_atomic_across_concurrent_markets(bool daily)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedMakerAsync(database, clock);
        var second = await SeedMakerAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(first.MarketId, MakerSettings(first.AccountId), first.AdminId)).Refreshed);
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(second.MarketId, MakerSettings(second.AccountId), second.AdminId)).Refreshed);
            await SetCentralFixtureLimitsAsync(setup, first.AdminId, dailyVolume: daily ? 15_300 : 100_000_000,
                monthlyVolume: daily ? 100_000_000 : 15_300);
        }
        var start = NewStartSignal();
        async Task<PlaceOrderResult> Place(MakerMarket seed)
        {
            await start.Task;
            await using var db = database.CreateDbContext();
            return await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
                MakerTaker(seed) with { Quantity = 5, Source = OrderSource.Limit, TimeInForce = OrderTimeInForce.GoodTillCancelled });
        }
        var firstPlace = Place(first); var secondPlace = Place(second);
        start.SetResult();

        var placed = await Task.WhenAll(firstPlace, secondPlace).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(3, placed.Sum(x => x.FilledQuantity));
        await using var verify = database.CreateDbContext();
        Assert.Equal(15_300, await verify.Fills.SumAsync(x => x.GrossAtoms));
        Assert.Equal(7, await verify.Orders.Where(x => x.Source == OrderSource.Limit).SumAsync(x => x.Quantity - x.FilledQuantity));
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(verify, Now, default);
        Assert.Equal(15_300, usage.DailyVolumeAtoms);
        Assert.Equal(15_300, usage.MonthlyVolumeAtoms);
        await AssertBalancedJournalsAsync(verify);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Central_mm_disabled_category_does_not_block_participant_complete_sets(bool inactiveCatalogCategory)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var category = await db.MarketMakingCategorySettings.SingleAsync();
        if (inactiveCatalogCategory)
        {
            var catalogCategory = await db.Categories.SingleAsync(x => x.Id == category.CategoryId);
            catalogCategory.Update(catalogCategory.Title, catalogCategory.SortOrder, false);
        }
        else category.Update(false, category.RiskProfileId, Now);
        await db.SaveChangesAsync();
        var extraUser = User.RegisterExternal($"central-mm-{Guid.NewGuid():N}@example.test", "Extra participant", Now);
        var extraWallet = WalletAccount.CreateUser(extraUser.Id, Now);
        extraWallet.Credit(100_000, Now);
        db.AddRange(extraUser, extraWallet);
        await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        var opposite = await commands.PlaceAsync(new PlaceOrderCommand(extraWallet.Id, seed.MarketId, seed.NoId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_100, 2, Guid.NewGuid()));

        var taker = await commands.PlaceAsync(MakerTaker(seed) with { Quantity = 2 });

        Assert.Equal(2, taker.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == opposite.OrderId)).Status);
        Assert.All(await db.Fills.ToArrayAsync(), fill => Assert.Equal(FillKind.CompleteSetMint, fill.Kind));
        Assert.Equal(0, (await MarketMakingControlReadModel.ReadUsageAsync(db, Now, default)).DailyVolumeAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Central_mm_scenario_limit_is_atomic_for_global_and_shared_event_risk(bool sharedEvent)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedMakerAsync(database, clock);
        var second = await SeedMakerAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            if (sharedEvent)
            {
                var firstEvent = await setup.Markets.Where(x => x.Id == first.MarketId).Select(x => x.EventId).SingleAsync();
                setup.Entry(await setup.Markets.SingleAsync(x => x.Id == second.MarketId)).Property(x => x.EventId).CurrentValue = firstEvent;
                await setup.SaveChangesAsync();
            }
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(first.MarketId, MakerSettings(first.AccountId), first.AdminId)).Refreshed);
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(second.MarketId, MakerSettings(second.AccountId), second.AdminId)).Refreshed);
            await SetCentralFixtureLimitsAsync(setup, first.AdminId, globalRisk: sharedEvent ? 10_000_000 : 9_800,
                eventRisk: sharedEvent ? 9_800 : 10_000_000);
        }
        var start = NewStartSignal();
        async Task<PlaceOrderResult> Place(MakerMarket seed)
        {
            await start.Task;
            await using var db = database.CreateDbContext();
            return await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime)
                .PlaceAsync(MakerTaker(seed) with { Quantity = 5 });
        }
        var firstPlace = Place(first); var secondPlace = Place(second); start.SetResult();

        var placed = await Task.WhenAll(firstPlace, secondPlace).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, placed.Sum(x => x.FilledQuantity));
        await using var verify = database.CreateDbContext();
        var risks = await MarketMakingControlReadModel.ReadRisksAsync(verify, default);
        Assert.Equal(9_800, risks.Sum(x => x.Risk.WorstLossAtoms));
        if (sharedEvent) Assert.Single(risks.Select(x => x.EventId).Distinct());
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Central_mm_lowered_risk_limit_keeps_positions_and_allows_risk_reducing_execution()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal(1, (await commands.PlaceAsync(MakerTaker(seed))).FilledQuantity);
        Assert.Equal(4_900, (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single().Risk.WorstLossAtoms);
        await SetCentralFixtureLimitsAsync(db, seed.AdminId, globalRisk: 1, eventRisk: 1);

        Assert.Equal(0, (await commands.PlaceAsync(MakerTaker(seed))).FilledQuantity);
        var reducing = await commands.PlaceAsync(MakerTaker(seed) with { OutcomeId = seed.NoId });

        Assert.Equal(1, reducing.FilledQuantity);
        Assert.Equal(0, (await MarketMakingControlReadModel.ReadRisksAsync(db, default)).Single().Risk.WorstLossAtoms);
        Assert.Equal(2, await db.Fills.SumAsync(x => x.Quantity));
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Central_mm_realized_stop_loss_blocks_mm_without_blocking_participant_orders(bool daily)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        await SetCentralFixtureLimitsAsync(db, seed.AdminId, dailyStop: daily ? 100 : 10_000_000,
            monthlyStop: daily ? 10_000_000 : 100);
        db.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
            PositionMovementType.Trade, 1, "historical-realized-mm-loss", Now.AddMinutes(-1), -100));
        await db.SaveChangesAsync();

        var placed = await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
            MakerTaker(seed) with { Quantity = 2, Source = OrderSource.Limit, TimeInForce = OrderTimeInForce.GoodTillCancelled });

        Assert.Equal(0, placed.FilledQuantity);
        Assert.Equal(OrderStatus.Open, placed.Status);
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, Now, default);
        Assert.Equal(-100, usage.DailyPnlAtoms);
        Assert.Equal(-100, usage.MonthlyPnlAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Central_mm_realized_stop_loss_clips_the_loss_making_fill_before_ledger_mutation()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var capitalService = CapitalService(db, clock);
        var request = CapitalRequest(600_000, 0) with
        {
            FairValue = new("Independent revised evidence", Now, Now.AddMinutes(15),
                new Dictionary<Guid, int> { [seed.YesId] = 4_000, [seed.NoId] = 6_000 })
        };
        var proposal = await capitalService.ProposeAsync(seed.MarketId, seed.AdminId, request);
        await capitalService.ConfirmAsync(seed.MarketId, proposal.Id, seed.AdminId);
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        await SetCentralFixtureLimitsAsync(db, seed.AdminId, dailyStop: 2_700);

        var placed = await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
            MakerTaker(seed) with { Quantity = 5, LimitPriceAtoms = 4_100, Source = OrderSource.Limit,
                TimeInForce = OrderTimeInForce.GoodTillCancelled });

        Assert.Equal(3, placed.FilledQuantity);
        Assert.Equal(2, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == placed.OrderId)).RemainingQuantity);
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, Now, default);
        Assert.Equal(-2_700, usage.DailyPnlAtoms);
        Assert.Equal(-2_700, usage.MonthlyPnlAtoms);
        Assert.Equal(12_300, usage.DailyVolumeAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Central_mm_quote_refresh_commits_permitted_partial_fill_when_it_latches_stop_loss()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var service = CapitalService(db, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest(600_000, 0) with
        {
            FairValue = new("Independent revised evidence", Now, Now.AddMinutes(15),
                new Dictionary<Guid, int> { [seed.YesId] = 4_000, [seed.NoId] = 6_000 })
        });
        await service.ConfirmAsync(seed.MarketId, proposal.Id, seed.AdminId);
        var participant = await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
            MakerTaker(seed) with { Quantity = 5, LimitPriceAtoms = 4_100, Source = OrderSource.Limit,
                TimeInForce = OrderTimeInForce.GoodTillCancelled });
        await SetCentralFixtureLimitsAsync(db, seed.AdminId, dailyStop: 2_700);

        var refreshed = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);

        Assert.Null(refreshed.Error);
        Assert.Equal(3, await db.Fills.SumAsync(x => x.Quantity));
        var remaining = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == participant.OrderId);
        Assert.Equal(2, remaining.RemainingQuantity);
        Assert.Equal(OrderStatus.PartiallyFilled, remaining.Status);
        Assert.Equal(SystemTradingSettings.ExchangeOnly, (await db.SystemTradingSettings.AsNoTracking().SingleAsync()).Mode);
        Assert.Equal(-2_700, (await MarketMakingControlReadModel.ReadUsageAsync(db, Now, default)).DailyPnlAtoms);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Central_mm_settlement_serializes_realized_loss_before_another_market_can_fill()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var settledSeed = await SeedMakerAsync(database, clock);
        var tradingSeed = await SeedMakerAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(settledSeed.MarketId,
                MakerSettings(settledSeed.AccountId), settledSeed.AdminId)).Refreshed);
            Assert.Equal(1, (await new EfOrderCommandService(setup, new OrderMatchingEngine(), clock, MakerRuntime)
                .PlaceAsync(MakerTaker(settledSeed))).FilledQuantity);
            setup.Entry(await setup.Markets.SingleAsync(x => x.Id == tradingSeed.MarketId))
                .Property(x => x.ClosesAt).CurrentValue = Now.AddHours(3);
            await setup.SaveChangesAsync();
            clock.SetUtcNow(Now.AddHours(1));
            await Maker(setup, clock).ConfigureMarketAsync(settledSeed.MarketId,
                MakerSettings(settledSeed.AccountId) with { Enabled = false }, settledSeed.AdminId);
            setup.ChangeTracker.Clear();
            var market = await setup.Markets.SingleAsync(x => x.Id == settledSeed.MarketId);
            market.BeginClosing(clock.GetUtcNow()); market.CompleteClosing(clock.GetUtcNow());
            var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, settledSeed.YesId,
                settledSeed.AdminId, "{\"source\":\"MM settlement serialization regression\"}", null, clock.GetUtcNow());
            resolution.AddPayout(settledSeed.YesId, 10_000); resolution.AddPayout(settledSeed.NoId, 0);
            resolution.Confirm(clock.GetUtcNow()); market.BeginResolving(clock.GetUtcNow());
            setup.MarketResolutions.Add(resolution); await setup.SaveChangesAsync();
            clock.SetUtcNow(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow));
            var capitalService = CapitalService(setup, clock);
            var proposal = await capitalService.ProposeAsync(tradingSeed.MarketId, tradingSeed.AdminId,
                CapitalRequest(600_000, 0) with { FairValue = FixtureFairValue(tradingSeed.YesId, tradingSeed.NoId, clock.GetUtcNow()) });
            await capitalService.ConfirmAsync(tradingSeed.MarketId, proposal.Id, tradingSeed.AdminId);
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(tradingSeed.MarketId,
                MakerSettings(tradingSeed.AccountId), tradingSeed.AdminId)).Refreshed);
            await SetCentralFixtureLimitsAsync(setup, tradingSeed.AdminId, dailyStop: 4_900);
        }
        await using var blocker = database.CreateDbContext();
        await using var blockerTx = await blocker.Database.BeginTransactionAsync();
        await blocker.WalletAccounts.FromSqlInterpolated($"SELECT * FROM wallet_accounts WHERE \"Id\" = {settledSeed.AccountId} FOR UPDATE").SingleAsync();
        await using var settlementDb = database.CreateDbContext("mm-settlement-limits");
        await using var tradingDb = database.CreateDbContext("mm-after-settlement");
        await settlementDb.Database.OpenConnectionAsync();
        await tradingDb.Database.OpenConnectionAsync();
        await using var observer = new NpgsqlConnection(database.ConnectionString);
        await observer.OpenAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var settlementOrders = new EfOrderCommandService(settlementDb, new OrderMatchingEngine(), clock, MakerRuntime);
        var settlement = new EfMarketSettlementService(settlementDb, settlementOrders, clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EfMarketSettlementService>.Instance);
        var settlementTask = settlement.SettleAsync(settledSeed.MarketId, timeout.Token);
        Task<PlaceOrderResult>? tradeTask = null;
        Exception? coordinationFailure = null;
        try
        {
            Assert.True(await WaitForMmDatabaseBlockAsync(observer,
                ((NpgsqlConnection)settlementDb.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)blocker.Database.GetDbConnection()).ProcessID,
                "wallet_accounts", settlementTask, timeout.Token), "Settlement must reach the blocked wallet while holding the central settings row.");
            tradeTask = new EfOrderCommandService(tradingDb, new OrderMatchingEngine(), clock, MakerRuntime)
                .PlaceAsync(MakerTaker(tradingSeed), timeout.Token);
            Assert.True(await WaitForMmDatabaseBlockAsync(observer,
                ((NpgsqlConnection)tradingDb.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)settlementDb.Database.GetDbConnection()).ProcessID,
                "system_trading_settings", tradeTask, timeout.Token), "The other market must wait for settlement's central settings row lock.");
            Assert.False(tradeTask.IsCompleted);
        }
        catch (Exception exception) { coordinationFailure = exception; }
        finally
        {
            try { await blockerTx.RollbackAsync(); }
            finally
            {
                // Observe both commands even when a lock assertion fails, before their contexts can dispose.
                try { await Task.WhenAll(settlementTask, (Task?)tradeTask ?? Task.CompletedTask); }
                catch (Exception commandFailure) when (coordinationFailure is not null)
                {
                    throw new AggregateException("The MM serialization race failed before all commands completed.", coordinationFailure, commandFailure);
                }
            }
        }
        if (coordinationFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(coordinationFailure).Throw();

        Assert.Equal(MarketStatus.Settled, (await settlementTask).Status);
        Assert.Equal(0, (await tradeTask!).FilledQuantity);
        await using var verify = database.CreateDbContext();
        Assert.Equal(-4_900, (await MarketMakingControlReadModel.ReadUsageAsync(verify, clock.GetUtcNow(), default)).DailyPnlAtoms);
        Assert.Equal(SystemTradingSettings.ExchangeOnly, (await verify.SystemTradingSettings.SingleAsync()).Mode);
        Assert.Empty(await verify.Fills.Where(x => x.MarketId == tradingSeed.MarketId).ToArrayAsync());
        await AssertBalancedJournalsAsync(verify);
    }

    private static async Task<bool> WaitForMmDatabaseBlockAsync(NpgsqlConnection observer, int waitingPid,
        int blockingPid, string tableName, Task operation, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid = @waiting_pid
                  AND wait_event_type = 'Lock'
                  AND @blocking_pid = ANY(pg_blocking_pids(pid))
                  AND query LIKE '%' || @table_name || '%')
            """, observer);
        command.Parameters.AddWithValue("waiting_pid", waitingPid);
        command.Parameters.AddWithValue("blocking_pid", blockingPid);
        command.Parameters.AddWithValue("table_name", tableName);
        var deadline = Environment.TickCount64 + 30_000;
        while (Environment.TickCount64 < deadline)
        {
            if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!) return true;
            if (operation.IsCompleted) { await operation; return false; }
            await Task.Delay(25, cancellationToken);
        }
        return false;
    }

    [Fact]
    public async Task Central_mm_usage_places_realized_losses_in_utc_period_and_ignores_future_rows()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await SeedMakerAsync(database, new MutableTimeProvider(Now));
        await using var db = database.CreateDbContext();
        var boundary = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var (movementAt, pnl) in new[] { (boundary.AddMilliseconds(-1), -10L), (boundary, -20L), (boundary.AddMilliseconds(1), -30L), (boundary.AddSeconds(2), -40L) })
            db.PositionMovements.Add(PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId,
                PositionMovementType.Trade, 1, $"utc-mm-pnl:{movementAt:O}", movementAt, pnl));
        await db.SaveChangesAsync();

        var before = await MarketMakingControlReadModel.ReadUsageAsync(db, boundary.AddMilliseconds(-1), default);
        var at = await MarketMakingControlReadModel.ReadUsageAsync(db, boundary, default);
        var after = await MarketMakingControlReadModel.ReadUsageAsync(db, boundary.AddSeconds(1), default);

        Assert.Equal(-10, before.DailyPnlAtoms);
        Assert.Equal(-10, before.MonthlyPnlAtoms);
        Assert.Equal(-20, at.DailyPnlAtoms);
        Assert.Equal(-20, at.MonthlyPnlAtoms);
        Assert.Equal(-50, after.DailyPnlAtoms);
        Assert.Equal(-50, after.MonthlyPnlAtoms);
    }

    [Fact]
    public async Task Central_mm_unknown_current_period_realized_history_fails_closed_and_preserves_the_row()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var legacy = PositionMovement.Create(seed.YesId, seed.AccountId, seed.ParticipantAccountId, PositionMovementType.Trade,
            1, "historical-mm-realized-result-unknown", Now.AddMinutes(-1));
        db.PositionMovements.Add(legacy);
        db.Entry(legacy).Property(x => x.RealizedPnlAtoms).CurrentValue = null;
        await db.SaveChangesAsync();

        var placed = await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
            MakerTaker(seed) with { Source = OrderSource.Limit, TimeInForce = OrderTimeInForce.GoodTillCancelled });

        Assert.Equal(0, placed.FilledQuantity);
        Assert.Equal(OrderStatus.Open, placed.Status);
        Assert.Null((await db.PositionMovements.AsNoTracking().SingleAsync(x => x.Id == legacy.Id)).RealizedPnlAtoms);
        Assert.Empty(await db.Fills.ToArrayAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Central_mm_off_with_disabled_runtime_cancels_only_approved_quotes_and_preserves_exchange_trading(bool worker)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        var participantOrder = await commands.PlaceAsync(MakerTaker(seed) with { LimitPriceAtoms = 100,
            Source = OrderSource.Limit, TimeInForce = OrderTimeInForce.GoodTillCancelled });
        var settings = await db.SystemTradingSettings.SingleAsync();
        settings.Stop("Operator switched to Exchange Only", Now);
        await db.SaveChangesAsync();
        var disabledRuntime = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var disabledCommands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, disabledRuntime);
        if (worker)
        {
            var maker = new EfMarketMakerService(db, disabledCommands, disabledRuntime, clock,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<EfMarketMakerService>.Instance,
                CapitalService(db, clock, disabledRuntime));
            await maker.RefreshConfiguredMarketsAsync(10);
        }
        else
        {
            var placed = await disabledCommands.PlaceAsync(MakerTaker(seed) with { LimitPriceAtoms = 100,
                Source = OrderSource.Limit, TimeInForce = OrderTimeInForce.GoodTillCancelled });
            Assert.Equal(OrderStatus.Open, placed.Status);
        }

        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == seed.MarketId)).Status);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == participantOrder.OrderId)).Status);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        Assert.Empty(await db.OutboxMessages.Where(x => x.Type == "system.critical-incident").ToArrayAsync());
        Assert.Equal(2, await db.Positions.CountAsync(x => x.AccountId == seed.AccountId && x.Quantity == 50));
        await AssertBalancedJournalsAsync(db);
    }

    private static async Task SetCentralFixtureLimitsAsync(PredictionMarketDbContext db, Guid actorId,
        long dailyVolume = 100_000_000, long monthlyVolume = 100_000_000, long maxOrder = 1_000_000,
        long dailyStop = 10_000_000, long monthlyStop = 10_000_000, long eventRisk = 10_000_000, long globalRisk = 10_000_000)
    {
        db.ChangeTracker.Clear();
        var settings = await db.SystemTradingSettings.SingleAsync();
        var profile = RiskProfile.Create(null, settings.Revision + 1, actorId, Now, 100_000_000, globalRisk, eventRisk,
            dailyVolume, monthlyVolume, maxOrder, dailyStop, monthlyStop);
        db.RiskProfiles.Add(profile);
        settings.Update(SystemTradingSettings.ExchangeWithMm, profile.Id, 3, 10, Now);
        await db.SaveChangesAsync();
    }
}
