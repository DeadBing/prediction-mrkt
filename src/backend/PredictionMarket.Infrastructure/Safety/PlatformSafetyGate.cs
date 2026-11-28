using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure.Safety;

public static class PlatformSafetyGate
{
    private const string LockName = "prediction-market:platform-safety:v1";
    internal const string SharedLockSql = "SELECT pg_advisory_xact_lock_shared(hashtextextended(@lock_name, 0))";
    internal const string ExclusiveLockSql = "SELECT pg_advisory_xact_lock(hashtextextended(@lock_name, 0))";

    internal static Task AcquireSharedAsync(PredictionMarketDbContext db, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql() ? AcquireAsync(db, SharedLockSql, cancellationToken) : Task.CompletedTask;

    public static async Task AcquireSharedAndEnsureOperationalAsync(
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        await AcquireSharedAsync(db, cancellationToken);
        await EnsureOperationalAsync(db, cancellationToken);
    }

    internal static async Task EnsureOperationalAsync(PredictionMarketDbContext db, CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(db, cancellationToken);
        if (state is null && db.Database.IsNpgsql())
            throw new DomainException("Platform safety state is unavailable; financial mutations are stopped.");
        if (state?.IsStopped == true)
            throw new DomainException($"Platform safe-stop is active: {state.StopReason ?? "reconciliation drift"}");
    }

    public static async Task<bool> CanProvisionAsync(PredictionMarketDbContext db, CancellationToken cancellationToken)
    {
        await AcquireSharedAsync(db, cancellationToken);
        var state = await ReadStateAsync(db, cancellationToken);
        return state is null ? !db.Database.IsNpgsql() : !state.IsStopped;
    }

    private static Task<PlatformSafetyState?> ReadStateAsync(PredictionMarketDbContext db, CancellationToken cancellationToken) =>
        db.PlatformSafetyStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, cancellationToken);

