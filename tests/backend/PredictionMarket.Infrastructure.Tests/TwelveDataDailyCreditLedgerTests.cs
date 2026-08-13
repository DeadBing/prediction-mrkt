using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TwelveDataDailyCreditLedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InMemory_usage_survives_new_ledger_instance_and_preserves_background_reserve()
    {
        var name = $"twelve-credit-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>().UseInMemoryDatabase(name).Options;
        await using (var firstDb = new PredictionMarketDbContext(options))
        {
            var first = new TwelveDataDailyCreditLedger(firstDb, new FixedTimeProvider(Now));
            Assert.True((await first.TryReserveAsync(6, 8, 0, 8, 2)).Acquired);
        }

        await using var secondDb = new PredictionMarketDbContext(options);
        var restarted = new TwelveDataDailyCreditLedger(secondDb, new FixedTimeProvider(Now));
        Assert.False((await restarted.TryReserveAsync(1, 8, 0, 8, 2)).Acquired);
        Assert.True((await restarted.TryReserveAsync(2, 8, 0, 8, 0)).Acquired);
        Assert.Equal(8, (await secondDb.TwelveDataDailyCreditUsages.SingleAsync()).CreditsUsed);
    }

    [Fact]
    public async Task Two_limiter_instances_share_the_durable_day_budget()
    {
        var services = new ServiceCollection();
        var root = new InMemoryDatabaseRoot();
        var databaseName = $"twelve-limiter-{Guid.NewGuid():N}";
        var clock = new FixedTimeProvider(Now);
        services.AddSingleton<TimeProvider>(clock);
        services.AddDbContext<PredictionMarketDbContext>(options =>
            options.UseInMemoryDatabase(databaseName, root));
        services.AddScoped<TwelveDataDailyCreditLedger>();
        await using var provider = services.BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var beforeRestart = new TwelveDataCreditLimiter(clock, 8, 8, scopes);
        var afterRestart = new TwelveDataCreditLimiter(clock, 8, 8, scopes);

        Assert.True((await beforeRestart.TryAcquireAsync(6, background: true)).Acquired);
        Assert.False((await afterRestart.TryAcquireAsync(1, background: true)).Acquired);
        Assert.True((await afterRestart.TryAcquireAsync(2, background: false)).Acquired);
    }

    [Fact]
    public async Task Cleanup_removes_only_one_bounded_batch_of_old_days()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"twelve-cleanup-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        for (var offset = 8; offset <= 47; offset++)
        {
            db.TwelveDataDailyCreditUsages.Add(TwelveDataDailyCreditUsage.Create(
                DateOnly.FromDateTime(Now.UtcDateTime).AddDays(-offset), 1, Now.AddDays(-offset)));
            db.TwelveDataMinuteCreditUsages.Add(TwelveDataMinuteCreditUsage.Create(
                Now.AddHours(-25).AddMinutes(-offset), 1, Now.AddHours(-25).AddMinutes(-offset)));
        }
        await db.SaveChangesAsync();

        Assert.True((await new TwelveDataDailyCreditLedger(db, new FixedTimeProvider(Now))
            .TryReserveAsync(1, 8, 0, 8, 0)).Acquired);
        Assert.Equal(9, await db.TwelveDataDailyCreditUsages.CountAsync());
        Assert.Equal(9, await db.TwelveDataMinuteCreditUsages.CountAsync());
    }

    [Fact]
    public async Task Postgres_two_instances_reserve_atomically_and_migration_works_from_forex_schema()
    {
        if (string.IsNullOrWhiteSpace(ConfiguredConnectionString)) return;
        await using var database = await TestDatabase.CreateAsync();
        await using (var setup = database.CreateDbContext())
        {
            await setup.Database.MigrateAsync("20260813082722_ForexCfdAutomation");
            await setup.Database.MigrateAsync();
        }

        await using var db1 = database.CreateDbContext();
        await using var db2 = database.CreateDbContext();
        var clock = new MutableTimeProvider(Now);
        var one = new TwelveDataDailyCreditLedger(db1, clock);
        var two = new TwelveDataDailyCreditLedger(db2, clock);
        var results = await Task.WhenAll(
            one.TryReserveAsync(6, 8, 0, 800, 0),
            two.TryReserveAsync(6, 8, 0, 800, 0));

        Assert.Single(results, x => x.Acquired);
        Assert.True((await one.TryReserveAsync(2, 8, 0, 800, 0)).Acquired);
        for (var index = 1; index < 100; index++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            var ledger = index % 2 == 0 ? one : two;
            Assert.True((await ledger.TryReserveAsync(8, 8, 0, 800, 0)).Acquired);
        }
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False((await two.TryReserveAsync(1, 8, 0, 800, 0)).Acquired);

        await using var verify = database.CreateDbContext();
        Assert.Equal(800, (await verify.TwelveDataDailyCreditUsages.SingleAsync()).CreditsUsed);
        Assert.True(await verify.TwelveDataMinuteCreditUsages.AllAsync(x => x.CreditsUsed <= 8));

        var violation = await Assert.ThrowsAsync<PostgresException>(() =>
            verify.Database.ExecuteSqlRawAsync(
                "INSERT INTO twelve_data_daily_credit_usage (\"UtcDay\", \"CreditsUsed\", \"UpdatedAt\") VALUES (DATE '2026-08-14', 0, TIMESTAMPTZ '2026-08-14 00:00:00+00')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
        var minuteViolation = await Assert.ThrowsAsync<PostgresException>(() =>
            verify.Database.ExecuteSqlRawAsync(
                "INSERT INTO twelve_data_minute_credit_usage (\"MinuteStart\", \"CreditsUsed\", \"UpdatedAt\") VALUES (TIMESTAMPTZ '2026-08-14 00:00:01+00', 1, TIMESTAMPTZ '2026-08-14 00:00:01+00')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, minuteViolation.SqlState);
    }

    private static string? ConfiguredConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }

    private sealed class TestDatabase(string adminConnectionString, string connectionString, string databaseName)
        : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_twelve_credit_";

        public static async Task<TestDatabase> CreateAsync()
        {
            var databaseName = $"{Prefix}{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString) { Database = "postgres", Pooling = false };
            var test = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString) { Database = databaseName, Pooling = false };
            await using var connection = new NpgsqlConnection(admin.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();
            return new TestDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(databaseName[Prefix.Length..], "N", out _)) return;
            NpgsqlConnection.ClearAllPools();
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
