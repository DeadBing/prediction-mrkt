using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for the economic-calendar schema. EF InMemory cannot validate unique indexes, check
/// constraints, filtered indexes or migration SQL, so these scenarios only run when a connection string is supplied.
/// Without <c>ConnectionStrings__Postgres</c> every test returns without asserting anything.
/// </summary>
public sealed class PostgresEconomicCalendarSchemaTests
{
    private const string PreviousMigration = "20260813142810_TwelveDataRestObservations";
    private const string EconomicCalendarMigration = "20260813154321_EconomicCalendarMarkets";
    private const string GroupingMigration = "20260813154951_EventMarketGrouping";
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Upgrading_from_the_previous_schema_preserves_existing_market_history()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        // Seeded with raw SQL on purpose: the EF model already knows columns the old schema does not have, so an
        // ORM insert would test the new schema instead of the upgrade path.
        var legacy = await SeedLegacyMarketWithSqlAsync(database);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        var preserved = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == legacy.MarketId);
        Assert.Equal(MarketTemplate.ManualBinary, preserved.Template);
        Assert.Equal(2, preserved.Outcomes.Count);
        Assert.Equal(legacy.EventId, preserved.EventId);
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());

        // The added grouping column must read back as a usable enum value on rows that predate it.
        var upgradedEvent = await db.Events.AsNoTracking().SingleAsync(x => x.Id == legacy.EventId);
        Assert.Equal(MarketGrouping.None, upgradedEvent.Grouping);
        Assert.Null(upgradedEvent.SeriesKey);
    }

    [Fact]
    public async Task The_new_template_and_resolution_method_round_trip_as_strings()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var legacy = await SeedLegacyMarketAsync(db);
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");
        db.ChangeTracker.Clear();

        var stored = await db.EconomicReleases.AsNoTracking().SingleAsync(x => x.Id == release.ReleaseId);
        Assert.Equal(EconomicReleaseCountry.US, stored.Country);
        Assert.Equal(EconomicReleaseStatus.MarketsCreated, stored.Status);
        Assert.Equal(-0.4m, stored.PreviousValueNum);

        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Template\" FROM markets WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", release.MarketIds[0]);
        Assert.Equal("EconomicRelease", (string?)await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task One_provider_release_cannot_be_stored_twice()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        db.EconomicReleases.Add(NewRelease("148387"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.EconomicReleases.Add(NewRelease("148387"));

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", (failure.InnerException as PostgresException)?.SqlState);
    }

    [Fact]
    public async Task One_release_cannot_own_two_markets_for_the_same_variant()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var legacy = await SeedLegacyMarketAsync(db);
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");
        db.ChangeTracker.Clear();

        db.EconomicReleaseMarkets.Add(EconomicReleaseMarket.Create(release.ReleaseId, legacy.MarketId,
            EconomicReleaseVariant.Increase, Now));

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", (failure.InnerException as PostgresException)?.SqlState);
    }

    [Fact]
    public async Task The_database_refuses_a_release_that_claims_to_be_resolved_without_evidence()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var release = NewRelease("148387");
        db.EconomicReleases.Add(release);
        await db.SaveChangesAsync();

        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE economic_releases SET \"Status\" = 'Resolved' WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", release.Id);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("23514", failure.SqlState);
    }

    [Fact]
    public async Task Rolling_back_the_migration_succeeds_on_a_calendar_that_never_created_markets()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        db.EconomicReleases.Add(NewRelease("148387"));
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync(PreviousMigration);

        Assert.DoesNotContain(EconomicCalendarMigration, await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task A_refused_rollback_leaves_the_grouping_columns_in_place()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var legacy = await SeedLegacyMarketAsync(db);
        await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");

        // Rolling back one step at a time must not strip the grouping columns before the guard refuses, because the
        // head binary reads them.
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(EconomicCalendarMigration));

        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'events' AND column_name IN ('Grouping', 'SeriesKey')",
            connection);
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync())!);
        db.ChangeTracker.Clear();
        Assert.Contains(GroupingMigration, await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Rolling_back_the_migration_fails_closed_once_a_release_owns_markets()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var legacy = await SeedLegacyMarketAsync(db);
        await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");

        var failure = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(PreviousMigration));

        Assert.Contains("Cannot roll back the economic-calendar schema", failure.MessageText, StringComparison.Ordinal);
        db.ChangeTracker.Clear();
        Assert.Contains(EconomicCalendarMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(3, await db.EconomicReleaseMarkets.CountAsync());
    }

    private static EconomicRelease NewRelease(string externalId)
    {
        var release = EconomicRelease.Create("forexfactory", externalId, "PPI m/m", EconomicReleaseCountry.US, "USD",
            EconomicReleaseEventType.Other, Publish, Now);
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);
        return release;
    }

    /// <summary>
    /// Inserts a category, event, market and two outcomes using only columns that exist before the new migrations,
    /// so the upgrade runs against realistic pre-existing rows.
    /// </summary>
    private static async Task<(Guid CategoryId, Guid EventId, Guid MarketId)> SeedLegacyMarketWithSqlAsync(
        EconomicCalendarDatabase database)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            "INSERT INTO categories (\"Id\", \"Slug\", \"Title\", \"IsActive\", \"SortOrder\") VALUES (@id, @slug, @title, true, 0)",
            ("id", categoryId), ("slug", $"legacy-{categoryId:N}"), ("title", "Legacy"));
        await ExecuteAsync(connection,
            "INSERT INTO events (\"Id\", \"CategoryId\", \"Slug\", \"Title\", \"CreatedAt\", \"UpdatedAt\") " +
            "VALUES (@id, @categoryId, @slug, @title, @now, @now)",
            ("id", eventId), ("categoryId", categoryId), ("slug", $"legacy-{eventId:N}"), ("title", "Legacy event"), ("now", Now));
        await ExecuteAsync(connection,
            "INSERT INTO markets (\"Id\", \"EventId\", \"Slug\", \"Title\", \"Rules\", \"Template\", \"Status\", " +
            "\"PayoutAtoms\", \"OpensAt\", \"ClosesAt\", \"BookVersion\", \"CreatedAt\", \"UpdatedAt\") " +
            "VALUES (@id, @eventId, @slug, @title, @rules, 'ManualBinary', 'Open', 10000, @opensAt, @closesAt, 0, @now, @now)",
            ("id", marketId), ("eventId", eventId), ("slug", $"legacy-{marketId:N}"), ("title", "Legacy market"),
            ("rules", "Legacy rules"), ("opensAt", Now), ("closesAt", Now.AddDays(1)), ("now", Now));
        var sortOrder = 0;
        foreach (var (slug, title) in new[] { ("yes", "Да"), ("no", "Нет") })
        {
            await ExecuteAsync(connection,
                "INSERT INTO outcomes (\"Id\", \"MarketId\", \"Slug\", \"Title\", \"InitialProbabilityBps\", \"SortOrder\") " +
                "VALUES (@id, @marketId, @slug, @title, 5000, @sortOrder)",
                ("id", Guid.NewGuid()), ("marketId", marketId), ("slug", slug), ("title", title), ("sortOrder", sortOrder));
            sortOrder++;
        }

        return (categoryId, eventId, marketId);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(Guid CategoryId, Guid EventId, Guid MarketId)> SeedLegacyMarketAsync(PredictionMarketDbContext db)
    {
        var category = Category.Create("legacy", "Legacy");
        var predictionEvent = PredictionEvent.Create(category.Id, $"legacy-{Guid.NewGuid():N}", "Legacy event", null, Now);
        var market = Market.Create(predictionEvent.Id, $"legacy-{Guid.NewGuid():N}", "Legacy market", "Legacy rules",
            MarketTemplate.ManualBinary, Now, Now.AddDays(1), Now);
        market.AddOutcome("yes", "Да", 5_000, 0);
        market.AddOutcome("no", "Нет", 5_000, 1);
        market.Open(Now);
        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (category.Id, predictionEvent.Id, market.Id);
    }

    private static async Task<(Guid ReleaseId, Guid[] MarketIds)> SeedReleaseWithMarketsAsync(
        PredictionMarketDbContext db, Guid categoryId, string externalId)
    {
        var release = NewRelease(externalId);
        var predictionEvent = PredictionEvent.Create(categoryId, $"econ-forexfactory-{externalId}", "Economic release", null, Now);
        db.Events.Add(predictionEvent);
        db.EconomicReleases.Add(release);
        var marketIds = new List<Guid>(3);
        foreach (var variant in new[] { EconomicReleaseVariant.Increase, EconomicReleaseVariant.Decrease, EconomicReleaseVariant.Unchanged })
        {
            var market = Market.Create(predictionEvent.Id,
                $"econ-forexfactory-{externalId}-{variant.ToString().ToLowerInvariant()}",
                $"{variant} market", "Rules", MarketTemplate.EconomicRelease, Now, Publish.AddMinutes(-5), Now);
            market.ConfigureEconomicRelease("forexfactory", externalId, Publish);
            market.AddOutcome("yes", "Да", 5_000, 0);
            market.AddOutcome("no", "Нет", 5_000, 1);
            market.Open(Now);
            db.Markets.Add(market);
            db.EconomicReleaseMarkets.Add(EconomicReleaseMarket.Create(release.Id, market.Id, variant, Now));
            marketIds.Add(market.Id);
        }

        release.AttachMarketGroup(predictionEvent.Id, 0.05m, Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (release.Id, marketIds.ToArray());
    }

    private sealed class EconomicCalendarDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<EconomicCalendarDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_calendar_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new EconomicCalendarDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }

            return result;
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public NpgsqlConnection OpenAdminConnection() => new(testConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_calendar_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }

            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