    internal static Task AcquireExclusiveAsync(
        PredictionMarketDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.IsNpgsql() ? AcquireAsync(db, ExclusiveLockSql, cancellationToken) : Task.CompletedTask;

    // Waiting for the gate as the first SELECT inside REPEATABLE READ would freeze an old snapshot.
    // Hold the same lock across BEGIN, then transfer ownership to the transaction on this connection.
    internal static async Task<IDbContextTransaction?> BeginExclusiveSnapshotAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null;
        if (!db.Database.IsNpgsql()) return await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.OpenConnectionAsync(ct);
        IDbContextTransaction? transaction = null;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock(hashtextextended({LockName}, 0))", ct);
            try
            {
                transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await AcquireExclusiveAsync(db, ct);
            }
            finally
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({LockName}, 0))", CancellationToken.None);
            }
            return transaction;
        }
        catch
        {
            if (transaction is not null) await transaction.DisposeAsync();
            throw;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    internal static Task<PlatformSafetyState?> LockStateAsync(
        PredictionMarketDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.PlatformSafetyStates.FromSqlInterpolated(
                    $"SELECT * FROM platform_safety_state WHERE \"Id\" = {PlatformSafetyState.SingletonId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.PlatformSafetyStates.SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, cancellationToken);

    internal static PlatformSafetyStatus ToStatus(PlatformSafetyState state) => new(
        state.IsStopped,
        true,
        state.StopReason,
        state.TriggerMarketId,
        state.StoppedAt,
        state.RecoveredByUserId,
        state.RecoveryReason,
        state.RecoveredAt,
        state.UpdatedAt);

    private static async Task AcquireAsync(
        PredictionMarketDbContext db,
        string sql,
        CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
            ?? throw new InvalidOperationException("A PostgreSQL transaction is required before taking the platform safety lock.");
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("lock_name", LockName);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

internal sealed class EfPlatformSafetyService(
    PredictionMarketDbContext db,
    IMarketSettlementService settlements,
    TimeProvider clock) : IPlatformSafetyService
{
    public async Task<PlatformSafetyStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        var state = await db.PlatformSafetyStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, cancellationToken);
        if (state is not null) return PlatformSafetyGate.ToStatus(state);
        return new PlatformSafetyStatus(
            db.Database.IsNpgsql(),
            false,
            db.Database.IsNpgsql() ? "Platform safety state is missing; financial mutations fail closed." : null,
            null, null, null, null, null, null);
    }

    public async Task<PlatformSafetyReconciliationResult> ReconcileAndStopAsync(
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await PlatformSafetyGate.BeginExclusiveSnapshotAsync(db, cancellationToken);
        var state = await PlatformSafetyGate.LockStateAsync(db, cancellationToken)
            ?? throw new DomainException("Platform safety state is unavailable; financial mutations remain stopped.");
        if (state.IsStopped)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new PlatformSafetyReconciliationResult(0, false, [], PlatformSafetyGate.ToStatus(state));
        }

        var results = await ReconcilePublishedMarketsAsync(cancellationToken);
        var invalid = results.Where(x => !x.Result.IsValid).ToArray();
        var activated = false;
        if (invalid.Length > 0)
        {
            var first = invalid[0];
            var errors = invalid.SelectMany(x => x.Result.Errors.Select(error => $"{x.MarketId}: {error}")).ToArray();
            var now = clock.GetUtcNow();
            activated = state.StopForReconciliationDrift(first.MarketId, errors, now);
            if (activated)
                db.OutboxMessages.Add(OutboxMessage.CreateSystem("system.platform-safe-stop", JsonSerializer.Serialize(new
                {
                    state.TriggerMarketId,
                    state.StopReason,
                    invalidMarketIds = invalid.Select(x => x.MarketId).ToArray(),
                    detectedAt = now
                }), now));
            await db.SaveChangesAsync(cancellationToken);
        }

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new PlatformSafetyReconciliationResult(
            results.Count,
            activated,
            invalid.Select(x => x.MarketId).ToArray(),
            PlatformSafetyGate.ToStatus(state));
    }

    public async Task<PlatformSafetyStatus> RecoverAsync(
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await PlatformSafetyGate.BeginExclusiveSnapshotAsync(db, cancellationToken);
        var state = await PlatformSafetyGate.LockStateAsync(db, cancellationToken)
            ?? throw new DomainException("Platform safety state is unavailable; recovery is not allowed.");
        var results = await ReconcilePublishedMarketsAsync(cancellationToken);
        var invalid = results.Where(x => !x.Result.IsValid).ToArray();
        if (invalid.Length > 0)
            throw new DomainException($"Platform recovery is blocked because market {invalid[0].MarketId} still has reconciliation drift: {string.Join("; ", invalid[0].Result.Errors)}");
        var now = clock.GetUtcNow();
        await EfDisputeWorkflowService.ReserveDeferredBondsAsync(db, now, cancellationToken);
        state.Recover(actorUserId, reason, now);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.platform-safety-recovery", JsonSerializer.Serialize(new
        {
            actorId = actorUserId,
            entityType = "platform-safety",
            entityId = PlatformSafetyState.SingletonId,
            action = "recover",
            reason = state.RecoveryReason,
            before = "stopped",
            after = "operational",
            timestamp = now
        }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return PlatformSafetyGate.ToStatus(state);
    }

    private async Task<List<(Guid MarketId, SettlementReconciliationResult Result)>> ReconcilePublishedMarketsAsync(
        CancellationToken cancellationToken)
    {
        // Closing is intentionally retryable while its cancellation loop drains active orders. All stable
        // published states are reconciled from one repeatable-read snapshot under the exclusive platform gate.
        var marketIds = await db.Markets.AsNoTracking()
            .Where(x => x.Status != MarketStatus.Draft && x.Status != MarketStatus.Closing)
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var results = new List<(Guid, SettlementReconciliationResult)>(marketIds.Count);
        if (settlements is ISettlementReconciliationBatch batch)
        {
            foreach (var result in await batch.ReconcileBatchAsync(marketIds, cancellationToken))
                results.Add((result.MarketId, result));
            return results;
        }
        foreach (var marketId in marketIds)
            results.Add((marketId, await settlements.ReconcileAsync(marketId, cancellationToken)));
        return results;
    }
}
