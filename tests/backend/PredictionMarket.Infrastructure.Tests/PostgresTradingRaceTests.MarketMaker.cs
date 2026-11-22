using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    private static readonly IConfiguration MakerRuntime = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["MarketMaker:Enabled"] = "true", ["MarketMaker:MaxPilotLossAtoms"] = "10000000" }).Build();

    [Fact]
    public async Task Enabled_mm_provisions_trades_refreshes_and_settles_without_losing_collateral()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        var configured = await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(configured.Refreshed, configured.Error);
        Assert.Equal(12, configured.QuotesPlaced);
        var originalQuotes = await db.Orders.AsNoTracking().Select(x => x.Id).ToArrayAsync();

        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        var buy = new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5_100, 7, Guid.NewGuid());
        var purchase = await commands.PlaceAsync(buy);
        Assert.Equal(7, purchase.FilledQuantity);
        Assert.Equal(purchase.OrderId, (await commands.PlaceAsync(buy)).OrderId);
        var resale = await commands.PlaceAsync(new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId,
            OrderSide.Sell, OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 4_900, 2, Guid.NewGuid()));
        Assert.Equal(2, resale.FilledQuantity);
        Assert.Equal(5, (await db.Positions.AsNoTracking().SingleAsync(x =>
            x.AccountId == seed.ParticipantAccountId && x.OutcomeId == seed.YesId)).Quantity);
        Assert.All(await db.Fills.AsNoTracking().ToListAsync(), fill => Assert.Equal(FillKind.Trade, fill.Kind));

        clock.SetUtcNow(Now.AddSeconds(5));
        await using (var restarted = database.CreateDbContext())
        {
            var refresh = await Maker(restarted, clock).RefreshMarketAsync(seed.MarketId);
            Assert.True(refresh.Refreshed, refresh.Error);
            Assert.Equal(12, refresh.QuotesPlaced);
            Assert.False(await restarted.Orders.AnyAsync(x => originalQuotes.Contains(x.Id) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        }

        clock.SetUtcNow(Now.AddHours(1));
        var cutoffError = await Assert.ThrowsAsync<DomainException>(() => commands.PlaceAsync(buy with { ClientOrderId = Guid.NewGuid() }));
        Assert.Contains("not open", cutoffError.Message);
        var lifecycle = new EfMarketLifecycleAutomationService(db, commands, clock, NullLogger<EfMarketLifecycleAutomationService>.Instance);
        var closed = await lifecycle.RunCycleAsync(10);
        Assert.Equal(0, closed.Failed);
        Assert.Equal(1, closed.MarketsClosed);
        Assert.Equal(12, await db.Orders.CountAsync(x => x.Source == OrderSource.MarketMaker && x.Status == OrderStatus.Expired));
        db.ChangeTracker.Clear();
        var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        Assert.Equal(MarketStatus.Closed, market.Status);
        // Resolution authorization has its own regression suite; this supplies the confirmed payout fixture
        // and exercises the real challenge-window and settlement services with both user and MM holdings.
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, seed.YesId, seed.AdminId,
            "{\"source\":\"mm-lifecycle-test\"}", null, clock.GetUtcNow());
        resolution.AddPayout(seed.YesId, MarketConstants.PayoutAtoms);
        resolution.AddPayout(seed.NoId, 0);
        resolution.Confirm(clock.GetUtcNow());
        market.BeginResolving(clock.GetUtcNow());
        db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();
        var settlements = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);
        await Assert.ThrowsAsync<DomainException>(() => settlements.SettleAsync(market.Id));
        clock.SetUtcNow(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow));
        var settled = await settlements.SettleAsync(market.Id);
        Assert.Equal(MarketStatus.Settled, settled.Status);
        Assert.True((await settlements.SettleAsync(market.Id)).AlreadyTerminal);
        Assert.True((await settlements.ReconcileAsync(market.Id)).IsValid);
        Assert.All(await db.Positions.AsNoTracking().ToListAsync(), position =>
        {
            Assert.Equal(0, position.Quantity);
            Assert.Equal(0, position.ReservedQuantity);
        });
        Assert.Equal(2_100_000, await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms));
        Assert.Equal(0, await db.WalletAccounts.SumAsync(x => x.ReservedAtoms));
        var capitalService = CapitalService(db, clock);
        var beforeReturn = (await capitalService.GetAsync(seed.MarketId)).Capital!;
        var safetyState = await db.PlatformSafetyStates.SingleAsync();
        safetyState.StopForReconciliationDrift(seed.MarketId, ["return guard fixture"], clock.GetUtcNow());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => capitalService.ReturnSettledAsync(10));
        Assert.Null((await capitalService.GetAsync(seed.MarketId)).Capital!.ReturnedAt);
        db.ChangeTracker.Clear();
        safetyState = await db.PlatformSafetyStates.SingleAsync();
        safetyState.Recover(seed.AdminId, "Reconciliation fixture recovered", clock.GetUtcNow());
        await db.SaveChangesAsync();
        await capitalService.ReturnSettledAsync(10);
        await capitalService.ReturnSettledAsync(10);
        var returned = (await capitalService.GetAsync(seed.MarketId)).Capital!;
        Assert.Equal(beforeReturn.AvailableAtoms, returned.ReturnedAtoms);
        Assert.Equal(0, returned.AvailableAtoms);
        Assert.NotNull(returned.ReturnedAt);
        Assert.Equal(Math.Max(0, returned.FundedAtoms - returned.ReturnedAtoms), returned.FinalLossAtoms);
        Assert.Equal(returned.FinalLossAtoms, (await capitalService.GetAsync(seed.MarketId)).PilotUsedRiskAtoms);
        Assert.Equal(1, await db.LedgerJournals.CountAsync(x => x.IdempotencyKey.StartsWith($"mm-capital:return:{seed.MarketId}:")));
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_capital_is_returned_after_a_void_settlement_cancels_the_market()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal(7, (await commands.PlaceAsync(new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId,
            OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5_100, 7, Guid.NewGuid()))).FilledQuantity);

        clock.SetUtcNow(Now.AddHours(1));
        var lifecycle = new EfMarketLifecycleAutomationService(db, commands, clock, NullLogger<EfMarketLifecycleAutomationService>.Instance);
        Assert.Equal(1, (await lifecycle.RunCycleAsync(10)).MarketsClosed);
        db.ChangeTracker.Clear();
        var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Void, null, seed.AdminId,
            "{\"source\":\"mm-void-test\"}", null, clock.GetUtcNow());
        resolution.AddPayout(seed.YesId, MarketConstants.PayoutAtoms / 2);
        resolution.AddPayout(seed.NoId, MarketConstants.PayoutAtoms / 2);
        resolution.Confirm(clock.GetUtcNow());
        market.BeginResolving(clock.GetUtcNow());
        db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();
        clock.SetUtcNow(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow));
        var settlements = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);
        Assert.Equal(MarketStatus.Cancelled, (await settlements.SettleAsync(market.Id)).Status);

        var capitalService = CapitalService(db, clock);
        var beforeReturn = (await capitalService.GetAsync(seed.MarketId)).Capital!;
        Assert.Null(beforeReturn.ReturnedAt);
        Assert.True(beforeReturn.AvailableAtoms > 0);
        var cashResult = beforeReturn.AvailableAtoms + beforeReturn.ReservedAtoms - beforeReturn.FundedAtoms;
        Assert.NotEqual(0, cashResult);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        var report = (await control.GetAsync(seed.AdminId)).Markets.Single(m => m.MarketId == seed.MarketId);
        Assert.Equal(cashResult, report.ResultYesAtoms);
        Assert.Equal(cashResult, report.ResultNoAtoms);
        await capitalService.ReturnSettledAsync(10);
        await capitalService.ReturnSettledAsync(10);
        var returned = (await capitalService.GetAsync(seed.MarketId)).Capital!;
        Assert.NotNull(returned.ReturnedAt);
        Assert.Equal(beforeReturn.AvailableAtoms, returned.ReturnedAtoms);
        Assert.Equal(0, returned.AvailableAtoms);
        Assert.Equal(0, returned.ReservedRiskAtoms);
        Assert.Equal(Math.Max(0, returned.FundedAtoms - returned.ReturnedAtoms), returned.FinalLossAtoms);
        Assert.Equal(1, await db.LedgerJournals.CountAsync(x => x.IdempotencyKey.StartsWith($"mm-capital:return:{seed.MarketId}:")));
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mm_stop_waits_for_atomic_refresh_and_preserves_participant_orders(bool killSwitch)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var setup = database.CreateDbContext();
        Assert.True((await Maker(setup, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var participant = await new EfOrderCommandService(setup, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
            new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 100, 1, Guid.NewGuid()));
        var originalQuotes = await setup.Orders.AsNoTracking().Where(x => x.Source == OrderSource.MarketMaker).Select(x => x.Id).ToArrayAsync();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var refreshDb = database.CreateDbContext("mm-refresh");
        await using var stopDb = database.CreateDbContext("mm-stop");
        var first = true;
        var intercepted = new InterceptingMakerCommands(new EfOrderCommandService(refreshDb, new OrderMatchingEngine(), clock, MakerRuntime), async _ =>
        {
            if (!first) return;
            first = false;
            reached.TrySetResult();
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(20));
        });
        var refreshTask = Maker(refreshDb, clock, intercepted).RefreshMarketAsync(seed.MarketId);
        Task<MarketMakerRefreshResult?>? stopTask = null;
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            // Uncommitted cancellations and replacement orders are invisible to public snapshots.
            Assert.Equal(12, await setup.Orders.AsNoTracking().CountAsync(x => originalQuotes.Contains(x.Id) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
            async Task<MarketMakerRefreshResult?> StopAsync() => killSwitch
                ? await Maker(stopDb, clock).SetKillSwitchAsync(seed.MarketId, true, seed.AdminId)
                : await Maker(stopDb, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId) with { Enabled = false }, seed.AdminId);
            stopTask = StopAsync();
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-stop", "Lock", null));
            Assert.False(stopTask.IsCompleted);
        }
        finally { resume.TrySetResult(); }
        Assert.True((await refreshTask.WaitAsync(TimeSpan.FromSeconds(20))).Refreshed);
        var stop = await stopTask!.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(killSwitch, stop!.Halted);
        await using var verify = database.CreateDbContext();
        Assert.False(await verify.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        Assert.Equal(OrderStatus.Open, (await verify.Orders.SingleAsync(x => x.Id == participant.OrderId)).Status);
        Assert.All(await verify.Positions.ToListAsync(), position => Assert.Equal(0, position.ReservedQuantity));
        Assert.Equal(100, await verify.WalletAccounts.SumAsync(x => x.ReservedAtoms));
        var rejected = await Assert.ThrowsAsync<DomainException>(() =>
            new EfOrderCommandService(verify, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
                new PlaceOrderCommand(seed.AccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 4_900, 1, Guid.NewGuid())));
        Assert.Contains("disabled or stopped", rejected.Message);
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Failed_mm_replacement_rolls_back_new_orders_before_atomic_cleanup_and_keeps_error_visible()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        Assert.True((await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        var oldCount = await db.Orders.CountAsync();
        Guid? rolledBackOrder = null;
        var failing = new InterceptingMakerCommands(new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime), result =>
        {
            rolledBackOrder = result.OrderId;
            throw new DomainException("Injected failure after placing a quote.");
        });
        var result = await Maker(db, clock, failing).RefreshMarketAsync(seed.MarketId);
        Assert.True(result.Halted);
        Assert.NotNull(result.Error);
        Assert.Equal(oldCount, await db.Orders.CountAsync());
        Assert.False(await db.Orders.AnyAsync(x => x.Id == rolledBackOrder));
        Assert.All(await db.Orders.ToListAsync(), order => Assert.Equal(OrderStatus.Cancelled, order.Status));
        Assert.Equal(0, await db.WalletAccounts.SumAsync(x => x.ReservedAtoms));
        Assert.Equal(1_000_000, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.AccountId)).AvailableAtoms);
        Assert.True((await Maker(db, clock).RefreshMarketAsync(seed.MarketId)).Halted);
        var state = await db.MarketMakerStates.AsNoTracking().SingleAsync();
        Assert.Contains("Injected failure", state.LastError);
        Assert.Equal(1, state.ConsecutiveErrors);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_cycle_rotates_across_more_markets_than_the_batch_limit()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedMakerAsync(database, clock);
        var second = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        Assert.True((await maker.ConfigureMarketAsync(first.MarketId, MakerSettings(first.AccountId), first.AdminId)).Refreshed);
        Assert.True((await maker.ConfigureMarketAsync(second.MarketId, MakerSettings(second.AccountId), second.AdminId)).Refreshed);
        db.MarketMakerStates.Remove(await db.MarketMakerStates.SingleAsync(x => x.MarketId == first.MarketId));
        await db.SaveChangesAsync();
        clock.SetUtcNow(Now.AddSeconds(10));
        Assert.Equal(1, (await maker.RefreshConfiguredMarketsAsync(1)).Refreshed);
        Assert.Equal(2, await db.MarketMakerStates.CountAsync());
        clock.SetUtcNow(Now.AddSeconds(20));
        Assert.Equal(1, (await maker.RefreshConfiguredMarketsAsync(1)).Refreshed);
        Assert.All(await db.MarketMakerStates.AsNoTracking().ToListAsync(), state => Assert.True(state.LastRefreshAt >= Now.AddSeconds(10)));
    }

    [Fact]
    public async Task Mm_refresh_participant_place_and_safety_reconciliation_share_one_lock_order()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var setup = database.CreateDbContext();
        Assert.True((await Maker(setup, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        await using var refreshDb = database.CreateDbContext("mm-safety-refresh");
        await using var participantDb = database.CreateDbContext("mm-safety-participant");
        await using var safetyDb = database.CreateDbContext("mm-safety-reconcile");
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        var wrapper = new InterceptingMakerCommands(new EfOrderCommandService(refreshDb, new OrderMatchingEngine(), clock, MakerRuntime), async _ =>
        {
            if (!first) return;
            first = false; reached.TrySetResult();
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(20));
        });
        var refresh = Maker(refreshDb, clock, wrapper).RefreshMarketAsync(seed.MarketId);
        Task<PlaceOrderResult>? participant = null;
        Task<PlatformSafetyReconciliationResult>? reconcile = null;
        var safetyOrders = new EfOrderCommandService(safetyDb, new OrderMatchingEngine(), clock, MakerRuntime);
        var safety = new EfPlatformSafetyService(safetyDb,
            new EfMarketSettlementService(safetyDb, safetyOrders, clock, NullLogger<EfMarketSettlementService>.Instance), clock);
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            participant = new EfOrderCommandService(participantDb, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(
                new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 100, 1, Guid.NewGuid()));
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-safety-participant", "Lock", null));
            reconcile = safety.ReconcileAndStopAsync();
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-safety-reconcile", "Lock", null));
        }
        finally { resume.TrySetResult(); }
        await Task.WhenAll(refresh, participant!, reconcile!).WaitAsync(TimeSpan.FromSeconds(20));
        var refreshed = await refresh;
        Assert.True(refreshed.Refreshed, refreshed.Error);
        Assert.False((await safety.GetAsync()).IsStopped);
    }

    private static MarketMakerConfiguration MakerSettings(Guid accountId) =>
        new(accountId, true, MaxCashBudgetAtoms: 400_000, MaxInventoryPerOutcome: 100, Reason: "Start approved fixture");

    private static EfMarketMakerService Maker(PredictionMarketDbContext db, TimeProvider clock, IOrderCommandService? commands = null) =>
        new(db, commands ?? new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime),
            MakerRuntime, clock, NullLogger<EfMarketMakerService>.Instance,
            new EfMarketMakerCapitalService(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime), MakerRuntime, clock));

    private static async Task<MakerMarket> SeedMakerAsync(RaceDatabase database, MutableTimeProvider clock, bool approveCapital = true, bool legacySchema = false, int outcomeCount = 2, bool automaticFootball = false)
    {
        await using var db = database.CreateDbContext(legacySchema: legacySchema);
        var category = Category.Create($"mm-{Guid.NewGuid():N}", "MM test");
        var predictionEvent = PredictionEvent.Create(category.Id, $"mm-{Guid.NewGuid():N}", "MM event", null, Now);
        var market = Market.Create(predictionEvent.Id, $"mm-{Guid.NewGuid():N}", "MM test market", "Immutable MM test rules",
            automaticFootball ? MarketTemplate.FootballMatch : outcomeCount == 2 ? MarketTemplate.ManualBinary : MarketTemplate.MutuallyExclusive, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        if (automaticFootball)
        {
            var fixture = PredictionMarket.Domain.Automation.FootballMatch.Create("oddsapi", Guid.NewGuid().ToString("N"),
                "soccer_test", "Test League", "Home", "Away", Now.AddHours(1), Now);
            fixture.AttachMarketGroup(predictionEvent.Id, FootballProbabilitySource.ConsensusOdds, Now);
            market.ConfigureFootballMatch("oddsapi", fixture.ExternalEventId, Now.AddHours(3));
            db.FootballMatches.Add(fixture);
            db.FootballMatchMarkets.Add(PredictionMarket.Domain.Automation.FootballMatchMarket.Create(fixture.Id, market.Id, FootballMatchWinner.Home, Now));
        }
        var probability = 10_000 / outcomeCount;
        var yes = market.AddOutcome("yes", "Yes", probability + 10_000 % outcomeCount, 0);
        var no = market.AddOutcome("no", "No", probability, 1);
        for (var index = 2; index < outcomeCount; index++) market.AddOutcome($"other-{index}", $"Other {index}", probability, index);
        var mm = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM risk fixture", Now);
        mm.Credit(500_000, Now);
        var treasury = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Kind == WalletAccountKind.Treasury)
            ?? WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", Now);
        if (db.Entry(treasury).State == EntityState.Detached) db.WalletAccounts.Add(treasury);
        treasury.Credit(1_500_000, Now);
        var user = User.RegisterExternal($"mm-user-{Guid.NewGuid():N}@example.test", "Participant", Now);
        var participant = WalletAccount.CreateUser(user.Id, Now);
        participant.Credit(100_000, Now);
        // A pre-tenancy schema stored administrators as client rows; the upgrade adopts them with the same IDs.
        object admin = legacySchema
            ? User.RegisterExternal($"mm-admin-{Guid.NewGuid():N}@example.test", "Admin", Now)
            : TestAdmins.Platform($"mm-admin-{Guid.NewGuid():N}@example.test", "Admin", Now, superAdmin: true);
        object approver = legacySchema
            ? User.RegisterExternal($"mm-approver-{Guid.NewGuid():N}@example.test", "Approver", Now)
            : TestAdmins.Platform($"mm-approver-{Guid.NewGuid():N}@example.test", "Approver", Now, superAdmin: true);
        var adminId = admin is User legacyAdmin ? legacyAdmin.Id : ((PredictionMarket.Domain.Administration.AdminAccount)admin).Id;
        var approverId = approver is User legacyApprover ? legacyApprover.Id : ((PredictionMarket.Domain.Administration.AdminAccount)approver).Id;
        db.AddRange(category, predictionEvent, market, mm, user, participant, admin,
            approver, MarketMakerConfig.Create(market.Id, mm.Id, Now));
        if (!legacySchema) await TradingFeeTestModel.UseZeroFeesAsync(db, Now);
        await db.SaveChangesAsync();
        if (legacySchema) await TenancyTestModel.PromoteLegacyAdminsAsync(db, adminId, approverId);
        if (!legacySchema) await EnableCentralMmFixtureAsync(db, category.Id, adminId, clock.GetUtcNow());
        var provisioning = new EfMarketProvisioningService(db, MakerRuntime, clock);
        Assert.Equal(50, (await provisioning.OpenAsync(market.Id)).CompleteSets);
        Assert.True((await provisioning.OpenAsync(market.Id)).AlreadyApplied);
        if (!approveCapital) return new MakerMarket(market.Id, yes.Id, no.Id, mm.Id, participant.Id, adminId, approverId);
        var capitalService = new EfMarketMakerCapitalService(db,
            new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime), MakerRuntime, clock);
        var proposal = await capitalService.ProposeAsync(market.Id, adminId,
            new MarketMakerCapitalRequest(Guid.NewGuid(), 1_500_000, 600_000, 50, 200, 3, 100, 10, 400_000, 100, "Fund isolated MM fixture",
                new MarketMakerFairValue("Independent test evidence", clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(15),
                    market.Outcomes.ToDictionary(x => x.Id, x => x.InitialProbabilityBps))));
        await capitalService.ConfirmAsync(market.Id, proposal.Id, approverId);
        var accountId = (await capitalService.GetAsync(market.Id)).Capital!.AccountId;
        return new MakerMarket(market.Id, yes.Id, no.Id, accountId, participant.Id, adminId, approverId);
    }

    private static MarketMakerFairValue FixtureFairValue(Guid yesId, Guid noId, DateTimeOffset at) =>
        new("Independent test evidence", at, at.AddMinutes(15), new Dictionary<Guid, int> { [yesId] = 5000, [noId] = 5000 });

    private static async Task EnableCentralMmFixtureAsync(PredictionMarketDbContext db, Guid categoryId, Guid actorId, DateTimeOffset now)
    {
        var settings = await db.SystemTradingSettings.SingleAsync();
        if (settings.RiskProfileId is null)
        {
            var profile = RiskProfile.Create(null, 1, actorId, now, 100_000_000, 10_000_000, 10_000_000,
                100_000_000, 100_000_000, 1_000_000, 10_000_000, 10_000_000);
            db.RiskProfiles.Add(profile);
            settings.Update(SystemTradingSettings.ExchangeWithMm, profile.Id, 3, 10, now);
        }
        var categoryProfile = RiskProfile.Create(categoryId, 1, actorId, now, null, null, null, null, null, null, null, null);
        db.RiskProfiles.Add(categoryProfile);
        db.MarketMakingCategorySettings.Add(MarketMakingCategorySettings.Create(categoryId, true, categoryProfile.Id, now));
        await db.SaveChangesAsync();
    }

    private sealed record MakerMarket(Guid MarketId, Guid YesId, Guid NoId, Guid AccountId, Guid ParticipantAccountId, Guid AdminId, Guid ApproverId);

    private sealed class InterceptingMakerCommands(IOrderCommandService inner, Func<PlaceOrderResult, Task> afterPlace) : IOrderCommandService
    {
        public async Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default)
        {
            var result = await inner.PlaceAsync(command, cancellationToken);
            await afterPlace(result);
            return result;
        }
        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            inner.CancelAsync(accountId, orderId, cancellationToken);
        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            inner.ExpireAsync(accountId, orderId, cancellationToken);
    }
}
