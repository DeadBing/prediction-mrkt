using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Order_replay_preserves_initial_taker_fills_after_later_execution_cancellation_hiding_and_stop(bool legacy)
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await using var db = database.CreateDbContext();
        var service = Service(db);
        var opposite = new PlaceOrderCommand(seed.SecondWalletId, seed.MarketId, seed.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5000, 1, Guid.NewGuid());
        await service.PlaceAsync(opposite);
        var command = opposite with { AccountId = seed.FirstWalletId, OutcomeId = seed.YesOutcomeId, Quantity = 4, ClientOrderId = Guid.NewGuid() };
        await using var oldWriter = legacy ? TradingFeeTestModel.OpenPreReceiptWriter(db) : null;
        var receipt = await (oldWriter is null ? service : Service(oldWriter)).PlaceAsync(command);
        Assert.Equal(OrderStatus.PartiallyFilled, receipt.Status);
        Assert.Equal(1, Assert.Single(receipt.Fills).Quantity);
        // The legacy case cancels at the placement timestamp with no further fills.
        if (!legacy)
        {
            await service.PlaceAsync(opposite with { ClientOrderId = Guid.NewGuid() });
        }
        await service.CancelAsync(command.AccountId, receipt.OrderId);
        var market = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == seed.MarketId);
        var access = WhiteLabelEventAccess.Create(WhiteLabel.PlatformId, market.EventId, Now);
        access.SetEnabledByTenant(false, Now);
        db.Add(access); await db.SaveChangesAsync();
        var unavailable = await Assert.ThrowsAsync<DomainException>(() => service.PlaceAsync(command with { ClientOrderId = Guid.NewGuid() }));
        Assert.Equal("market_not_available", unavailable.Message);
        var state = await db.PlatformSafetyStates.SingleAsync();
        state.StopForReconciliationDrift(seed.MarketId, ["test stop"], Now); await db.SaveChangesAsync();
        var totals = (await db.Fills.CountAsync(), await db.OutboxMessages.CountAsync(), await db.LedgerJournals.CountAsync());
        var replay = await service.PlaceAsync(command with { ExpectedFeeProfileId = Guid.NewGuid(), ExpectedFeeProfileRevision = 123 });
        Assert.Equal((receipt.OrderId, receipt.Status, receipt.FilledQuantity, receipt.RemainingQuantity, receipt.SelfTradePrevented),
            (replay.OrderId, replay.Status, replay.FilledQuantity, replay.RemainingQuantity, replay.SelfTradePrevented));
        Assert.Equal(receipt.Fills, replay.Fills);
        Assert.Equal(totals, (await db.Fills.CountAsync(), await db.OutboxMessages.CountAsync(), await db.LedgerJournals.CountAsync()));
        Assert.Equal(OrderStatus.Cancelled, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == receipt.OrderId)).Status);
        if (!legacy)
        {
            var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync("20261123142009_AuditFollowup"));
            Assert.Contains("order placement receipts", downgrade.MessageText);
        }
    }

    [Fact]
    public async Task Previous_schema_upgrades_to_resolution_safety_workflow_with_operational_gate_seed()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync("20260811172706_GoogleExternalLogin");
        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var safety = await db.Set<PlatformSafetyState>().SingleAsync();
        Assert.Equal(PlatformSafetyState.SingletonId, safety.Id);
        Assert.False(safety.IsStopped);
    }

    [Fact]
    public async Task Concurrent_complementary_places_mint_one_fully_backed_set_batch()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return; // Local runs without CI PostgreSQL remain available; CI always supplies it.
        var seeded = await database.SeedMarketAsync();
        var start = NewStartSignal();

        var yesTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
        var noTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.SecondWalletId, seeded.MarketId, seeded.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 5, Guid.NewGuid()));

        start.SetResult();
        var results = await Task.WhenAll(yesTask, noTask);

        Assert.Equal(
            [OrderStatus.Open, OrderStatus.Filled],
            results.Select(x => x.Status).OrderBy(x => x).ToArray());
        await using var verify = database.CreateDbContext();
        Assert.Equal(2, await verify.Orders.CountAsync(x => x.MarketId == seeded.MarketId && x.Status == OrderStatus.Filled));
        Assert.Equal(2, await verify.Fills.CountAsync(x => x.MarketId == seeded.MarketId));
        var collateral = await verify.MarketCollaterals.SingleAsync(x => x.MarketId == seeded.MarketId);
        Assert.Equal(5, collateral.OutstandingSets);
        Assert.Equal(50_000, collateral.LockedAtoms);
        var collateralWallet = await verify.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
        Assert.Equal(collateral.LockedAtoms, collateralWallet.AvailableAtoms);
        Assert.Equal(0, collateralWallet.ReservedAtoms);
        var positions = await verify.Positions
            .Where(x => x.AccountId == seeded.FirstWalletId || x.AccountId == seeded.SecondWalletId)
            .ToListAsync();
        Assert.Equal(2, positions.Count);
        Assert.All(positions, position => Assert.Equal(5, position.Quantity));
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Persisted_platform_stop_blocks_a_real_postgres_place_without_partial_reservation()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        await using (var stopDb = database.CreateDbContext())
        {
            var state = await stopDb.Set<PlatformSafetyState>().SingleAsync();
            state.StopForReconciliationDrift(seeded.MarketId, ["collateral mismatch"], Now.AddMinutes(1));
            await stopDb.SaveChangesAsync();
        }

        await using (var commandDb = database.CreateDbContext())
        {
            var error = await Assert.ThrowsAsync<DomainException>(() => Service(commandDb).PlaceAsync(
                new PlaceOrderCommand(
                    seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid())));
            Assert.Contains("safe-stop", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var verify = database.CreateDbContext();
        Assert.Empty(await verify.Orders.Where(x => x.MarketId == seeded.MarketId).ToListAsync());
        var wallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.FirstWalletId);
        Assert.Equal(100_000, wallet.AvailableAtoms);
        Assert.Equal(0, wallet.ReservedAtoms);
    }

    [Fact]
    public async Task Concurrent_cancel_and_fill_has_one_legal_outcome_without_double_release()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        Guid restingOrderId;
        await using (var setup = database.CreateDbContext())
        {
            var result = await Service(setup).PlaceAsync(new PlaceOrderCommand(
                seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
            restingOrderId = result.OrderId;
        }

        var start = NewStartSignal();
        var cancelTask = CancelAfterStartAsync(database, start.Task, seeded.FirstWalletId, restingOrderId);
        var fillTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.SecondWalletId, seeded.MarketId, seeded.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 5, Guid.NewGuid()));

        start.SetResult();
        await Task.WhenAll(cancelTask, fillTask);

        await using var verify = database.CreateDbContext();
        var orders = await verify.Orders.Where(x => x.MarketId == seeded.MarketId).OrderBy(x => x.BookSequence).ToListAsync();
        var wallets = await verify.WalletAccounts
            .Where(x => x.Id == seeded.FirstWalletId || x.Id == seeded.SecondWalletId)
            .ToDictionaryAsync(x => x.Id);
        var collateral = await verify.MarketCollaterals.SingleAsync(x => x.MarketId == seeded.MarketId);
        var fillCount = await verify.Fills.CountAsync(x => x.MarketId == seeded.MarketId);

        if (fillCount == 0)
        {
            Assert.Equal([OrderStatus.Cancelled, OrderStatus.Open], orders.Select(x => x.Status));
            Assert.Equal(0, collateral.OutstandingSets);
            Assert.Equal(100_000, wallets[seeded.FirstWalletId].AvailableAtoms);
            Assert.Equal(0, wallets[seeded.FirstWalletId].ReservedAtoms);
            Assert.Equal(75_000, wallets[seeded.SecondWalletId].AvailableAtoms);
            Assert.Equal(25_000, wallets[seeded.SecondWalletId].ReservedAtoms);
        }
        else
        {
            Assert.Equal(2, fillCount);
            Assert.All(orders, order => Assert.Equal(OrderStatus.Filled, order.Status));
            Assert.Equal(5, collateral.OutstandingSets);
            Assert.All(wallets.Values, wallet => Assert.Equal(0, wallet.ReservedAtoms));
            Assert.Equal(150_000, wallets.Values.Sum(wallet => wallet.AvailableAtoms));
        }

        Assert.All(wallets.Values, wallet =>
        {
            Assert.True(wallet.AvailableAtoms >= 0);
            Assert.True(wallet.ReservedAtoms >= 0);
        });
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Reused_expire_service_does_not_overwrite_an_intervening_cancel_release()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        var orderIds = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            await using var placeDb = database.CreateDbContext();
            var placed = await Service(placeDb).PlaceAsync(new PlaceOrderCommand(
                seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 1_000, 5, Guid.NewGuid()));
            orderIds.Add(placed.OrderId);
        }

        await using var reusedDb = database.CreateDbContext();
        var reusedService = Service(reusedDb);
        await reusedService.ExpireAsync(seeded.FirstWalletId, orderIds[0]);
        await using (var cancelDb = database.CreateDbContext())
            await Service(cancelDb).CancelAsync(seeded.FirstWalletId, orderIds[1]);
        await reusedService.ExpireAsync(seeded.FirstWalletId, orderIds[2]);

        await using var verify = database.CreateDbContext();
        var wallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.FirstWalletId);
        Assert.Equal(100_000, wallet.AvailableAtoms);
        Assert.Equal(0, wallet.ReservedAtoms);
        var statuses = await verify.Orders.Where(x => orderIds.Contains(x.Id))
            .OrderBy(x => x.BookSequence).Select(x => x.Status).ToArrayAsync();
        Assert.Equal([OrderStatus.Expired, OrderStatus.Cancelled, OrderStatus.Expired], statuses);
        var market = await verify.Markets.SingleAsync(x => x.Id == seeded.MarketId);
        Assert.Equal(6, market.BookVersion);
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Economic_release_dispute_first_serializes_with_sibling_settlement()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedEconomicReleaseRaceAsync();
        await using (var triggerDb = database.CreateDbContext())
        {
            await triggerDb.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION test_delay_market_dispute_insert() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM pg_sleep(3);
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER test_delay_market_dispute_insert
                BEFORE INSERT ON market_disputes
                FOR EACH ROW EXECUTE FUNCTION test_delay_market_dispute_insert();
                """);
        }

        var submitTask = SubmitEconomicDisputeAsync(database, seeded);
        Assert.True(await WaitForDatabaseWaitAsync(
            database.ConnectionString, "economic-dispute-submit", "Timeout", "PgSleep"),
            "The dispute submission never reached its post-lock insert delay.");

        var settleTask = SettleEconomicSiblingAsync(database, seeded);
        Assert.True(await WaitForDatabaseWaitAsync(
            database.ConnectionString, "economic-sibling-settlement", "Lock", null),
            "Sibling settlement never waited for the economic-release transaction scope.");

        var dispute = await submitTask;
        var settlementError = await Assert.ThrowsAsync<DomainException>(async () => await settleTask);

        Assert.Equal(MarketDisputeStatus.PendingReview, dispute.Status);
        Assert.Contains("unresolved dispute", settlementError.Message, StringComparison.OrdinalIgnoreCase);
        await using var verify = database.CreateDbContext();
        var publicMarkets = new Infrastructure.Markets.EfMarketQueryService(verify);
        foreach (var marketId in new[] { seeded.DisputeMarketId, seeded.SettlementMarketId })
            Assert.Equal(dispute.Status, (await publicMarkets.GetMarketAsync(marketId))?.Resolution?.DisputeStatus);
        Assert.Contains(await verify.OutboxMessages.Where(x => x.Type == "market.group-dispute-changed")
            .Select(x => x.PayloadJson).ToArrayAsync(), payload => payload.Contains(seeded.SettlementMarketId.ToString()));
        Assert.Equal(MarketStatus.Resolving,
            (await verify.Markets.SingleAsync(market => market.Id == seeded.SettlementMarketId)).Status);
        Assert.Single(await verify.Set<MarketDispute>().Where(x => x.MarketId == seeded.DisputeMarketId).ToListAsync());
        Assert.DoesNotContain(seeded.SettlementMarketId,
            await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
                verify, seeded.ChallengeEndsAt, 10, CancellationToken.None));
        Assert.False(await verify.LedgerJournals.AnyAsync(
            journal => journal.IdempotencyKey == $"settlement:{seeded.SettlementMarketId}"));
    }

    [Fact]
    public async Task Economic_release_settlement_first_rejects_later_sibling_dispute_without_bond_mutation()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedEconomicReleaseRaceAsync();
        await using (var triggerDb = database.CreateDbContext())
        {
            await triggerDb.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION test_delay_settled_market_update() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM pg_sleep(3);
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER test_delay_settled_market_update
                BEFORE UPDATE OF "Status" ON markets
                FOR EACH ROW WHEN (NEW."Status" = 'Settled')
                EXECUTE FUNCTION test_delay_settled_market_update();
                """);
        }

        var settleTask = SettleEconomicSiblingAsync(database, seeded);
        Assert.True(await WaitForDatabaseWaitAsync(
            database.ConnectionString, "economic-sibling-settlement", "Timeout", "PgSleep"),
            "Sibling settlement never reached its post-group-lock status update delay.");

        var submitTask = SubmitEconomicDisputeAsync(database, seeded);
        Assert.True(await WaitForDatabaseWaitAsync(
            database.ConnectionString, "economic-dispute-submit", "Lock", null),
            "The dispute submission never waited for the economic-release transaction scope.");

        var settlement = await settleTask;
        var disputeError = await Assert.ThrowsAsync<DisputeWorkflowException>(async () => await submitTask);

        Assert.Equal(MarketStatus.Settled, settlement.Status);
        Assert.Equal(DisputeWorkflowErrors.MarketNotResolving, disputeError.Code);
        Assert.Contains("economic-release group", disputeError.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = database.CreateDbContext();
        var statuses = await verify.Markets
            .Where(market => market.EventId == seeded.EventId)
            .ToDictionaryAsync(market => market.Id, market => market.Status);
        Assert.Equal(MarketStatus.Settled, statuses[seeded.SettlementMarketId]);
        Assert.Equal(MarketStatus.Resolving, statuses[seeded.DisputeMarketId]);
        Assert.Empty(await verify.Set<MarketDispute>().ToListAsync());
        var eligibility = await new EfDisputeWorkflowService(
            verify, new FixedTimeProvider(seeded.ChallengeEndsAt.AddTicks(-1)))
            .GetEligibilityAsync(seeded.UserId, seeded.DisputeMarketId);
        Assert.False(eligibility.IsEligible);
        Assert.Equal(DisputeWorkflowErrors.MarketNotResolving, eligibility.IneligibilityReason);

        var disputeWallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.DisputeWalletId);
        Assert.Equal(100_000, disputeWallet.AvailableAtoms);
        Assert.Equal(0, disputeWallet.ReservedAtoms);
        var settlementWallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.SettlementWalletId);
        Assert.Equal(MarketConstants.PayoutAtoms, settlementWallet.AvailableAtoms);
        Assert.Equal(0, settlementWallet.ReservedAtoms);
        Assert.False(await verify.LedgerJournals.AnyAsync(
            journal => journal.Type == LedgerJournalType.DisputeBondReserve));
        Assert.Single(await verify.LedgerJournals.Where(
            journal => journal.IdempotencyKey == $"settlement:{seeded.SettlementMarketId}").ToListAsync());
        await AssertBalancedJournalsAsync(verify);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_place_waiting_for_a_wallet_rechecks_the_betting_cutoff(long ticksFromCutoff)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var cutoff = Now.AddMinutes(42);
        var seeded = await database.SeedMarketAsync(cutoff);
        await using (var makerDb = database.CreateDbContext())
            await Service(makerDb).PlaceAsync(new PlaceOrderCommand(
                seeded.SecondWalletId, seeded.MarketId, seeded.NoOutcomeId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 1, Guid.NewGuid()));

        await using var blocker = new NpgsqlConnection(database.ConnectionString);
        await blocker.OpenAsync();
        await using var heldTransaction = await blocker.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand(
            """SELECT "Id" FROM wallet_accounts WHERE "Id" = @id FOR UPDATE""", blocker, heldTransaction))
        {
            hold.Parameters.AddWithValue("id", seeded.FirstWalletId);
            await hold.ExecuteScalarAsync();
        }

        var clock = new MutableTimeProvider(cutoff.AddSeconds(-1));
        await using var placingDb = database.CreateDbContext("cutoff-wallet-place");
        var beforeOutbox = await placingDb.OutboxMessages.CountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var place = new EfOrderCommandService(placingDb, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build())
            .PlaceAsync(new PlaceOrderCommand(
                seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5_000, 1, Guid.NewGuid()), timeout.Token);
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "cutoff-wallet-place", "Lock", null));
            clock.SetUtcNow(cutoff.AddTicks(ticksFromCutoff));
        }
        finally
        {
            await heldTransaction.CommitAsync();
        }

        if (ticksFromCutoff < 0)
        {
            Assert.Equal(OrderStatus.Filled, (await place).Status);
            return;
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => place);
        Assert.Equal("Market is not open for trading.", error.Message);
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.Orders.ToListAsync());
        Assert.Empty(await verify.Fills.ToListAsync());
        Assert.Equal(beforeOutbox, await verify.OutboxMessages.CountAsync());
        var wallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.FirstWalletId);
        Assert.Equal(100_000, wallet.AvailableAtoms);
        Assert.Equal(0, wallet.ReservedAtoms);
        var collateral = await verify.MarketCollaterals.SingleAsync(x => x.MarketId == seeded.MarketId);
        Assert.Equal(0, collateral.OutstandingSets);
        Assert.Equal(0, collateral.LockedAtoms);
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Resolution_confirmation_starts_after_provider_delay_and_a_market_row_lock()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var start = Now.AddHours(-1);
        var cycleStartedAt = Now.AddMinutes(3);
        var providerReturnedAt = cycleStartedAt.AddMinutes(6);
        var confirmedAt = providerReturnedAt.AddMinutes(2);
        var category = Category.Create("hourly-race", "Hourly race");
        var predictionEvent = PredictionEvent.Create(category.Id, "hourly-race", "Hourly race", null, start);
        var market = Market.Create(predictionEvent.Id, "hourly-race", "Hourly race", "Frozen rules",
            MarketTemplate.PriceDirection, start, Now, start, HourlyWindowPlanner.TradingClosesAt(start, Now));
        market.ConfigureBinance("BTC-USDT", "1h", Now, 100m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(start);
        market.BeginClosing(Now);
        market.CompleteClosing(Now);
        var job = HourlyMarketJob.Create(HourlyWindowPlanner.AutomationKey("BTC-USDT", start),
            predictionEvent.Id, market.Id, "BTC-USDT", start, Now, start);
        job.MarkTrading(start);
        job.MarkAwaitingCandle(Now);
        var admin = TestAdmins.Platform("hourly-admin@example.test", "Hourly admin", start);
        await using (var seedDb = database.CreateDbContext())
        {
            seedDb.AddRange(category, predictionEvent, market, job, admin);
            await seedDb.SaveChangesAsync();
        }

        await using var blocker = new NpgsqlConnection(database.ConnectionString);
        await blocker.OpenAsync();
        await using var heldTransaction = await blocker.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand(
            """SELECT "Id" FROM markets WHERE "Id" = @id FOR UPDATE""", blocker, heldTransaction))
        {
            hold.Parameters.AddWithValue("id", market.Id);
            await hold.ExecuteScalarAsync();
        }

        var clock = new MutableTimeProvider(cycleStartedAt);
        var candle = new ReferenceCandleData("binance", "BTC-USDT", start, Now, 99m, 102m, 100m, 101m, 12m,
            "https://primary.binance.test/kline", "https://verification.binance.test/kline");
        await using var resolvingDb = database.CreateDbContext("resolution-after-io");
        var service = new EfHourlyMarketAutomationService(resolvingDb, new EmptyOrderCommandService(),
            new AdvancingReferencePriceProvider(candle, clock, providerReturnedAt),
            new ConfigurationBuilder().Build(), clock, NullLogger<EfHourlyMarketAutomationService>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var resolve = service.ResolveDueMarketsAsync(AutomationMaintenanceSettings.Uniform(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1))), timeout.Token);
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "resolution-after-io", "Lock", null));
            Assert.Equal(providerReturnedAt, clock.GetUtcNow());
            clock.SetUtcNow(confirmedAt);
        }
        finally
        {
            await heldTransaction.CommitAsync();
        }
        await resolve;

        await using var verify = database.CreateDbContext();
        var resolution = await verify.MarketResolutions.SingleAsync();
        Assert.Equal(confirmedAt, resolution.ConfirmedAt);
        Assert.False(resolution.IsSettlementEligibleAt(confirmedAt.AddMinutes(5).AddTicks(-1)));
        Assert.True(resolution.IsSettlementEligibleAt(confirmedAt.AddMinutes(5)));
        Assert.Equal(confirmedAt, (await verify.OutboxMessages.SingleAsync(
            x => x.Type == "market.resolution-confirmed")).OccurredAt);
    }

    private sealed class AdvancingReferencePriceProvider(
        ReferenceCandleData candle, MutableTimeProvider clock, DateTimeOffset returnedAt) : IReferencePriceProvider
    {
        public string Name => "binance";
        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            clock.SetUtcNow(returnedAt);
            return Task.FromResult(ReferencePriceFetchResult.Available(candle));
        }
        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static TaskCompletionSource NewStartSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<PlaceOrderResult> PlaceAfterStartAsync(
        RaceDatabase database,
        Task start,
        PlaceOrderCommand command)
    {
        await start;
        await using var db = database.CreateDbContext();
        return await Service(db).PlaceAsync(command);
    }

    private static async Task<CancelOrderResult?> CancelAfterStartAsync(
        RaceDatabase database,
        Task start,
        Guid accountId,
        Guid orderId)
    {
        await start;
        await using var db = database.CreateDbContext();
        return await Service(db).CancelAsync(accountId, orderId);
    }

    private static async Task<MarketDisputeResult> SubmitEconomicDisputeAsync(
        RaceDatabase database,
        SeededEconomicReleaseRace seeded)
    {
        await using var db = database.CreateDbContext("economic-dispute-submit");
        var service = new EfDisputeWorkflowService(
            db, new FixedTimeProvider(seeded.ChallengeEndsAt.AddTicks(-1)));
        return await service.SubmitAsync(new SubmitMarketDisputeCommand(
            seeded.UserId,
            seeded.DisputeMarketId,
            seeded.DisputeResolutionId,
            Guid.NewGuid(),
            "The economic release evidence does not match the official source"));
    }

    private static async Task<SettlementExecutionResult> SettleEconomicSiblingAsync(
        RaceDatabase database,
        SeededEconomicReleaseRace seeded)
    {
        await using var db = database.CreateDbContext("economic-sibling-settlement");
        var service = new EfMarketSettlementService(
            db,
            new EmptyOrderCommandService(),
            new FixedTimeProvider(seeded.ChallengeEndsAt),
            NullLogger<EfMarketSettlementService>.Instance);
        return await service.SettleAsync(seeded.SettlementMarketId);
    }

    private static async Task<bool> WaitForDatabaseWaitAsync(
        string connectionString,
        string applicationName,
        string waitEventType,
        string? waitEvent)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND application_name = @application_name
                  AND wait_event_type = @wait_event_type
                  AND (@wait_event::text IS NULL OR wait_event = @wait_event::text))
            """, connection);
        command.Parameters.AddWithValue("application_name", applicationName);
        command.Parameters.AddWithValue("wait_event_type", waitEventType);
        command.Parameters.AddWithValue("wait_event", (object?)waitEvent ?? DBNull.Value);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if ((bool)(await command.ExecuteScalarAsync())!) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private static EfOrderCommandService Service(PredictionMarketDbContext db) =>
        new(db, new OrderMatchingEngine(), new FixedTimeProvider(Now), new ConfigurationBuilder().Build());

    private static async Task AssertBalancedJournalsAsync(PredictionMarketDbContext db)
    {
        var journals = await db.LedgerJournals.Include(x => x.Entries).ToListAsync();
        Assert.NotEmpty(journals);
        Assert.All(journals, journal => Assert.Equal(0, journal.Entries.Sum(entry => entry.AmountAtoms)));
    }

    // The pre-upgrade fixture must write the old column shape, like the old binary.
    private sealed class LegacyMovementModelCustomizer(Microsoft.EntityFrameworkCore.Infrastructure.ModelCustomizerDependencies dependencies)
        : Microsoft.EntityFrameworkCore.Infrastructure.ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            TradingFeeTestModel.IgnoreFees(modelBuilder);
            modelBuilder.Entity<PositionMovement>().Ignore(x => x.RealizedPnlAtoms);
            modelBuilder.Entity<User>().Ignore(x => x.IsSuperAdmin);
            modelBuilder.Entity<MarketMakerCapital>().Ignore(x => x.PnlBasisVersion);
            TenancyTestModel.IgnoreTenancy(modelBuilder);
        }
    }

    private sealed class RaceDatabase : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;

        private RaceDatabase(string adminConnectionString, string connectionString, string databaseName)
        {
            _adminConnectionString = adminConnectionString;
            ConnectionString = connectionString;
            _databaseName = databaseName;
        }

        public string ConnectionString { get; }

        public static async Task<RaceDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_race_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new RaceDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }
            return result;
        }

        public PredictionMarketDbContext CreateDbContext(string? applicationName = null, bool legacySchema = false)
        {
            var connectionString = ConnectionString;
            if (!string.IsNullOrWhiteSpace(applicationName))
                connectionString = new NpgsqlConnectionStringBuilder(ConnectionString)
                {
                    ApplicationName = applicationName
                }.ConnectionString;
            var options = new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString);
            if (legacySchema) options.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, LegacyMovementModelCustomizer>();
            return new PredictionMarketDbContext(options.Options);
        }

        public async Task<SeededMarket> SeedMarketAsync(DateTimeOffset? tradingClosesAt = null)
        {
            await using var db = CreateDbContext();
            var category = Category.Create($"race-{Guid.NewGuid():N}", "Race tests");
            var predictionEvent = PredictionEvent.Create(category.Id, $"race-{Guid.NewGuid():N}", "Race event", null, Now);
            var market = Market.Create(predictionEvent.Id, $"race-{Guid.NewGuid():N}", "Concurrent market",
                "Two-outcome market for real PostgreSQL concurrency verification.", MarketTemplate.ManualBinary,
                Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2), tradingClosesAt);
            var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
            var no = market.AddOutcome("no", "No", 5_000, 1);
            market.Open(Now);
            var (firstUser, firstWallet) = UserWallet("first");
            var (secondUser, secondWallet) = UserWallet("second");
            var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Race collateral", Now);
            db.AddRange(category, predictionEvent, market, firstUser, secondUser, firstWallet, secondWallet, collateralWallet,
                MarketCollateral.Create(market.Id, collateralWallet.Id));
            await TradingFeeTestModel.UseZeroFeesAsync(db, Now);
            await db.SaveChangesAsync();
            return new SeededMarket(market.Id, yes.Id, no.Id, firstWallet.Id, secondWallet.Id);
        }

        public async Task<SeededEconomicReleaseRace> SeedEconomicReleaseRaceAsync()
        {
            await using var db = CreateDbContext();
            var confirmedAt = Now;
            var publishAt = confirmedAt.AddHours(-1);
            var category = Category.Create($"economic-race-{Guid.NewGuid():N}", "Economic race tests");
            var predictionEvent = PredictionEvent.Create(
                category.Id, $"economic-race-{Guid.NewGuid():N}", "Economic release race", null,
                confirmedAt.AddHours(-4));
            var externalId = Guid.NewGuid().ToString("N");
            var release = EconomicRelease.Create(
                "forexfactory", externalId, "CPI y/y", EconomicReleaseCountry.US, "USD",
                EconomicReleaseEventType.InflationCpiYoY, publishAt, confirmedAt.AddHours(-4));
            release.ApplyCalendarReading(
                "CPI y/y", EconomicReleaseEventType.InflationCpiYoY, publishAt,
                "2.8%", 2.8m, "2.7%", 2.7m, confirmedAt.AddHours(-4));
            release.AttachMarketGroup(predictionEvent.Id, 0.01m, confirmedAt.AddHours(-4));

            var admin = TestAdmins.Platform($"economic-admin-{Guid.NewGuid():N}@example.test", "economic-admin", confirmedAt.AddHours(-4));
            var user = User.RegisterExternal(
                $"economic-user-{Guid.NewGuid():N}@example.test", "economic-user", confirmedAt.AddHours(-4));
            var userWallet = WalletAccount.CreateUser(user.Id, confirmedAt.AddHours(-4));
            userWallet.Credit(100_000, confirmedAt.AddHours(-3));
            var settlementUser = User.RegisterExternal(
                $"economic-settlement-user-{Guid.NewGuid():N}@example.test", "economic-settlement-user",
                confirmedAt.AddHours(-4));
            var settlementWallet = WalletAccount.CreateUser(settlementUser.Id, confirmedAt.AddHours(-4));
            db.AddRange(category, predictionEvent, release, admin, user, userWallet, settlementUser, settlementWallet);

            Guid disputeMarketId = default;
            Guid disputeResolutionId = default;
            Guid settlementMarketId = default;
            foreach (var variant in Enum.GetValues<EconomicReleaseVariant>())
            {
                var market = Market.Create(
                    predictionEvent.Id, $"economic-race-{variant.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}",
                    $"Economic race {variant}", "Frozen economic-release rules", MarketTemplate.EconomicRelease,
                    confirmedAt.AddHours(-3), publishAt.AddMinutes(-5), confirmedAt.AddHours(-4));
                market.ConfigureEconomicRelease("forexfactory", externalId, publishAt);
                var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
                var no = market.AddOutcome("no", "No", 5_000, 1);
                market.Open(confirmedAt.AddHours(-3));
                market.BeginClosing(publishAt.AddMinutes(-5));
                market.CompleteClosing(publishAt.AddMinutes(-5));
                var resolution = MarketResolution.Propose(
                    market.Id, ResolutionMethod.EconomicRelease, yes.Id, admin.Id,
                    "{\"source\":\"forexfactory\"}", "https://example.test/economic-release",
                    confirmedAt.AddMinutes(-2));
                resolution.AddPayout(yes.Id, MarketConstants.PayoutAtoms);
                resolution.AddPayout(no.Id, 0);
                resolution.Confirm(confirmedAt);
                market.BeginResolving(confirmedAt);
                var link = EconomicReleaseMarket.Create(release.Id, market.Id, variant, confirmedAt.AddHours(-4));
                link.MarkResolved(resolution.Id, confirmedAt);
                var collateralWallet = WalletAccount.CreateSystem(
                    WalletAccountKind.MarketCollateral, $"Economic {variant} collateral", confirmedAt.AddHours(-4));
                var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
                db.AddRange(market, resolution, link, collateralWallet, collateral);

                if (variant == EconomicReleaseVariant.Increase)
                {
                    disputeMarketId = market.Id;
                    disputeResolutionId = resolution.Id;
                    var position = Position.Create(userWallet.Id, yes.Id);
                    position.Acquire(1, 5_000);
                    db.Positions.Add(position);
                }
                else if (variant == EconomicReleaseVariant.Decrease)
                {
                    settlementMarketId = market.Id;
                    collateral.Split(1);
                    collateralWallet.Credit(MarketConstants.PayoutAtoms, confirmedAt.AddHours(-3));
                    var settlementYesPosition = Position.Create(settlementWallet.Id, yes.Id);
                    settlementYesPosition.Acquire(1, 5_000);
                    var settlementNoPosition = Position.Create(settlementWallet.Id, no.Id);
                    settlementNoPosition.Acquire(1, 5_000);
                    db.Positions.AddRange(settlementYesPosition, settlementNoPosition);
                }
            }

            await db.SaveChangesAsync();
            return new SeededEconomicReleaseRace(
                predictionEvent.Id, user.Id, userWallet.Id, settlementWallet.Id,
                disputeMarketId, disputeResolutionId, settlementMarketId,
                confirmedAt.Add(MarketResolution.SettlementChallengeWindow));
        }

        public async ValueTask DisposeAsync()
        {
            if (!_databaseName.StartsWith("prediction_market_race_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", _databaseName);
                await terminate.ExecuteNonQueryAsync();
            }
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }

        private static (User User, WalletAccount Wallet) UserWallet(string prefix)
        {
            var user = User.RegisterExternal($"{prefix}-{Guid.NewGuid():N}@example.com", prefix, Now);
            var wallet = WalletAccount.CreateUser(user.Id, Now);
            wallet.Credit(100_000, Now);
            return (user, wallet);
        }
    }

    private sealed record SeededMarket(
        Guid MarketId,
        Guid YesOutcomeId,
        Guid NoOutcomeId,
        Guid FirstWalletId,
        Guid SecondWalletId);

    private sealed record SeededEconomicReleaseRace(
        Guid EventId,
        Guid UserId,
        Guid DisputeWalletId,
        Guid SettlementWalletId,
        Guid DisputeMarketId,
        Guid DisputeResolutionId,
        Guid SettlementMarketId,
        DateTimeOffset ChallengeEndsAt);

    private sealed class EmptyOrderCommandService : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(
            PlaceOrderCommand command,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CancelOrderResult?> CancelAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default) => Task.FromResult<CancelOrderResult?>(null);

        public Task<CancelOrderResult?> ExpireAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default) => Task.FromResult<CancelOrderResult?>(null);
    }
}
