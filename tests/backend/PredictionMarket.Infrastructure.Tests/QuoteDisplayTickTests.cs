using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Worker;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class QuoteDisplayTickTests
{
    private static readonly DateTimeOffset At = new(2026, 8, 13, 12, 0, 1, TimeSpan.Zero);

    [Fact]
    public void Domain_rejects_non_utc_or_non_positive_ticks()
    {
        Assert.Throws<DomainException>(() =>
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", At.ToOffset(TimeSpan.FromHours(4)), 1.17m));
        Assert.Throws<DomainException>(() =>
            QuoteDisplayTick.Create("twelvedata", "EUR-USD", At, 0m));
        Assert.Throws<DomainException>(() =>
            QuoteDisplayTick.Create("", "EUR-USD", At, 1.17m));
    }

    [Fact]
    public void Sample_keeps_raw_ticks_inside_two_hours_and_downsamples_longer_ranges()
    {
        var raw = Enumerable.Range(0, 5)
            .Select(index => new ReferenceTickDto(At.AddSeconds(index * 30), 1.17m + index / 1000m))
            .ToArray();

        Assert.Equal(raw, ReferenceHistoryPolicy.SampleTicks(raw, TimeSpan.FromHours(1)));

        var minute = Enumerable.Range(0, 4)
            .Select(index => new ReferenceTickDto(At.AddMinutes(index).AddSeconds(40), 1.17m + index))
            .ToArray();
        var sampledMinute = ReferenceHistoryPolicy.SampleTicks(minute, TimeSpan.FromHours(3));
        Assert.Equal(4, sampledMinute.Count);
        Assert.Equal(minute.Select(x => x.Price), sampledMinute.Select(x => x.Price));

        var fiveMinute = Enumerable.Range(0, 6)
            .Select(index => new ReferenceTickDto(At.AddMinutes(index), 1.17m + index))
            .ToArray();
        var sampledFive = ReferenceHistoryPolicy.SampleTicks(fiveMinute, TimeSpan.FromHours(6));
        Assert.Equal([1.17m + 4, 1.17m + 5], sampledFive.Select(x => x.Price));
    }

    [Fact]
    public void Sample_keeps_only_the_newest_max_ticks()
    {
        var ticks = Enumerable.Range(0, ReferenceHistoryPolicy.MaxTicks + 12)
            .Select(index => new ReferenceTickDto(At.AddSeconds(index), 1.17m))
            .ToArray();

        var sampled = ReferenceHistoryPolicy.SampleTicks(ticks, TimeSpan.FromHours(1));

        Assert.Equal(ReferenceHistoryPolicy.MaxTicks, sampled.Count);
        Assert.Equal(At.AddSeconds(12), sampled[0].At);
        Assert.Equal(ticks[^1].At, sampled[^1].At);
    }

    [Fact]
    public void Relational_model_keeps_display_ticks_unique_and_priced()
    {
        using var db = ModelOnlyDb();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(QuoteDisplayTick))!;
        var identity = entity.GetIndexes().Single(index => index.IsUnique);
        Assert.Equal(
            [nameof(QuoteDisplayTick.Provider), nameof(QuoteDisplayTick.Symbol), nameof(QuoteDisplayTick.At)],
            identity.Properties.Select(property => property.Name));
        Assert.Contains("ck_quote_display_ticks_price",
            entity.GetCheckConstraints().Select(constraint => constraint.Name));
        Assert.DoesNotContain(entity.GetNavigations(), _ => true);
    }

    [Fact]
    public void Migration_creates_display_ticks_and_can_drop_them()
    {
        using var db = ModelOnlyDb();
        var migrations = db.Database.GetMigrations().ToList();
        var latest = Assert.Single(migrations, name => name.EndsWith("_QuoteDisplayTicks", StringComparison.Ordinal));
        var index = migrations.IndexOf(latest);
        Assert.True(index > 0);
        var previous = migrations[index - 1];
        var upgrade = db.GetService<IMigrator>().GenerateScript(previous, latest);
        var rollback = db.GetService<IMigrator>().GenerateScript(latest, previous);

        Assert.Contains("CREATE TABLE quote_display_ticks", upgrade, StringComparison.Ordinal);
        Assert.Contains("ck_quote_display_ticks_price", upgrade, StringComparison.Ordinal);
        Assert.Contains("IX_quote_display_ticks_Provider_Symbol_At", upgrade, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE quote_display_ticks", rollback, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Postgres_upsert_is_last_price_wins_and_prune_drops_only_expired_rows()
    {
        if (string.IsNullOrWhiteSpace(PostgresDisplayTickDatabase.ConfiguredConnectionString)) return;

        await using var database = await PostgresDisplayTickDatabase.CreateAsync();
        await using (var db = database.CreateDbContext())
            await db.Database.MigrateAsync();

        var quote = new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m);
        await using var connection = await database.OpenAsync();
        await QuoteDisplayTickPersistence.UpsertAsync(connection, quote);
        await QuoteDisplayTickPersistence.UpsertAsync(connection, quote with { Price = 1.1739m });
        await QuoteDisplayTickPersistence.UpsertAsync(connection,
            new LiveReferenceQuote("twelvedata", "XAU-USD", At.AddHours(-27), 3_300m));
        Assert.Equal(1, await QuoteDisplayTickPersistence.PruneAsync(connection, At.AddHours(1)));

        await using var read = database.CreateDbContext();
        var remaining = await read.QuoteDisplayTicks.AsNoTracking().OrderBy(x => x.Symbol).ToListAsync();
        var kept = Assert.Single(remaining);
        Assert.Equal("EUR-USD", kept.Symbol);
        Assert.Equal(1.1739m, kept.Price);
        Assert.Equal(At, kept.At);
        Assert.Empty(await read.QuoteCandles.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Postgres_prune_catch_up_deletes_more_than_one_batch_of_expired_rows()
    {
        if (string.IsNullOrWhiteSpace(PostgresDisplayTickDatabase.ConfiguredConnectionString)) return;

        await using var database = await PostgresDisplayTickDatabase.CreateAsync();
        await using (var db = database.CreateDbContext())
            await db.Database.MigrateAsync();

        await using var connection = await database.OpenAsync();
        for (var index = 0; index < QuoteDisplayTickPersistence.PruneBatchSize + 12; index++)
        {
            await QuoteDisplayTickPersistence.UpsertAsync(connection,
                new LiveReferenceQuote("twelvedata", "EUR-USD", At.AddHours(-27).AddSeconds(index), 1.10m));
        }
        await QuoteDisplayTickPersistence.UpsertAsync(connection,
            new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m));

        Assert.Equal(QuoteDisplayTickPersistence.PruneBatchSize + 12,
            await QuoteDisplayTickPersistence.PruneExpiredAsync(connection, At.AddHours(1)));

        await using var read = database.CreateDbContext();
        Assert.Equal(At, Assert.Single(await read.QuoteDisplayTicks.AsNoTracking().ToListAsync()).At);
    }

    [Fact]
    public async Task Postgres_publisher_prunes_on_a_quiet_cycle_without_a_new_tick()
    {
        if (string.IsNullOrWhiteSpace(PostgresDisplayTickDatabase.ConfiguredConnectionString)) return;

        await using var database = await PostgresDisplayTickDatabase.CreateAsync();
        await using (var db = database.CreateDbContext())
            await db.Database.MigrateAsync();

        await using (var connection = await database.OpenAsync())
        {
            await QuoteDisplayTickPersistence.UpsertAsync(connection,
                new LiveReferenceQuote("twelvedata", "XAU-USD", At.AddHours(-27), 3_300m));
            await QuoteDisplayTickPersistence.UpsertAsync(connection,
                new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m));
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = database.ConnectionString
        }).Build();
        var publisher = new PostgresLiveReferenceQuotePublisher(
            LiveReferenceQuoteTransportOptions.Read(configuration),
            new LiveReferenceQuoteBuffer(),
            new FixedUtcTimeProvider(At.AddHours(1)),
            NullLogger<PostgresLiveReferenceQuotePublisher>.Instance);

        await publisher.RunOnceAsync(CancellationToken.None);
        publisher.Dispose();

        await using var read = database.CreateDbContext();
        var remaining = Assert.Single(await read.QuoteDisplayTicks.AsNoTracking().ToListAsync());
        Assert.Equal("EUR-USD", remaining.Symbol);
        Assert.Equal(At, remaining.At);
    }

    [Fact]
    public async Task Postgres_upgrade_from_previous_schema_keeps_existing_quote_candles()
    {
        if (string.IsNullOrWhiteSpace(PostgresDisplayTickDatabase.ConfiguredConnectionString)) return;

        const string previous = "20260813142810_TwelveDataRestObservations";
        await using var database = await PostgresDisplayTickDatabase.CreateAsync();
        await using (var db = database.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(previous);

        var candleId = Guid.NewGuid();
        await using (var connection = await database.OpenAsync())
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO quote_candles
                ("Id", "Provider", "Symbol", "Interval", "WindowStart", "WindowEnd", "Open", "High", "Low",
                 "Close", "Volume", "Source", "RetrievedAt")
            VALUES
                (@id, 'twelvedata', 'EUR-USD', '15m', TIMESTAMPTZ '2026-08-13 12:00:00+00',
                 TIMESTAMPTZ '2026-08-13 12:15:00+00', 1.1, 1.2, 1.0, 1.15, NULL, 'websocket',
                 TIMESTAMPTZ '2026-08-13 12:16:00+00')
            """, connection))
        {
            command.Parameters.AddWithValue("id", candleId);
            await command.ExecuteNonQueryAsync();
        }

        await using (var db = database.CreateDbContext())
            await db.Database.MigrateAsync();

        await using var upgraded = await database.OpenAsync();
        await QuoteDisplayTickPersistence.UpsertAsync(upgraded,
            new LiveReferenceQuote("twelvedata", "EUR-USD", At, 1.1734m));

        await using var read = database.CreateDbContext();
        Assert.Equal(candleId, Assert.Single(await read.QuoteCandles.AsNoTracking().ToListAsync()).Id);
        Assert.Equal(At, Assert.Single(await read.QuoteDisplayTicks.AsNoTracking().ToListAsync()).At);
        Assert.True(await read.QuoteDisplayTicks.AsNoTracking().AnyAsync());
    }

    private sealed class FixedUtcTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static PredictionMarketDbContext ModelOnlyDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

    private sealed class PostgresDisplayTickDatabase(
        string adminConnectionString,
        string connectionString,
        string databaseName) : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_display_tick_";
        public string ConnectionString => connectionString;

        public static string? ConfiguredConnectionString =>
            Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");

        public static async Task<PostgresDisplayTickDatabase> CreateAsync()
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
            return new PostgresDisplayTickDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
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
