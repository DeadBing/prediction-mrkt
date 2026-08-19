using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class PlatformSafetyGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Active_persisted_gate_rejects_financial_mutation()
    {
        await using var db = CreateDb();
        var state = PlatformSafetyState.CreateOperational(Now);
        state.StopForReconciliationDrift(Guid.NewGuid(), ["Collateral differs."], Now);
        db.PlatformSafetyStates.Add(state);
        await db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() =>
            PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, CancellationToken.None));

        Assert.Contains("safe-stop", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Active_gate_blocks_order_placement_before_reservation_or_order_creation()
    {
        await using var db = CreateDb();
        var market = Market.Create(Guid.NewGuid(), $"stop-place-{Guid.NewGuid():N}", "Stop place", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var outcome = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now);
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now);
        wallet.Credit(10_000, Now);
        var state = PlatformSafetyState.CreateOperational(Now);
        state.StopForReconciliationDrift(market.Id, ["Collateral differs."], Now);
        db.AddRange(market, wallet, state);
        await db.SaveChangesAsync();
        var service = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(Now),
            new ConfigurationBuilder().Build());

        var exception = await Assert.ThrowsAsync<DomainException>(() => service.PlaceAsync(new PlaceOrderCommand(
            wallet.Id, market.Id, outcome.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 5_000, 1, Guid.NewGuid())));

        Assert.Contains("safe-stop", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await db.Orders.ToListAsync());
        Assert.Equal(10_000, (await db.WalletAccounts.SingleAsync(x => x.Id == wallet.Id)).AvailableAtoms);
    }

    [Fact]
    public async Task Active_gate_replays_an_identical_existing_order_without_new_exposure()
    {
        await using var db = CreateDb();
        var market = Market.Create(Guid.NewGuid(), $"stop-replay-{Guid.NewGuid():N}", "Stop replay", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var outcome = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now);
        var user = User.Register("replay@premarex.test", "Replay", Now);
        var wallet = WalletAccount.CreateUser(user.Id, Now);
        wallet.Credit(10_000, Now);
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Replay collateral", Now);
        var state = PlatformSafetyState.CreateOperational(Now);
        db.AddRange(market, user, wallet, collateralWallet, MarketCollateral.Create(market.Id, collateralWallet.Id), state);
        await db.SaveChangesAsync();
        var service = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(Now),
            new ConfigurationBuilder().Build());
        var clientOrderId = Guid.NewGuid();
        var command = new PlaceOrderCommand(wallet.Id, market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 1, clientOrderId);
        var first = await service.PlaceAsync(command);
        db.ChangeTracker.Clear();
        var stopped = await db.PlatformSafetyStates.SingleAsync();
        stopped.StopForReconciliationDrift(market.Id, ["Collateral differs."], Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var replay = await service.PlaceAsync(command);

        Assert.Equal(first.OrderId, replay.OrderId);
        Assert.Equal(first.Status, replay.Status);
        Assert.Equal(1, await db.Orders.CountAsync());
        Assert.True((await db.PlatformSafetyStates.AsNoTracking().SingleAsync()).IsStopped);
    }

    [Fact]
    public async Task Active_gate_keeps_user_cancellation_available_to_release_risk()
    {
        await using var db = CreateDb();
        var market = Market.Create(Guid.NewGuid(), $"cancel-{Guid.NewGuid():N}", "Cancel market", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var outcome = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now);
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now);
        wallet.Credit(10_000, Now);
        wallet.Reserve(4_000, Now);
        var order = Order.Create(wallet.Id, market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1, Guid.NewGuid(), 1, Now);
        var state = PlatformSafetyState.CreateOperational(Now);
        state.StopForReconciliationDrift(market.Id, ["Collateral differs."], Now);
        db.AddRange(market, wallet, order, state);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(Now),
            new ConfigurationBuilder().Build());

        var result = await service.CancelAsync(wallet.Id, order.Id);

        Assert.NotNull(result);
        Assert.Equal(OrderStatus.Cancelled, result.Status);
        Assert.Equal(4_000, result.ReleasedAtoms);
        var persistedWallet = await db.WalletAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(10_000, persistedWallet.AvailableAtoms);
        Assert.Equal(0, persistedWallet.ReservedAtoms);
        Assert.True((await db.PlatformSafetyStates.AsNoTracking().SingleAsync()).IsStopped);
    }

    [Fact]
    public async Task Active_gate_blocks_settlement_before_payout_mutation()
    {
        await using var db = CreateDb();
        var market = AddResolvingMarket(db);
        var state = PlatformSafetyState.CreateOperational(Now);
        state.StopForReconciliationDrift(market.Id, ["Collateral differs."], Now);
        db.PlatformSafetyStates.Add(state);
        await db.SaveChangesAsync();
        var service = new EfMarketSettlementService(db, new EmptyOrderCommandService(), new FixedTimeProvider(Now),
            NullLogger<EfMarketSettlementService>.Instance);

        var exception = await Assert.ThrowsAsync<DomainException>(() => service.SettleAsync(market.Id));

        Assert.Contains("safe-stop", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(MarketStatus.Resolving, market.Status);
        Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    [Fact]
    public async Task Invalid_periodic_reconciliation_persists_safe_stop_and_incident()
    {
        await using var db = CreateDb();
        var market = AddScheduledMarket(db);
        db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(Now));
        await db.SaveChangesAsync();
        var settlement = new StubSettlementService(new SettlementReconciliationResult(
            market.Id, false, 2, 10_000, 20_000, ["Locked collateral differs."]));
        var service = new EfPlatformSafetyService(db, settlement, new FixedTimeProvider(Now));

        var result = await service.ReconcileAndStopAsync();

        Assert.True(result.SafeStopActivated);
        Assert.Equal([market.Id], result.InvalidMarketIds);
        Assert.True((await db.PlatformSafetyStates.AsNoTracking().SingleAsync()).IsStopped);
        Assert.Equal("system.platform-safe-stop", (await db.OutboxMessages.AsNoTracking().SingleAsync()).Type);
    }

    [Fact]
    public async Task Legitimate_open_orders_do_not_trigger_reconciliation_safe_stop()
    {
        await using var db = CreateDb();
        var market = Market.Create(Guid.NewGuid(), $"open-{Guid.NewGuid():N}", "Open market", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now);
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Collateral", Now);
        db.AddRange(
            market,
            collateralWallet,
            MarketCollateral.Create(market.Id, collateralWallet.Id),
            Order.Create(Guid.NewGuid(), market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
                OrderSource.Limit, 5_000, 1, Guid.NewGuid(), 1, Now),
            PlatformSafetyState.CreateOperational(Now));
        await db.SaveChangesAsync();
        var settlements = new EfMarketSettlementService(db, new EmptyOrderCommandService(), new FixedTimeProvider(Now),
            NullLogger<EfMarketSettlementService>.Instance);
        var service = new EfPlatformSafetyService(db, settlements, new FixedTimeProvider(Now));

        var result = await service.ReconcileAndStopAsync();

        Assert.False(result.SafeStopActivated);
        Assert.Empty(result.InvalidMarketIds);
        Assert.False(result.Status.IsStopped);
    }

    [Fact]
    public async Task Recovery_rechecks_markets_and_writes_accountable_system_audit()
    {
        await using var db = CreateDb();
        var state = PlatformSafetyState.CreateOperational(Now);
        state.StopForReconciliationDrift(Guid.NewGuid(), ["Transient drift."], Now);
        db.PlatformSafetyStates.Add(state);
        await db.SaveChangesAsync();
        var actorId = Guid.NewGuid();
        var service = new EfPlatformSafetyService(db, new EmptySettlementService(), new FixedTimeProvider(Now.AddMinutes(5)));

        var result = await service.RecoverAsync(actorId, "Verified ledger and collateral projections");

        Assert.False(result.IsStopped);
        Assert.True(result.IsPersisted);
        Assert.Equal(actorId, result.RecoveredByUserId);
        var audit = await db.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal("admin.platform-safety-recovery", audit.Type);
        Assert.Contains(actorId.ToString(), audit.PayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Verified ledger", audit.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public void PostgreSql_gate_uses_compatible_shared_and_exclusive_transaction_locks()
    {
        Assert.Contains("pg_advisory_xact_lock_shared", PlatformSafetyGate.SharedLockSql, StringComparison.Ordinal);
        Assert.Contains("pg_advisory_xact_lock(", PlatformSafetyGate.ExclusiveLockSql, StringComparison.Ordinal);
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"platform-safety-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static Market AddScheduledMarket(PredictionMarketDbContext db)
    {
        var market = Market.Create(Guid.NewGuid(), $"safety-{Guid.NewGuid():N}", "Safety market", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(1), Now.AddHours(2), Now.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Schedule(Now);
        db.Markets.Add(market);
        return market;
    }

    private static Market AddResolvingMarket(PredictionMarketDbContext db)
    {
        var market = Market.Create(Guid.NewGuid(), $"settlement-{Guid.NewGuid():N}", "Settlement market", "Public rules",
            MarketTemplate.ManualBinary, Now.AddHours(-3), Now.AddHours(-2), Now.AddHours(-4));
        var winner = market.AddOutcome("yes", "Yes", 5_000, 0);
        var loser = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now.AddHours(-3));
        market.BeginClosing(Now.AddHours(-2));
        market.CompleteClosing(Now.AddHours(-2));
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, winner.Id, Guid.NewGuid(),
            "{\"source\":\"official\"}", null, Now.AddMinutes(-10));
        resolution.AddPayout(winner.Id, MarketConstants.PayoutAtoms);
        resolution.AddPayout(loser.Id, 0);
        resolution.Confirm(Now.AddMinutes(-6));
        market.BeginResolving(Now.AddMinutes(-6));
        db.AddRange(market, resolution);
        return market;
    }

    private sealed class EmptySettlementService : IMarketSettlementService
    {
        public Task<SettlementExecutionResult> SettleAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SettlementBatchResult> ProcessPendingAsync(int maxMarkets, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SettlementReconciliationResult> ReconcileAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No published markets should be reconciled in this test.");
    }

    private sealed class StubSettlementService(SettlementReconciliationResult result) : IMarketSettlementService
    {
        public Task<SettlementExecutionResult> SettleAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SettlementBatchResult> ProcessPendingAsync(int maxMarkets, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SettlementReconciliationResult> ReconcileAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result with { MarketId = marketId });
    }

    private sealed class EmptyOrderCommandService : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<CancelOrderResult?>(null);
        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<CancelOrderResult?>(null);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
