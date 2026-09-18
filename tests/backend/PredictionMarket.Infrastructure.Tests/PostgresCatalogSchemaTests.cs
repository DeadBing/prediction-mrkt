using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for the optional subcategory catalog. EF InMemory cannot validate unique indexes,
/// composite foreign keys or migration SQL, so these scenarios only run when a connection string is supplied.
/// </summary>
public sealed class PostgresCatalogSchemaTests
{
    private const string PreviousMigration = "20260911110508_FootballOddsMarkets";
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Upgrading_from_the_previous_schema_keeps_existing_events_without_a_subcategory()
    {
        await using var database = await CatalogDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        var legacy = await SeedLegacyEventWithSqlAsync(database);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        var preserved = await db.Events.AsNoTracking().SingleAsync(row => row.Id == legacy.EventId);
        Assert.Equal(legacy.CategoryId, preserved.CategoryId);
        Assert.Null(preserved.SubcategoryId);
        Assert.Equal("legacy-catalog-event", preserved.Slug);
        Assert.True(await db.Subcategories.AsNoTracking().CountAsync() == 0);
    }

    [Fact]
    public async Task A_fresh_database_creates_the_subcategory_table_and_rejects_a_cross_category_assignment()
    {
        await using var database = await CatalogDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using (var exists = new NpgsqlCommand("SELECT to_regclass('public.subcategories') IS NOT NULL", connection))
            Assert.True((bool)(await exists.ExecuteScalarAsync())!);

        var natural = Category.CreateFromTitle("Natural");
        var sports = Category.CreateFromTitle("Sports");
        var weather = Subcategory.CreateFromTitle(natural.Id, "Weather");
        db.Categories.AddRange(natural, sports);
        db.Subcategories.Add(weather);
        await db.SaveChangesAsync();

        db.Events.Add(PredictionEvent.Create(sports.Id, "mci-liv", "Manchester City vs Liverpool", null, Now, weather.Id));
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.IsType<PostgresException>(failure.InnerException);
    }

    [Fact]
    public async Task Category_and_subcategory_slugs_are_unique_in_their_scope()
    {
        await using var database = await CatalogDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var first = Category.CreateFromTitle("Sports");
        var second = Category.CreateFromTitle("Politics");
        db.Categories.AddRange(first, second);
        await db.SaveChangesAsync();

        db.Categories.Add(Category.Create("sports", "Спорт"));
        var categoryClash = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("IX_categories_Slug", categoryClash.InnerException?.Message ?? "", StringComparison.Ordinal);

        db.ChangeTracker.Clear();
        var weather = Subcategory.CreateFromTitle(first.Id, "Weather");
        var sibling = Subcategory.CreateFromTitle(second.Id, "Weather");
        db.Subcategories.AddRange(weather, sibling);
        await db.SaveChangesAsync();

        db.Subcategories.Add(Subcategory.Create(first.Id, "weather", "Погода"));
        var subcategoryClash = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("IX_subcategories_CategoryId_Slug", subcategoryClash.InnerException?.Message ?? "", StringComparison.Ordinal);
    }

    private static async Task<(Guid CategoryId, Guid EventId)> SeedLegacyEventWithSqlAsync(CatalogDatabase database)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO categories ("Id", "Slug", "Title", "IsActive", "SortOrder")
            VALUES (@categoryId, 'legacy-sports', 'Sports', TRUE, 0);
            INSERT INTO events ("Id", "CategoryId", "Slug", "Title", "Description", "ImageUrl", "StartsAt", "Grouping", "SeriesKey", "CreatedAt", "UpdatedAt")
            VALUES (@eventId, @categoryId, 'legacy-catalog-event', 'Legacy event', NULL, NULL, NULL, 'None', NULL, @now, @now);
            """,
            connection);
        command.Parameters.AddWithValue("categoryId", categoryId);
        command.Parameters.AddWithValue("eventId", eventId);
        command.Parameters.AddWithValue("now", Now);
        await command.ExecuteNonQueryAsync();
        return (categoryId, eventId);
    }

    private sealed class CatalogDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<CatalogDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var name = $"prediction_market_catalog_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = name };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new CatalogDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, name);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }

            return result;
        }

        public PredictionMarketDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public NpgsqlConnection OpenConnection() => new(testConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_catalog_", StringComparison.Ordinal)) return;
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
