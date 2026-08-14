using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class QuoteCandleRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OldHour = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Settings_reader_uses_worker_defaults_and_honors_overrides()
    {
        var defaults = EfQuoteCandleRetentionService.ReadSettings(new ConfigurationBuilder().Build());
        Assert.Equal(QuoteCandleRetentionPolicy.Defaults, defaults);

        var configured = EfQuoteCandleRetentionService.ReadSettings(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["QuoteHistory:RetentionEnabled"] = "false",
                ["QuoteHistory:FifteenMinuteRetentionDays"] = "7",
                ["QuoteHistory:MonthlyRetentionDays"] = "0"
            }).Build());
        Assert.False(configured.Enabled);
        Assert.Equal(QuoteCandleRetentionPolicy.MinFifteenMinuteDays, configured.FifteenMinuteDays);
        Assert.Equal(0, configured.MonthlyDays);
    }

    [Fact]
    public async Task Disabled_cycle_is_a_no_op()
    {
        await using var db = InMemoryDb();
        db.QuoteCandles.Add(Fifteen("EUR-USD", OldHour, 1.10m));
        await db.SaveChangesAsync();

        var result = await Service(db, Now, enabled: false).RunCycleAsync();

        Assert.False(result.Enabled);
        Assert.Equal(0, result.CandlesDeleted);
        Assert.Equal(1, await db.QuoteCandles.CountAsync());
    }

    [Fact]
    public async Task Cycle_rolls_up_a_closed_hour_then_drops_only_expired_fifteen_minute_rows()
    {
        await using var db = InMemoryDb();
        db.QuoteCandles.AddRange(HourOfFifteens("EUR-USD", OldHour, 1.10m));
        db.QuoteCandles.Add(Fifteen("EUR-USD", Now.AddMinutes(-30), 1.17m));
        db.QuoteCandles.Add(Daily("EUR-USD", new DateTimeOffset(2026, 7, 15, 0, 0, 0, TimeSpan.Zero), 1.12m));
        await db.SaveChangesAsync();

        var result = await Service(db, Now).RunCycleAsync();

        Assert.True(result.LockAcquired);
        Assert.Equal(1, result.RollupsInserted);
        Assert.Equal(4, result.CandlesDeleted);
        Assert.False(result.FifteenMinuteDeleteDeferred);

        var remaining = await db.QuoteCandles.AsNoTracking().OrderBy(x => x.Interval).ThenBy(x => x.WindowStart)
            .ToListAsync();
        Assert.Equal(3, remaining.Count);
        Assert.Contains(remaining, candle => candle.Interval == "15m" && candle.WindowStart == Now.AddMinutes(-30));
        Assert.Contains(remaining, candle => candle.Interval == "1h" && candle.WindowStart == OldHour);
        Assert.Contains(remaining, candle => candle.Interval == "1d");
        Assert.Equal(1.10m, remaining.Single(candle => candle.Interval == "1h").Open);
        Assert.Equal(1.13m, remaining.Single(candle => candle.Interval == "1h").Close);
    }

    [Fact]
    public async Task Saturated_durable_rollups_defer_fifteen_minute_deletes()
    {
        await using var db = InMemoryDb();
        db.QuoteCandles.AddRange(HourOfFifteens("EUR-USD", OldHour, 1.10m));
        db.QuoteCandles.AddRange(HourOfFifteens("XAU-USD", OldHour.AddDays(2), 3_300m));
        await db.SaveChangesAsync();

        var first = await Service(db, Now, maxRollupWindows: 1).RunCycleAsync();
        Assert.True(first.FifteenMinuteDeleteDeferred);
        Assert.Equal(4, await db.QuoteCandles.CountAsync(candle => candle.Interval == "15m"));
        Assert.Equal("XAU-USD", Assert.Single(await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Interval == "15m").Select(candle => candle.Symbol).Distinct().ToListAsync()));

        var second = await Service(db, Now, maxRollupWindows: 1).RunCycleAsync();
        Assert.Equal(0, await db.QuoteCandles.CountAsync(candle => candle.Interval == "15m"));
    }

    [Fact]
    public async Task Retention_never_touches_reference_candles_or_rest_observations()
    {
        await using var db = InMemoryDb();
        var reference = ReferenceCandle.Create(Guid.NewGuid(), Guid.NewGuid(), "twelvedata", "EUR-USD",
            OldHour, OldHour.AddHours(1), 1.09m, 1.12m, 1.10m, 1.11m, 10m, "{}",
            "https://example.test/candle", OldHour.AddHours(1));
        var observation = TwelveDataRestObservation.Create("EUR-USD", "1h", OldHour, OldHour.AddHours(1),
            new string('a', 64), 4, 1.10m, 1.12m, 1.09m, 1.11m, 10m, "https://example.test/rest", OldHour.AddHours(1));
        db.ReferenceCandles.Add(reference);
        db.TwelveDataRestObservations.Add(observation);
        db.QuoteCandles.AddRange(HourOfFifteens("EUR-USD", OldHour, 1.10m));
        await db.SaveChangesAsync();

        await Service(db, Now).RunCycleAsync();

        Assert.Equal(reference.Id, Assert.Single(await db.ReferenceCandles.AsNoTracking().ToListAsync()).Id);
        Assert.Equal(observation.Id, Assert.Single(await db.TwelveDataRestObservations.AsNoTracking().ToListAsync()).Id);
        Assert.Empty(await db.QuoteCandles.AsNoTracking().Where(candle => candle.Interval == "15m").ToListAsync());
    }

    [Fact]
    public async Task Old_hour_rollups_are_removed_after_their_own_retention()
    {
        await using var db = InMemoryDb();
        db.QuoteCandles.Add(Hour("EUR-USD", Now.AddDays(-100), 1.05m));
        db.QuoteCandles.Add(Hour("EUR-USD", Now.AddDays(-10), 1.16m));
        await db.SaveChangesAsync();

        var result = await Service(db, Now).RunCycleAsync();

        Assert.Equal(1, result.CandlesDeleted);
        var kept = Assert.Single(await db.QuoteCandles.AsNoTracking().ToListAsync());
        Assert.Equal(Now.AddDays(-10), kept.WindowStart);
    }

    [Fact]
    public async Task Postgres_cycle_is_transactional_and_batched()
    {
        if (string.IsNullOrWhiteSpace(PostgresQuoteRetentionDatabase.ConfiguredConnectionString)) return;

        await using var database = await PostgresQuoteRetentionDatabase.CreateAsync();
        await using (var migrate = database.CreateDbContext())
            await migrate.Database.MigrateAsync();

        await using (var seed = database.CreateDbContext())
        {
            seed.QuoteCandles.AddRange(HourOfFifteens("EUR-USD", OldHour, 1.10m));
            seed.QuoteCandles.Add(Fifteen("XAU-USD", Now.AddMinutes(-45), 3_351m));
            await seed.SaveChangesAsync();
        }

        await using (var db = database.CreateDbContext())
        {
            var result = await Service(db, Now).RunCycleAsync();
            Assert.True(result.LockAcquired);
            Assert.Equal(1, result.RollupsInserted);
            Assert.Equal(4, result.CandlesDeleted);
        }

        await using var read = database.CreateDbContext();
        var remaining = await read.QuoteCandles.AsNoTracking().ToListAsync();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, candle => candle.Interval == "1h" && candle.Symbol == "EUR-USD");
        Assert.Contains(remaining, candle => candle.Interval == "15m" && candle.Symbol == "XAU-USD");
    }

    private static EfQuoteCandleRetentionService Service(
        PredictionMarketDbContext db, DateTimeOffset now, bool enabled = true, int? maxRollupWindows = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["QuoteHistory:RetentionEnabled"] = enabled ? "true" : "false"
        };
        if (maxRollupWindows is { } windows)
            values["QuoteHistory:RetentionMaxRollupWindowsPerCycle"] = windows.ToString();
        return new EfQuoteCandleRetentionService(db, new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new FixedUtcTimeProvider(now));
    }

    private static PredictionMarketDbContext InMemoryDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"quote-retention-{Guid.NewGuid():N}").Options);

    private static QuoteCandle Fifteen(string symbol, DateTimeOffset start, decimal price) =>
        QuoteCandle.Create("twelvedata", symbol, "15m", start, start.AddMinutes(15),
            price, price + 0.01m, price - 0.01m, price, 1m, "websocket", start.AddMinutes(15));

    private static QuoteCandle[] HourOfFifteens(string symbol, DateTimeOffset start, decimal open) =>
        Enumerable.Range(0, 4).Select(index => Fifteen(symbol, start.AddMinutes(index * 15), open + index * 0.01m))
            .ToArray();

    private static QuoteCandle Hour(string symbol, DateTimeOffset start, decimal price) =>
        QuoteCandle.Create("twelvedata", symbol, "1h", start, start.AddHours(1),
            price, price + 0.01m, price - 0.01m, price, 4m, "derived-15m", start.AddHours(1));

    private static QuoteCandle Daily(string symbol, DateTimeOffset start, decimal price) =>
        QuoteCandle.Create("twelvedata", symbol, "1d", start, start.AddDays(1),
            price, price + 0.01m, price - 0.01m, price, 96m, "derived-15m", start.AddDays(1));

    private sealed class FixedUtcTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class PostgresQuoteRetentionDatabase(
        string adminConnectionString,
        string connectionString,
        string databaseName) : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_quote_retention_";
        public static string? ConfiguredConnectionString =>
            Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");

        public static async Task<PostgresQuoteRetentionDatabase> CreateAsync()
        {
            var databaseName = $"{Prefix}{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString)
            {
                Database = "postgres",
                Pooling = false
            };
            var test = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString)
            {
                Database = databaseName,
                Pooling = false
            };
            await using var connection = new NpgsqlConnection(admin.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();
            return new PostgresQuoteRetentionDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);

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
