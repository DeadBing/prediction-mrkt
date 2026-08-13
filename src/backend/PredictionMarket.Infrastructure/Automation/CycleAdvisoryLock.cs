using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Session-scoped PostgreSQL advisory lock that keeps one automation cycle single-writer across workers.
/// Each cycle owns its own lock name, so a new pipeline never contends with an existing one.
/// </summary>
internal static class CycleAdvisoryLock
{
    public static async Task<bool> TryAcquireAsync(PredictionMarketDbContext db, string lockName, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return true;
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.CommandText = "SELECT pg_try_advisory_lock(hashtextextended(@lock_name, 0))";
        command.Parameters.AddWithValue("lock_name", lockName);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    public static async Task ReleaseAsync(PredictionMarketDbContext db, string lockName)
    {
        if (!db.Database.IsNpgsql()) return;
        try
        {
            await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
            command.CommandText = "SELECT pg_advisory_unlock(hashtextextended(@lock_name, 0))";
            command.Parameters.AddWithValue("lock_name", lockName);
            await command.ExecuteScalarAsync(CancellationToken.None);
        }
        catch (NpgsqlException)
        {
            // The session is already gone, which releases the lock anyway.
        }
        catch (InvalidOperationException)
        {
            // The connection was closed before the cycle finished; the lock dies with the session.
        }
    }
}
