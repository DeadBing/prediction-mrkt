using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Settlement;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Downgrade_guard_preserves_recorded_safety_history_on_a_database_that_never_applied_the_audit_schema()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync("20260812123143_ResolutionSafetyWorkflow");
        var state = await db.PlatformSafetyStates.SingleAsync();
        state.StopForReconciliationDrift(Guid.NewGuid(), ["Fixture drift"], Now);
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.MigrateAsync("20260811172706_GoogleExternalLogin"));
        Assert.Contains("safety history exists", error.MessageText);
        Assert.True((await db.PlatformSafetyStates.AsNoTracking().SingleAsync()).IsStopped);
    }

    [Fact]
    public async Task Safety_reconciliation_takes_its_repeatable_snapshot_after_an_existing_financial_writer_commits()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        await using var writer = database.CreateDbContext();
        await using var reader = database.CreateDbContext();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await reader.Database.OpenConnectionAsync(ct);
        var readerPid = ((Npgsql.NpgsqlConnection)reader.Database.GetDbConnection()).ProcessID;
        await using var mutation = await writer.Database.BeginTransactionAsync(ct);
        await PlatformSafetyGate.AcquireSharedAsync(writer, ct);
        var state = await writer.PlatformSafetyStates.SingleAsync(ct);
        state.StopForReconciliationDrift(Guid.NewGuid(), ["audit fixture"], Now);
        await writer.SaveChangesAsync(ct);
        var pending = PlatformSafetyGate.BeginExclusiveSnapshotAsync(reader, ct);
        while (!await writer.Database.SqlQuery<bool>($"SELECT pg_backend_pid() = ANY(pg_blocking_pids({readerPid})) AS \"Value\"").SingleAsync(ct))
            await Task.Delay(10, ct);
        await mutation.CommitAsync(ct);
        await using var snapshot = await pending;
        Assert.True((await reader.PlatformSafetyStates.AsNoTracking().SingleAsync(ct)).IsStopped);
        await snapshot!.CommitAsync(ct);
    }

    [Fact]
    public async Task Reconciliation_reads_are_bounded_for_32_markets_and_preserve_missing_id_behavior()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var ids = new List<Guid>();
        for (var i = 0; i < 32; i++) ids.Add((await database.SeedMarketAsync()).MarketId);
        var commands = new ReconciliationCommands();
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql(database.ConnectionString).AddInterceptors(commands).Options);
        var settlements = ReconciliationService(db);

        var results = await settlements.ReconcileBatchAsync(ids.Concat([ids[0]]).ToArray());

        Assert.Equal(ids, results.Select(x => x.MarketId));
        Assert.All(results, x => { Assert.True(x.IsValid); Assert.Empty(x.Errors); Assert.Equal(0, x.ExpectedCollateralAtoms); });
        Assert.Equal(6, commands.Reads);
        commands.Reads = 0;
        var safety = await new EfPlatformSafetyService(db, settlements, new FixedTimeProvider(Now)).ReconcileAndStopAsync();
        Assert.Equal(32, safety.MarketsChecked);
        Assert.False(safety.Status.IsStopped);
        Assert.Equal(8, commands.Reads); // safety row + published IDs + six batch projections
        var error = await Assert.ThrowsAsync<DomainException>(() => settlements.ReconcileAsync(Guid.NewGuid()));
        Assert.Equal("Market was not found.", error.Message);
        Assert.Empty(await settlements.ReconcileBatchAsync([]));
    }

    [Fact]
    public async Task Reconciliation_detects_all_existing_invariants_across_mixed_postgres_states()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var expected = new Dictionary<Guid, string[]>();
        var excluded = new HashSet<Guid>();
        // Deliberately inject legacy/corrupt data only in this disposable database so the
        // application diagnostic remains covered even though current PostgreSQL rejects it.
        await using (var corruptionDb = database.CreateDbContext())
            await corruptionDb.Database.ExecuteSqlRawAsync("ALTER TABLE market_collateral DROP CONSTRAINT ck_collateral_full_sets");
        foreach (var variant in new[] { "healthy", "collateral", "wallet", "wallet-hold", "supply", "resolving", "settling", "settled", "cancelled", "missing", "draft", "closing", "suspended", "closed" })
        {
            var seed = await database.SeedMarketAsync();
            await using var setup = database.CreateDbContext();
            var market = await setup.Markets.SingleAsync(x => x.Id == seed.MarketId);
            var collateral = await setup.MarketCollaterals.SingleAsync(x => x.MarketId == seed.MarketId);
            var wallet = await setup.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
            collateral.Split(2);
            wallet.Credit(20_000, Now);
            // Split supply over two owners to verify SUM, rather than one row per outcome.
            foreach (var accountId in new[] { seed.FirstWalletId, seed.SecondWalletId })
                foreach (var outcomeId in new[] { seed.YesOutcomeId, seed.NoOutcomeId })
                {
                    if (variant == "supply" && outcomeId == seed.YesOutcomeId) continue;
                    var position = Position.Create(accountId, outcomeId);
                    position.Mint(1);
                    if (accountId == seed.FirstWalletId && outcomeId == seed.YesOutcomeId &&
                        variant is "resolving" or "settling" or "settled" or "cancelled" or "suspended" or "closed") position.Reserve(1);
                    setup.Positions.Add(position);
                }
            var errors = new List<string>();
            var status = variant switch
            {
                "resolving" => MarketStatus.Resolving, "settling" => MarketStatus.Settling,
                "settled" => MarketStatus.Settled, "cancelled" => MarketStatus.Cancelled,
                "draft" => MarketStatus.Draft, "closing" => MarketStatus.Closing,
                "suspended" => MarketStatus.Suspended, "closed" => MarketStatus.Closed,
                _ => MarketStatus.Open
            };
            setup.Entry(market).Property(x => x.Status).CurrentValue = status;
            if (variant == "collateral")
            {
                setup.Entry(collateral).Property(x => x.LockedAtoms).CurrentValue = 19_000;
                errors.Add("Locked collateral differs from outstanding complete sets.");
                errors.Add("Collateral wallet projection is inconsistent.");
            }
            if (variant == "wallet") { wallet.Debit(1, Now); errors.Add("Collateral wallet projection is inconsistent."); }
            if (variant == "wallet-hold") { wallet.Reserve(1, Now); errors.Add("Collateral wallet projection is inconsistent."); }
            if (variant == "supply") errors.Add($"Outcome {seed.YesOutcomeId} supply differs from outstanding sets.");
            if (variant is "closed" or "resolving" or "settling" or "settled" or "cancelled")
                errors.Add($"Outcome {seed.YesOutcomeId} retains settlement-blocking holds.");
            if (variant is "healthy" or "resolving" or "settling" or "settled" or "cancelled" or "suspended" or "closed")
            {
                var order = Order.Create(seed.FirstWalletId, seed.MarketId, seed.NoOutcomeId, OrderSide.Buy,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 100, 2, Guid.NewGuid(), 1, Now);
                if (variant == "settling") order.ApplyFill(1, Now);
                setup.Orders.Add(order);
                if (status is not (MarketStatus.Open or MarketStatus.Suspended)) errors.Add("Open orders remain in a non-tradeable market.");
            }
            if (variant is "settled" or "cancelled") errors.Add("Terminal market still has collateral or outstanding sets.");
            if (variant is "missing" or "draft" or "closing")
            {
                setup.MarketCollaterals.Remove(collateral);
                errors = ["Collateral record is missing."];
            }
            if (variant is "draft" or "closing") excluded.Add(seed.MarketId);
            expected.Add(seed.MarketId, errors.ToArray());
            await setup.SaveChangesAsync();
        }
        await using var db = database.CreateDbContext();
        var settlements = ReconciliationService(db);
        var results = await settlements.ReconcileBatchAsync(expected.Keys.ToArray());
        foreach (var result in results)
        {
            Assert.Equal(expected[result.MarketId].Order(), result.Errors.Order());
            Assert.Equal(expected[result.MarketId].Length == 0, result.IsValid);
            var single = await settlements.ReconcileAsync(result.MarketId);
            Assert.Equal(result.Errors.Order(), single.Errors.Order());
            Assert.Equal(result.OutstandingSets * 10_000, result.ExpectedCollateralAtoms);
        }
        var safetyService = new EfPlatformSafetyService(db, settlements, new FixedTimeProvider(Now));
        var safety = await safetyService.ReconcileAndStopAsync();
        Assert.True(safety.SafeStopActivated);
        Assert.Equal(expected.Count - excluded.Count, safety.MarketsChecked);
        Assert.Equal(expected.Where(x => x.Value.Length > 0 && !excluded.Contains(x.Key)).Select(x => x.Key).Order(), safety.InvalidMarketIds.Order());
        var stoppedAgain = await safetyService.ReconcileAndStopAsync();
        Assert.False(stoppedAgain.SafeStopActivated);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(x => x.Type == "system.platform-safe-stop"));
        await Assert.ThrowsAsync<DomainException>(() => safetyService.RecoverAsync(Guid.NewGuid(), "Recheck detected drift"));
        Assert.True((await safetyService.GetAsync()).IsStopped);
    }

    [Fact]
    public async Task Batched_reconciliation_holds_exclusive_safety_gate_until_commit()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new ReconciliationCommands(async command =>
        {
            if (!command.CommandText.Contains("FROM market_collateral", StringComparison.Ordinal)) return;
            reached.TrySetResult();
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(20));
        });
        await using var safetyDb = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql(database.ConnectionString).AddInterceptors(commands).Options);
        await using var participantDb = database.CreateDbContext("reconciliation-batch-exposure");
        var reconcile = new EfPlatformSafetyService(safetyDb, ReconciliationService(safetyDb), new FixedTimeProvider(Now)).ReconcileAndStopAsync();
        Task? place = null;
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
            place = Service(participantDb).PlaceAsync(new(seed.FirstWalletId, seed.MarketId, seed.YesOutcomeId,
                OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 100, 1, Guid.NewGuid()));
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "reconciliation-batch-exposure", "Lock", null));
        }
        finally { resume.TrySetResult(); }
        await Task.WhenAll(reconcile, place!).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False((await reconcile).Status.IsStopped);
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.Orders.Where(x => x.MarketId == seed.MarketId).ToListAsync());
        Assert.True((await ReconciliationService(verify).ReconcileAsync(seed.MarketId)).IsValid);
        await AssertBalancedJournalsAsync(verify);
    }

    private static EfMarketSettlementService ReconciliationService(PredictionMarketDbContext db) =>
        new(db, Service(db), new FixedTimeProvider(Now), NullLogger<EfMarketSettlementService>.Instance);

    private sealed class ReconciliationCommands(Func<DbCommand, Task>? beforeRead = null) : DbCommandInterceptor
    {
        public int Reads { get; set; }
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Reads++;
            if (beforeRead is not null) await beforeRead(command);
            return result;
        }
    }
}
