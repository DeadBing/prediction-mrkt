using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class ForexCfdMigrationTests
{
    private const string Previous = "20260812190000_AllowReferenceCandleReuse";
    private const string Forex = "20260813082722_ForexCfdAutomation";
    private const string DailyBudget = "20260813102758_TwelveDataDailyCreditBudget";
    private const string MinuteBudget = "20260813103520_TwelveDataMinuteCreditBudget";
    private const string Current = "20260813142810_TwelveDataRestObservations";

    [Fact]
    public void Upgrade_keeps_old_automation_rows_compatible_with_one_hour_defaults()
    {
        using var db = ModelOnlyDb();

        var script = db.GetService<IMigrator>().GenerateScript(Previous, Forex);

        Assert.Contains("ADD \"Period\" character varying(10) NOT NULL DEFAULT '1h'", script,
            StringComparison.Ordinal);
        Assert.Contains("ADD \"Interval\" character varying(10) NOT NULL DEFAULT '1h'", script,
            StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE quote_candles", script, StringComparison.Ordinal);
        Assert.Contains("'1h', '1d', '1mo', '1y'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Rollback_fails_closed_after_forex_or_quote_history_exists()
    {
        using var db = ModelOnlyDb();

        var script = db.GetService<IMigrator>().GenerateScript(Forex, Previous);

        Assert.Contains("Cannot roll back ForexCfdAutomation", script, StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE hourly_market_jobs IN ACCESS EXCLUSIVE MODE", script,
            StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE reference_candles IN ACCESS EXCLUSIVE MODE", script,
            StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE quote_candles IN ACCESS EXCLUSIVE MODE", script,
            StringComparison.Ordinal);
        Assert.Contains("\"Period\" <> '1h'", script, StringComparison.Ordinal);
        Assert.Contains("EXISTS (SELECT 1 FROM quote_candles)", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Credit_budget_migrations_create_both_durable_windows_and_fail_closed_on_usage()
    {
        using var db = ModelOnlyDb();

        var upgrade = db.GetService<IMigrator>().GenerateScript(Forex, Current);
        var rollback = db.GetService<IMigrator>().GenerateScript(Current, Forex);

        Assert.Contains("CREATE TABLE twelve_data_daily_credit_usage", upgrade, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE twelve_data_minute_credit_usage", upgrade, StringComparison.Ordinal);
        Assert.Contains("ck_twelve_data_minute_credit_usage_aligned", upgrade, StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE twelve_data_daily_credit_usage IN ACCESS EXCLUSIVE MODE", rollback,
            StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE twelve_data_minute_credit_usage IN ACCESS EXCLUSIVE MODE", rollback,
            StringComparison.Ordinal);
        Assert.Contains("Cannot roll back TwelveDataMinuteCreditBudget", rollback, StringComparison.Ordinal);
        Assert.Contains("Cannot roll back TwelveDataDailyCreditBudget", rollback, StringComparison.Ordinal);
    }

    [Fact]
    public void Rest_observation_migration_is_additive_indexed_and_fails_closed_on_history()
    {
        using var db = ModelOnlyDb();

        var upgrade = db.GetService<IMigrator>().GenerateScript(MinuteBudget, Current);
        var rollback = db.GetService<IMigrator>().GenerateScript(Current, MinuteBudget);

        Assert.Contains("CREATE TABLE twelve_data_rest_observations", upgrade, StringComparison.Ordinal);
        Assert.Contains("\"Symbol\", \"Interval\", \"WindowStart\", \"WindowEnd\", \"ObservedAt\"", upgrade,
            StringComparison.Ordinal);
        Assert.Contains("ck_twelve_data_rest_observations_fingerprint", upgrade, StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE twelve_data_rest_observations IN ACCESS EXCLUSIVE MODE", rollback,
            StringComparison.Ordinal);
        Assert.Contains("Cannot roll back TwelveDataRestObservations", rollback, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Postgres_fail_closed_rollbacks_lock_concurrent_history_before_checking_it()
    {
        if (string.IsNullOrWhiteSpace(PostgresMigrationDatabase.ConfiguredConnectionString)) return;

        await AssertConcurrentRollbackBlockedAsync(
            Current,
            MinuteBudget,
            RestObservationInsertSql,
            "twelve_data_rest_observations",
            "Cannot roll back TwelveDataRestObservations");

        await AssertConcurrentRollbackBlockedAsync(
            MinuteBudget,
            DailyBudget,
            """
            INSERT INTO twelve_data_minute_credit_usage ("MinuteStart", "CreditsUsed", "UpdatedAt")
            VALUES (TIMESTAMPTZ '2026-08-13 10:00:00+00', 1, TIMESTAMPTZ '2026-08-13 10:00:00+00')
            """,
            "twelve_data_minute_credit_usage",
            "Cannot roll back TwelveDataMinuteCreditBudget");

        await AssertConcurrentRollbackBlockedAsync(
            DailyBudget,
            Forex,
            """
            INSERT INTO twelve_data_daily_credit_usage ("UtcDay", "CreditsUsed", "UpdatedAt")
            VALUES (DATE '2026-08-13', 1, TIMESTAMPTZ '2026-08-13 10:00:00+00')
            """,
            "twelve_data_daily_credit_usage",
            "Cannot roll back TwelveDataDailyCreditBudget");

        await AssertConcurrentRollbackBlockedAsync(
            Forex,
            Previous,
            """
            INSERT INTO quote_candles
                ("Id", "Provider", "Symbol", "Interval", "WindowStart", "WindowEnd", "Open", "High", "Low",
                 "Close", "Volume", "Source", "RetrievedAt")
            VALUES
                ('10000000-0000-0000-0000-000000000001', 'twelvedata', 'EUR-USD', '15m',
                 TIMESTAMPTZ '2026-08-13 10:00:00+00', TIMESTAMPTZ '2026-08-13 10:15:00+00',
                 1.1, 1.2, 1.0, 1.15, NULL, 'websocket', TIMESTAMPTZ '2026-08-13 10:16:00+00')
            """,
            "quote_candles",
            "Cannot roll back ForexCfdAutomation");
    }

    [Fact]
    public async Task Postgres_upgrade_fresh_and_rollback_guards_work()
    {
        if (string.IsNullOrWhiteSpace(PostgresMigrationDatabase.ConfiguredConnectionString)) return;

        await using (var upgrade = await PostgresMigrationDatabase.CreateAsync())
        {
            await MigrateAsync(upgrade, Previous);
            await using var connection = await upgrade.OpenAsync();
            var (jobId, candleId) = await SeedPreviousSchemaAsync(connection);

            await MigrateAsync(upgrade, MinuteBudget);
            await InsertQuoteAsync(connection);
            await MigrateAsync(upgrade, Current);

            Assert.Equal("1h", await ScalarAsync<string>(connection,
                "SELECT \"Period\" FROM hourly_market_jobs WHERE \"Id\" = @id", jobId));
            Assert.Equal("1h", await ScalarAsync<string>(connection,
                "SELECT \"Interval\" FROM reference_candles WHERE \"Id\" = @id", candleId));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_daily_credit_usage') IS NOT NULL"));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_minute_credit_usage') IS NOT NULL"));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_rest_observations') IS NOT NULL"));
            Assert.Equal(1L, await ScalarAsync<long>(connection, "SELECT COUNT(*) FROM quote_candles"));

            await ExecuteAsync(connection, RestObservationInsertSql);
            var observationRollback = await Assert.ThrowsAsync<PostgresException>(() =>
                MigrateAsync(upgrade, MinuteBudget));
            Assert.Equal(PostgresErrorCodes.RaiseException, observationRollback.SqlState);
            Assert.Contains("Cannot roll back TwelveDataRestObservations", observationRollback.MessageText,
                StringComparison.Ordinal);
            Assert.Equal(1L, await ScalarAsync<long>(connection,
                "SELECT COUNT(*) FROM twelve_data_rest_observations"));
            await ExecuteAsync(connection, "DELETE FROM twelve_data_rest_observations");
            await MigrateAsync(upgrade, MinuteBudget);
            await MigrateAsync(upgrade, Current);

            var constraintError = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await ExecuteAsync(connection,
                    "UPDATE hourly_market_jobs SET \"Period\" = '5m' WHERE \"Id\" = @id", jobId);
            });
            Assert.Equal(PostgresErrorCodes.CheckViolation, constraintError.SqlState);

            await MigrateAsync(upgrade, Forex);
            await AssertRollbackBlockedAsync(upgrade);
            await MigrateAsync(upgrade, Current);
            await ExecuteAsync(connection, "DELETE FROM quote_candles");

            await ExecuteAsync(connection,
                """
                UPDATE hourly_market_jobs
                SET "Period" = '1d',
                    "ObservationStart" = TIMESTAMPTZ '2026-08-12 00:00:00+00',
                    "ObservationEnd" = TIMESTAMPTZ '2026-08-13 00:00:00+00'
                WHERE "Id" = @id
                """, jobId);
            await MigrateAsync(upgrade, Forex);
            await AssertRollbackBlockedAsync(upgrade);

            await ExecuteAsync(connection,
                """
                UPDATE hourly_market_jobs
                SET "Period" = '1h',
                    "ObservationStart" = TIMESTAMPTZ '2026-08-12 10:00:00+00',
                    "ObservationEnd" = TIMESTAMPTZ '2026-08-12 11:00:00+00'
                WHERE "Id" = @id
                """, jobId);
            await MigrateAsync(upgrade, Previous);
            Assert.False(await ScalarAsync<bool>(connection,
                "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'hourly_market_jobs' AND column_name = 'Period')"));
        }

        await using (var fresh = await PostgresMigrationDatabase.CreateAsync())
        {
            await MigrateAsync(fresh, Current);
            await using var connection = await fresh.OpenAsync();
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.quote_candles') IS NOT NULL"));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_daily_credit_usage') IS NOT NULL"));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_minute_credit_usage') IS NOT NULL"));
            Assert.True(await ScalarAsync<bool>(connection,
                "SELECT to_regclass('public.twelve_data_rest_observations') IS NOT NULL"));
            Assert.Equal(1L, await ScalarAsync<long>(connection,
                "SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '20260813142810_TwelveDataRestObservations'"));
        }
    }

    private const string RestObservationInsertSql =
        """
        INSERT INTO twelve_data_rest_observations
            ("Id", "Symbol", "Interval", "WindowStart", "WindowEnd", "SeriesFingerprint", "CandleCount",
             "Open", "High", "Low", "Close", "Volume", "EvidenceSource", "ObservedAt")
        VALUES
            ('20000000-0000-0000-0000-000000000001', 'EUR-USD', '1h',
             TIMESTAMPTZ '2026-08-13 10:00:00+00', TIMESTAMPTZ '2026-08-13 11:00:00+00', repeat('a', 64), 4,
             1.1, 1.2, 1.0, 1.15, 0, 'https://api.twelvedata.com/time_series',
             TIMESTAMPTZ '2026-08-13 11:02:00+00')
        """;

    private static async Task<(Guid JobId, Guid CandleId)> SeedPreviousSchemaAsync(NpgsqlConnection connection)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var candleId = Guid.NewGuid();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO categories ("Id", "Slug", "Title", "IsActive", "SortOrder")
            VALUES (@category, @slug, 'Migration category', TRUE, 1);

            INSERT INTO events ("Id", "CategoryId", "Slug", "Title", "CreatedAt", "UpdatedAt")
            VALUES (@event, @category, @slug, 'Migration event', TIMESTAMPTZ '2026-08-12 09:00:00+00', TIMESTAMPTZ '2026-08-12 09:00:00+00');

            INSERT INTO markets
                ("Id", "EventId", "Slug", "Title", "Rules", "Template", "Status", "PayoutAtoms",
                 "OpensAt", "ClosesAt", "ExpectedResolutionAt", "SourceProvider", "SourceSymbol",
                 "SourceInterval", "BookVersion", "CreatedAt", "UpdatedAt", "StrikePrice", "TradingClosesAt")
            VALUES
                (@market, @event, @slug, 'Legacy hourly market', 'Legacy rules', 'PriceDirection', 'Closed', 10000,
                 TIMESTAMPTZ '2026-08-12 10:00:00+00', TIMESTAMPTZ '2026-08-12 11:00:00+00',
                 TIMESTAMPTZ '2026-08-12 11:00:00+00', 'binance', 'BTCUSDT', '1h', 0,
                 TIMESTAMPTZ '2026-08-12 10:00:00+00', TIMESTAMPTZ '2026-08-12 11:00:00+00', 60000,
                 TIMESTAMPTZ '2026-08-12 10:42:00+00');

            INSERT INTO hourly_market_jobs
                ("Id", "AutomationKey", "EventId", "MarketId", "Symbol", "ObservationStart", "ObservationEnd",
                 "Status", "Attempts", "CreatedAt", "UpdatedAt", "CompletedAt")
            VALUES
                (@job, @slug, @event, @market, 'BTCUSDT', TIMESTAMPTZ '2026-08-12 10:00:00+00',
                 TIMESTAMPTZ '2026-08-12 11:00:00+00', 'Completed', 1,
                 TIMESTAMPTZ '2026-08-12 10:00:00+00', TIMESTAMPTZ '2026-08-12 11:01:00+00',
                 TIMESTAMPTZ '2026-08-12 11:01:00+00');

            INSERT INTO reference_candles
                ("Id", "JobId", "MarketId", "Provider", "Symbol", "WindowStart", "WindowEnd", "Low", "High",
                 "Open", "Close", "Volume", "EvidenceJson", "SourceUrl", "RetrievedAt")
            VALUES
                (@candle, @job, @market, 'binance', 'BTCUSDT', TIMESTAMPTZ '2026-08-12 10:00:00+00',
                 TIMESTAMPTZ '2026-08-12 11:00:00+00', 59900, 60200, 60000, 60100, 42,
                 '{}'::jsonb, 'https://example.invalid/candle', TIMESTAMPTZ '2026-08-12 11:01:00+00');
            """, connection);
        command.Parameters.AddWithValue("category", categoryId);
        command.Parameters.AddWithValue("event", eventId);
        command.Parameters.AddWithValue("market", marketId);
        command.Parameters.AddWithValue("job", jobId);
        command.Parameters.AddWithValue("candle", candleId);
        command.Parameters.AddWithValue("slug", $"migration-{Guid.NewGuid():N}");
        await command.ExecuteNonQueryAsync();
        return (jobId, candleId);
    }

    private static async Task InsertQuoteAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO quote_candles
                ("Id", "Provider", "Symbol", "Interval", "WindowStart", "WindowEnd", "Open", "High", "Low",
                 "Close", "Volume", "Source", "RetrievedAt")
            VALUES
                (@id, 'twelvedata', 'EUR/USD', '15m', TIMESTAMPTZ '2026-08-12 10:00:00+00',
                 TIMESTAMPTZ '2026-08-12 10:15:00+00', 1.1, 1.2, 1.0, 1.15, NULL, 'websocket',
                 TIMESTAMPTZ '2026-08-12 10:16:00+00')
            """, connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertRollbackBlockedAsync(PostgresMigrationDatabase database)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(database, Previous));
        Assert.Equal(PostgresErrorCodes.RaiseException, error.SqlState);
        Assert.Contains("Cannot roll back ForexCfdAutomation", error.MessageText, StringComparison.Ordinal);
    }

    private static async Task AssertConcurrentRollbackBlockedAsync(
        string sourceMigration,
        string targetMigration,
        string insertSql,
        string usageTable,
        string expectedError)
    {
        await using var database = await PostgresMigrationDatabase.CreateAsync();
        await MigrateAsync(database, sourceMigration);
        await using var writer = await database.OpenAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand(insertSql, writer, transaction))
            await command.ExecuteNonQueryAsync();

        await using var observer = await database.OpenAsync();
        var rollback = MigrateAsync(database, targetMigration);
        await WaitForMigrationLockAsync(observer, rollback);
        await transaction.CommitAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => rollback);
        Assert.Equal(PostgresErrorCodes.RaiseException, error.SqlState);
        Assert.Contains(expectedError, error.MessageText, StringComparison.Ordinal);
        Assert.True(await ScalarAsync<bool>(observer,
            $"SELECT to_regclass('public.{usageTable}') IS NOT NULL"));
        Assert.Equal(1L, await ScalarAsync<long>(observer, $"SELECT COUNT(*) FROM {usageTable}"));
        Assert.Equal(1L, await ScalarAsync<long>(observer,
            $"SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{sourceMigration}'"));
    }

    private static async Task WaitForMigrationLockAsync(NpgsqlConnection observer, Task rollback)
    {
        // Observe an early migration fault instead of disguising it as a missing lock.
        // Allow schema/model initialization under full-suite load before requiring the DB lock.
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if (rollback.IsCompleted)
            {
                await rollback;
                Assert.Fail("Rollback migration completed without waiting for the concurrent usage writer.");
            }
            if (await ScalarAsync<bool>(observer,
                """
                SELECT EXISTS (
                    SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database()
                      AND pid <> pg_backend_pid()
                      AND wait_event_type = 'Lock')
                """))
                return;
            await Task.Delay(25);
        }

        Assert.Fail("Rollback migration did not wait for the concurrent usage writer.");
    }

    private static async Task MigrateAsync(PostgresMigrationDatabase database, string target)
    {
        await using var db = database.CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(target);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, Guid? id = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        if (id.HasValue) command.Parameters.AddWithValue("id", id.Value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, Guid? id = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        if (id.HasValue) command.Parameters.AddWithValue("id", id.Value);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static PredictionMarketDbContext ModelOnlyDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

    private sealed class PostgresMigrationDatabase(
        string adminConnectionString,
        string connectionString,
        string databaseName) : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_forex_migration_";

        public static string? ConfiguredConnectionString =>
            Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");

        public static async Task<PostgresMigrationDatabase> CreateAsync()
        {
            var databaseName = $"{Prefix}{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString) { Database = "postgres", Pooling = false };
            var test = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString) { Database = databaseName, Pooling = false };
            await using var connection = new NpgsqlConnection(admin.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();
            return new PostgresMigrationDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);

        public async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith(Prefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(databaseName[Prefix.Length..], "N", out _)) return;

            await using var connection = new NpgsqlConnection(adminConnectionString);
            await connection.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()",
                connection))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }

            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
