using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for the natural-market schema. EF InMemory cannot validate unique indexes, check
/// constraints, filtered indexes, advisory locks or migration SQL, so these scenarios only run when a connection
/// string is supplied. Without <c>ConnectionStrings__Postgres</c> every test returns without asserting anything, and
/// the suite must not then be reported as lock, race or migration coverage.
/// </summary>
public sealed class PostgresNaturalMarketSchemaTests
{
    private const string PreviousMigration = "20260814091911_QuoteDisplayTicks";
    private const string NaturalMigration = "20260814101051_NaturalMarkets";
    private static readonly DateTimeOffset PeriodStart = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = PeriodStart.AddMinutes(3);
    private const decimal JapanLatitude = 35.6895m;
    private const decimal JapanLongitude = 139.69171m;

    // ---------------------------------------------------------------- migration

    /// <summary>
    /// The upgrade must preserve every published market and resolution the previous release already wrote, because a
    /// participant's economics cannot be rebuilt.
    /// </summary>
    [Fact]
    public async Task Upgrading_from_the_previous_schema_preserves_existing_market_history()
    {
        await using var database = await NaturalDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        // Seeded with raw SQL on purpose: the EF model already knows columns the old schema does not have, so an ORM
        // insert would exercise the new schema instead of the upgrade path.
        var legacy = await SeedLegacyMarketWithSqlAsync(database);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        var preserved = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == legacy.MarketId);
        Assert.Equal(MarketTemplate.ManualBinary, preserved.Template);
        Assert.Equal(2, preserved.Outcomes.Count);
        Assert.Empty(await db.NaturalEarthquakeOccurrences.AsNoTracking().ToListAsync());
        Assert.Empty(await db.NaturalWeatherOccurrences.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task The_upgrade_seeds_the_coverage_lists_the_requirement_names()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var countries = await db.NaturalEarthquakeCountries.AsNoTracking().OrderBy(x => x.SortOrder).ToListAsync();
        var cities = await db.NaturalWeatherCities.AsNoTracking().OrderBy(x => x.SortOrder).ToListAsync();

        Assert.Equal(16, countries.Count);
        Assert.All(countries, country => Assert.True(country.IsActive));
        Assert.Equal("в Японии", countries.Single(country => country.Code == "JP").LocativePhraseRu);
        Assert.Equal("на Филиппинах", countries.Single(country => country.Code == "PH").LocativePhraseRu);

        Assert.Equal(20, cities.Count);
        // The first release activates exactly four cities; the rest exist so an operator can switch one on.
        Assert.Equal(["beijing", "washington-dc", "tokyo", "berlin"],
            cities.Where(city => city.IsActive).Select(city => city.Code));
        Assert.All(cities, city => Assert.False(string.IsNullOrWhiteSpace(city.LocativePhraseRu)));
        // Every seeded time zone has to be resolvable, otherwise activating the city could never open a market.
        Assert.All(cities, city => TimeZoneInfo.FindSystemTimeZoneById(city.TimeZoneId));
    }

    /// <summary>Re-applying the seed on a fresh database must produce byte-identical rows.</summary>
    [Fact]
    public async Task The_seed_is_deterministic_across_databases()
    {
        await using var first = await NaturalDatabase.TryCreateAsync();
        if (first is null) return;
        await using var second = await NaturalDatabase.TryCreateAsync();
        if (second is null) return;
        await using var firstDb = first.CreateDbContext();
        await using var secondDb = second.CreateDbContext();

        var firstCities = await firstDb.NaturalWeatherCities.AsNoTracking().OrderBy(x => x.Code)
            .Select(x => new { x.Id, x.Code, x.Latitude, x.Longitude, x.Elevation, x.TimeZoneId, x.IsActive }).ToListAsync();
        var secondCities = await secondDb.NaturalWeatherCities.AsNoTracking().OrderBy(x => x.Code)
            .Select(x => new { x.Id, x.Code, x.Latitude, x.Longitude, x.Elevation, x.TimeZoneId, x.IsActive }).ToListAsync();

        Assert.Equal(firstCities, secondCities);
    }

    /// <summary>
    /// Rolling back after a natural market has been published would strand its economics, so the migration refuses
    /// rather than dropping the occurrence rows that explain it.
    /// </summary>
    [Fact]
    public async Task Rolling_back_fails_closed_once_a_natural_market_exists()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        await CreateOccurrenceAsync(db, database, new FixedClock(Now));
        // The fixture administrator exists only in admin_accounts, which the later tenancy rollback refuses on its own
        // (ADR 0004). It is not referenced by any history here, so removing it isolates the natural-market guard.
        await db.Database.ExecuteSqlRawAsync("DELETE FROM admin_accounts");

        var failure = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(PreviousMigration));

        Assert.Contains("Cannot roll back NaturalMarkets", failure.MessageText, StringComparison.Ordinal);
        db.ChangeTracker.Clear();
        // Nothing was dropped: the schema and the published markets are intact.
        Assert.Equal(2, await db.Markets.CountAsync());
        Assert.Equal(1, await db.NaturalEarthquakeOccurrences.CountAsync());
    }

    [Fact]
    public async Task Rolling_back_an_untouched_schema_succeeds_and_the_upgrade_reapplies()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        await using (var connection = database.OpenConnection())
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT to_regclass('natural_weather_cities')::text", connection);
            Assert.Null(await command.ExecuteScalarAsync() as string);
        }

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(20, await db.NaturalWeatherCities.CountAsync());
    }

    // ---------------------------------------------------------------- schema invariants

    [Fact]
    public async Task The_new_template_and_resolution_method_round_trip_as_strings()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        await CreateOccurrenceAsync(db, database, new FixedClock(Now));

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT DISTINCT \"Template\" FROM markets WHERE \"Template\" LIKE 'Natural%'", connection);
        Assert.Equal("NaturalEarthquake", (string?)await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task One_country_month_can_only_be_stored_once()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        var first = await CreateOccurrenceAsync(db, database, new FixedClock(Now));

        db.ChangeTracker.Clear();
        var duplicateEvent = PredictionEvent.Create(first.CategoryId, "natural-eq-usgs-jp-202604-duplicate",
            "Дубликат", null, Now);
        db.Events.Add(duplicateEvent);
        var duplicate = NaturalEarthquakeOccurrence.Create("usgs", "JP", PeriodStart, PeriodEnd, 7, 8, 4_167, 4_167,
            5_000, 5_000, NaturalThresholdSource.History, NaturalThresholdSource.History, PeriodStart.AddMonths(-24),
            PeriodStart, 24, 3.0m, NaturalCountryLocator.Shared.GeoVersion, "[7.2]", "[8]", Now);
        duplicate.AttachMarketGroup(duplicateEvent.Id, Now);
        db.NaturalEarthquakeOccurrences.Add(duplicate);

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Catalogue_precision_and_withdrawal_survive_a_postgres_reload()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var eventTime = PeriodStart.AddDays(1);
        var quake = NaturalEarthquakeObservation.Create("usgs", "near-threshold", "JP", eventTime,
            5.999m, JapanLatitude, JapanLongitude, null, null, eventTime, NaturalCountryLocator.Shared.GeoVersion, eventTime);
        db.NaturalEarthquakeObservations.Add(quake);
        db.NaturalEarthquakeIngestions.Add(NaturalEarthquakeIngestion.Create("usgs", PeriodStart, PeriodEnd,
            3.005m, NaturalCountryLocator.Shared.GeoVersion, eventTime));
        quake.Withdraw(eventTime.AddHours(1));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var stored = await db.NaturalEarthquakeObservations.AsNoTracking().SingleAsync();
        Assert.Equal(3.005m, (await db.NaturalEarthquakeIngestions.AsNoTracking().SingleAsync()).MinimumMagnitude);
        Assert.Equal(5.999m, stored.Magnitude);
        Assert.Equal(eventTime.AddHours(1), stored.WithdrawnAt);
    }

    [Fact]
    public async Task One_provider_quake_can_only_be_stored_once()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        db.NaturalEarthquakeObservations.Add(NaturalEarthquakeObservation.Create("usgs", "us7000abcd", "JP",
            PeriodStart.AddDays(1), 5.4m, JapanLatitude, JapanLongitude, 10m, "test", Now,
            NaturalCountryLocator.Shared.GeoVersion, Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        db.NaturalEarthquakeObservations.Add(NaturalEarthquakeObservation.Create("usgs", "us7000abcd", "JP",
            PeriodStart.AddDays(2), 6.4m, JapanLatitude, JapanLongitude, 10m, "test", Now,
            NaturalCountryLocator.Shared.GeoVersion, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>
    /// The database refuses a resolved occurrence without its evidence even if a future code path forgets to write it,
    /// so a payout can never rest on an unexplained result.
    /// </summary>
    [Fact]
    public async Task The_database_refuses_a_resolved_occurrence_without_evidence()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        var occurrence = await CreateOccurrenceAsync(db, database, new FixedClock(Now));

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE natural_earthquake_occurrences
            SET "Status" = 'Resolved', "MagnitudeResult" = true, "CountResult" = true
            WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", occurrence.OccurrenceId);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("ck_natural_earthquake_occurrences_resolved", failure.ConstraintName);
    }

    [Fact]
    public async Task The_database_refuses_a_fallback_probability_without_its_reason()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        var predictionEvent = PredictionEvent.Create(
            (await db.Categories.AsNoTracking().FirstAsync()).Id, "natural-wx-openmeteo-tokyo-20260805", "Температура", null, Now);
        db.Events.Add(predictionEvent);
        var occurrence = NaturalWeatherOccurrence.Create("openmeteo", "tokyo", new DateOnly(2026, 8, 5), "Asia/Tokyo",
            new DateTimeOffset(2026, 8, 4, 15, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.Zero),
            JapanLatitude, JapanLongitude, 44m, "celsius", "land", "gfs_seamless", 33.6m, 24.4m, 34, 24, 6_000, 6_000,
            3_000, 3_000, NaturalProbabilitySource.Fallback, NaturalFallbackReason.EnsembleUnavailable, "unreachable",
            0, null, null, Now);
        occurrence.AttachMarketGroup(predictionEvent.Id, Now);
        db.NaturalWeatherOccurrences.Add(occurrence);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE natural_weather_occurrences SET \"FallbackReason\" = 'None' WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", occurrence.Id);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("ck_natural_weather_occurrences_fallback", failure.ConstraintName);
    }

    [Fact]
    public async Task The_database_refuses_history_that_overlaps_the_traded_period()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedPlatformAsync(db);
        var occurrence = await CreateOccurrenceAsync(db, database, new FixedClock(Now));

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE natural_earthquake_occurrences SET \"HistoryEnd\" = \"PeriodEnd\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", occurrence.OccurrenceId);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("ck_natural_earthquake_occurrences_history", failure.ConstraintName);
    }

    // ---------------------------------------------------------------- concurrency

    /// <summary>
    /// Both workers finish their close pass before provisioning. Hold the existing maker row until both reach it,
    /// forcing the competing creation transactions to overlap instead of relying on scheduler timing.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Two_concurrent_market_cycles_open_the_month_exactly_once(bool creationGraceElapsed, bool deactivate)
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var seedDb = database.CreateDbContext();
        await SeedPlatformAsync(seedDb);
        await IngestHistoryAsync(database);

        await using var firstDb = database.CreateDbContext("natural-first");
        await using var secondDb = database.CreateDbContext("natural-second");
        var clock = new MutableClock(Now);
        var catalogue = new StubCatalogue { Readings = HistoryReadings() };
        var logger = new ProvisioningLogger();
        await using var blocker = database.OpenConnection();
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand(
                         "SELECT \"Id\" FROM wallet_accounts WHERE \"Kind\" = 'SystemMarketMaker' FOR UPDATE",
                         blocker, transaction))
            await command.ExecuteScalarAsync();

        Task<NaturalEarthquakeCycleResult> first;
        Task<NaturalEarthquakeCycleResult> second;
        try
        {
            first = CreateService(firstDb, catalogue, clock, logger: logger).RunMarketCycleAsync();
            Assert.True(await WaitForDatabaseLockAsync(database, "natural-first", "%SystemMarketMaker%"), "First cycle did not reach the maker lock.");
            second = CreateService(secondDb, catalogue, clock, logger: logger).RunMarketCycleAsync();
            Assert.True(await WaitForDatabaseLockAsync(database, "natural-second", "%SystemMarketMaker%"), "Second cycle did not reach the maker lock.");
            if (creationGraceElapsed) clock.Set(PeriodStart.AddHours(6));
            if (deactivate) await seedDb.NaturalEarthquakeCountries.ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, false));
        }
        finally
        {
            await transaction.RollbackAsync();
        }
        var results = await Task.WhenAll(first, second);

        var expectedOccurrences = creationGraceElapsed || deactivate ? 0 : 1;
        Assert.Equal(expectedOccurrences, results.Sum(result => result.OccurrencesCreated));
        Assert.True(results.Sum(result => result.Failed) == 0,
            string.Join(Environment.NewLine, logger.Errors.Select(exception => exception.ToString())));
        seedDb.ChangeTracker.Clear();
        Assert.Equal(expectedOccurrences, await seedDb.NaturalEarthquakeOccurrences.CountAsync());
        Assert.Equal(expectedOccurrences, await seedDb.Events.CountAsync());
        Assert.Equal(2 * expectedOccurrences, await seedDb.Markets.CountAsync());
        Assert.Equal(2 * expectedOccurrences, await seedDb.OutboxMessages.CountAsync(x => x.Type == "market.created"));
    }

    [Fact]
    public async Task Weather_creation_waits_for_concurrent_city_deactivation_and_skips_publication()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var admin = database.CreateDbContext();
        await SeedPlatformAsync(admin);
        await admin.NaturalWeatherCities.Where(c => c.Code != "tokyo").ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, false));
        await using var update = await admin.Database.BeginTransactionAsync();
        await admin.NaturalWeatherCities.Where(c => c.Code == "tokyo").ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, false));
        await using var worker = database.CreateDbContext("weather-coverage");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["NaturalWeather:Enabled"] = "true" }).Build();
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 4, 3, 0, 0, TimeSpan.Zero));
        var orders = new EfOrderCommandService(worker, new OrderMatchingEngine(), clock, config);
        var pending = new EfNaturalWeatherAutomationService(worker, orders, new MockNaturalWeatherProvider(),
            config, clock, NullLogger<EfNaturalWeatherAutomationService>.Instance).RunMarketCycleAsync();
        var waited = await WaitForDatabaseLockAsync(database, "weather-coverage", "%natural_weather_cities%FOR SHARE%");
        await update.CommitAsync();
        var result = await pending;
        Assert.True(waited, "The publisher must lock the coverage row until its transaction completes.");
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Empty(await admin.NaturalWeatherOccurrences.AsNoTracking().ToListAsync());
    }

    /// <summary>Two concurrent ingestion cycles must not double-count a quake.</summary>
    [Fact]
    public async Task Two_concurrent_ingestion_cycles_store_each_quake_once()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var seedDb = database.CreateDbContext();
        await SeedPlatformAsync(seedDb);

        await using var firstDb = database.CreateDbContext("natural-ingest-first");
        await using var secondDb = database.CreateDbContext("natural-ingest-second");
        var clock = new FixedClock(Now);
        var catalogue = new StubCatalogue { Readings = HistoryReadings() };

        await Task.WhenAll(
            CreateService(firstDb, catalogue, clock).RunIngestionCycleAsync(),
            CreateService(secondDb, catalogue, clock).RunIngestionCycleAsync());

        seedDb.ChangeTracker.Clear();
        var stored = await seedDb.NaturalEarthquakeObservations.AsNoTracking().Select(x => x.ExternalId).ToListAsync();
        Assert.Equal(stored.Count, stored.Distinct().Count());
    }

    /// <summary>
    /// Two concurrent resolution passes must not create two resolutions for the same market. The occurrence row lock
    /// and the per-market advisory lock together make exactly one of them win.
    /// </summary>
    [Fact]
    public async Task Two_concurrent_resolution_passes_resolve_each_market_once()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var seedDb = database.CreateDbContext();
        await SeedPlatformAsync(seedDb);
        await IngestHistoryAsync(database);
        var clock = new MutableClock(Now);
        await using (var provisionDb = database.CreateDbContext())
        {
            var created = await CreateService(provisionDb, new StubCatalogue { Readings = HistoryReadings() }, clock)
                .RunMarketCycleAsync();
            Assert.Equal(1, created.OccurrencesCreated);
        }

        clock.Set(PeriodEnd.AddHours(7));
        await using (var closeDb = database.CreateDbContext())
        {
            var closed = await CreateService(closeDb, new StubCatalogue { Readings = HistoryReadings() }, clock)
                .RunMarketCycleAsync();
            Assert.Equal(2, closed.MarketsClosed);
        }

        clock.Set(PeriodEnd.AddHours(13));
        await using var firstDb = database.CreateDbContext("natural-resolve-first");
        await using var secondDb = database.CreateDbContext("natural-resolve-second");
        var catalogue = new StubCatalogue { Readings = HistoryReadings() };

        var results = await Task.WhenAll(
            CreateService(firstDb, catalogue, clock).RunMarketCycleAsync(),
            CreateService(secondDb, catalogue, clock).RunMarketCycleAsync());

        Assert.Equal(1, results.Sum(result => result.OccurrencesResolved));
        seedDb.ChangeTracker.Clear();
        Assert.Equal(2, await seedDb.MarketResolutions.CountAsync());
        Assert.Equal(1, await seedDb.NaturalEarthquakeOccurrences
            .CountAsync(x => x.Status == NaturalOccurrenceStatus.Resolved));
    }

    /// <summary>
    /// Two overlapping market cycles share no advisory lock once the close pass has finished. The occurrence row lock
    /// is what keeps the first recorded trigger from being rewritten.
    /// </summary>
    [Fact]
    public async Task Two_concurrent_condition_passes_record_the_first_trigger_once()
    {
        await using var database = await NaturalDatabase.TryCreateAsync();
        if (database is null) return;
        await using var seedDb = database.CreateDbContext();
        await SeedPlatformAsync(seedDb);
        await IngestHistoryAsync(database);
        var clock = new MutableClock(Now);
        var history = HistoryReadings();
        await using (var provisionDb = database.CreateDbContext())
        {
            var created = await CreateService(provisionDb, new StubCatalogue { Readings = history }, clock)
                .RunMarketCycleAsync();
            Assert.Equal(1, created.OccurrencesCreated);
        }

        var triggerAt = PeriodStart.AddDays(4);
        var catalogue = new StubCatalogue
        {
            Readings = [.. history, new NaturalEarthquakeReading(
                "us-trigger", triggerAt, 7.4m, JapanLatitude, JapanLongitude, 10m, "test", triggerAt)]
        };
        clock.Set(PeriodStart.AddDays(5));
        await using (var ingestDb = database.CreateDbContext())
        {
            await CreateService(ingestDb, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40")))
                .RunIngestionCycleAsync();
        }

        await using var firstDb = database.CreateDbContext("natural-condition-first");
        await using var secondDb = database.CreateDbContext("natural-condition-second");
        var results = await Task.WhenAll(
            CreateService(firstDb, catalogue, clock).RunMarketCycleAsync(),
            CreateService(secondDb, catalogue, clock).RunMarketCycleAsync());

        Assert.Equal(1, results.Sum(result => result.ConditionsMet));
        Assert.Equal(0, results.Sum(result => result.Failed));
        seedDb.ChangeTracker.Clear();
        var occurrence = await seedDb.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(triggerAt, occurrence.MagnitudeConditionMetAt);
        Assert.Equal("us-trigger", occurrence.MagnitudeTriggerEventId);
        Assert.Null(occurrence.CountConditionMetAt);
        Assert.NotEqual(NaturalOccurrenceStatus.Resolved, occurrence.Status);
    }

    [Fact]
    public async Task Group_review_upgrades_a_stalled_occurrence_and_serializes_repeated_confirmation()
    {
        const string previous = "20261123142009_AuditFollowup";
        await using var database = await NaturalDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(previous);
        await SeedPlatformAsync(db);
        var fixture = await CreateOccurrenceAsync(db, database, new FixedClock(Now));
        var clock = new FixedClock(PeriodEnd.AddHours(13));
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync(o => o.Id == fixture.OccurrenceId);
        occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude, Now, "withdrawn", Now);
        occurrence.MarkStalled(clock.GetUtcNow());
        var markets = await db.Markets.OrderBy(m => m.Id).ToListAsync();
        foreach (var sibling in markets) { sibling.BeginClosing(PeriodEnd); sibling.CompleteClosing(PeriodEnd); }
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Equal("withdrawn", (await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync()).MagnitudeTriggerEventId);
        var proposer = await db.AdminAccounts.Select(a => a.Id).SingleAsync();
        var confirmer = TestAdmins.Platform("review@premarex.test", "Reviewer", Now);
        confirmer.SetPasswordHash("test-password-hash", Now);
        db.Add(confirmer);
        await db.SaveChangesAsync();
        var catalogue = new StubCatalogue { Readings = HistoryReadings() };
        var reviews = new EfGroupResolutionReviewService(db, CreateService(db, catalogue, clock), clock);
        var id = await reviews.ProposeAsync(markets[0].Id, new GroupReviewRequest("Verified full period after withdrawal"), proposer, default);
        var safety = await db.PlatformSafetyStates.SingleAsync();
        safety.StopForReconciliationDrift(markets[0].Id, ["test"], clock.GetUtcNow());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => reviews.ConfirmAsync(markets[0].Id, id, confirmer.Id, default));
        Assert.Empty(await db.MarketResolutions.ToListAsync());
        safety = await db.PlatformSafetyStates.SingleAsync();
        safety.Recover(proposer, "Issue reconciled", clock.GetUtcNow());
        await db.SaveChangesAsync();

        await using var first = database.CreateDbContext();
        await using var second = database.CreateDbContext();
        await Task.WhenAll(new EfGroupResolutionReviewService(first, CreateService(first, catalogue, clock), clock)
                .ConfirmAsync(markets[0].Id, id, confirmer.Id, default),
            new EfGroupResolutionReviewService(second, CreateService(second, catalogue, clock), clock)
                .ConfirmAsync(markets[1].Id, id, confirmer.Id, default));
        Assert.Equal(2, await db.MarketResolutions.CountAsync());
        Assert.Equal(1, await db.Set<GroupResolutionReview>().CountAsync(r => r.ConfirmedBy == confirmer.Id));
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(previous));
        Assert.Contains("Cannot downgrade while immutable", blocked.MessageText);
        Assert.Equal(2, await db.MarketResolutions.CountAsync());
    }

    // ---------------------------------------------------------------- fixtures

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db)
    {
        if (await db.AdminAccounts.AnyAsync()) return;
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Now);
        // PostgreSQL requires a credential on every local account, which the in-memory provider does not enforce.
        admin.SetPasswordHash("test-password-hash", Now);
        db.AdminAccounts.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", Now));
        if (!await db.PlatformSafetyStates.AnyAsync())
            db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(Now));
        if (!await db.Categories.AnyAsync())
            db.Categories.Add(Category.Create("crypto", "Криптовалюты"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed record OccurrenceFixture(Guid OccurrenceId, Guid CategoryId);

    private static async Task<OccurrenceFixture> CreateOccurrenceAsync(
        PredictionMarketDbContext db,
        NaturalDatabase database,
        TimeProvider clock)
    {
        await IngestHistoryAsync(database);
        await using var provisionDb = database.CreateDbContext();
        var result = await CreateService(provisionDb, new StubCatalogue { Readings = HistoryReadings() }, clock)
            .RunMarketCycleAsync();
        Assert.Equal(1, result.OccurrencesCreated);
        db.ChangeTracker.Clear();
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync();
        var predictionEvent = await db.Events.AsNoTracking().SingleAsync(x => x.Id == occurrence.PredictionEventId);
        return new OccurrenceFixture(occurrence.Id, predictionEvent.CategoryId);
    }

    private static async Task IngestHistoryAsync(NaturalDatabase database)
    {
        await using var db = database.CreateDbContext();
        var result = await CreateService(db, new StubCatalogue { Readings = HistoryReadings() }, new FixedClock(Now),
            Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        Assert.Equal(0, result.Failed);
    }

    /// <summary>
    /// Twenty-four preceding months, each with eight quakes whose strongest reaches 6.4, so the medians are a magnitude
    /// of 6 and a count of 8.
    /// </summary>
    private static IReadOnlyList<NaturalEarthquakeReading> HistoryReadings()
    {
        var readings = new List<NaturalEarthquakeReading>();
        for (var monthOffset = -24; monthOffset < 0; monthOffset++)
        {
            var monthStart = PeriodStart.AddMonths(monthOffset);
            for (var index = 0; index < 8; index++)
                readings.Add(new NaturalEarthquakeReading(
                    $"us-{monthStart:yyyyMM}-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                    monthStart.AddDays(index + 1), index == 0 ? 6.4m : 3.5m, JapanLatitude, JapanLongitude, 10m, "test",
                    monthStart.AddDays(index + 1)));
        }

        return readings;
    }

    private static IConfiguration Settings(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["NaturalEarthquake:Enabled"] = "true",
            ["NaturalEarthquake:MinimumMagnitude"] = "3.0",
            ["NaturalEarthquake:CreationGraceMinutes"] = "360",
            ["NaturalEarthquake:FinalSettlementDelayMinutes"] = "720",
            ["NaturalEarthquake:MaxWindowsPerCycle"] = "40"
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EfNaturalEarthquakeAutomationService CreateService(
        PredictionMarketDbContext db,
        INaturalEarthquakeProvider catalogue,
        TimeProvider clock,
        IConfiguration? configuration = null,
        ILogger<EfNaturalEarthquakeAutomationService>? logger = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            catalogue, NaturalCountryLocator.Shared, configuration ?? Settings(), clock,
            logger ?? NullLogger<EfNaturalEarthquakeAutomationService>.Instance);

    private sealed class ProvisioningLogger : ILogger<EfNaturalEarthquakeAutomationService>
    {
        public ConcurrentQueue<Exception> Errors { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Errors.Enqueue(exception);
        }
    }

    private static async Task<bool> WaitForDatabaseLockAsync(NaturalDatabase database, string applicationName, string queryPattern)
    {
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND application_name = @application_name
                  AND wait_event_type = 'Lock' AND query LIKE @query_pattern)
            """, connection);
        command.Parameters.AddWithValue("application_name", applicationName);
        command.Parameters.AddWithValue("query_pattern", queryPattern);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if ((bool)(await command.ExecuteScalarAsync())!) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private sealed record LegacyMarket(Guid CategoryId, Guid EventId, Guid MarketId);

    private static async Task<LegacyMarket> SeedLegacyMarketWithSqlAsync(NaturalDatabase database)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO categories ("Id", "Slug", "Title", "IsActive", "SortOrder")
            VALUES (@categoryId, 'legacy', 'Наследие', true, 0);
            INSERT INTO events ("Id", "CategoryId", "Slug", "Title", "CreatedAt", "UpdatedAt", "Grouping")
            VALUES (@eventId, @categoryId, 'legacy-event', 'Наследие', @now, @now, 'None');
            INSERT INTO markets ("Id", "EventId", "Slug", "Title", "Rules", "Template", "Status", "PayoutAtoms",
                                 "OpensAt", "ClosesAt", "BookVersion", "CreatedAt", "UpdatedAt")
            VALUES (@marketId, @eventId, 'legacy-market', 'Наследие', 'Правила', 'ManualBinary', 'Open', 10000,
                    @now, @closesAt, 0, @now, @now);
            INSERT INTO outcomes ("Id", "MarketId", "Slug", "Title", "InitialProbabilityBps", "SortOrder")
            VALUES (gen_random_uuid(), @marketId, 'yes', 'Да', 5000, 0),
                   (gen_random_uuid(), @marketId, 'no', 'Нет', 5000, 1);
            """, connection);
        command.Parameters.AddWithValue("categoryId", categoryId);
        command.Parameters.AddWithValue("eventId", eventId);
        command.Parameters.AddWithValue("marketId", marketId);
        command.Parameters.AddWithValue("now", Now);
        command.Parameters.AddWithValue("closesAt", PeriodEnd);
        await command.ExecuteNonQueryAsync();
        return new LegacyMarket(categoryId, eventId, marketId);
    }

    private sealed class StubCatalogue : INaturalEarthquakeProvider
    {
        public string Name => "usgs";
        public IReadOnlyList<NaturalEarthquakeReading> Readings { get; set; } = [];

        public Task<NaturalEarthquakeFetchResult> FetchWindowAsync(DateTimeOffset startInclusive,
            DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default) =>
            Task.FromResult(Slice(startInclusive, endExclusive, minimumMagnitude, null));

        public Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(DateTimeOffset startInclusive,
            DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default) =>
            Task.FromResult(Slice(startInclusive, endExclusive, minimumMagnitude, "mock://verification"));

        private NaturalEarthquakeFetchResult Slice(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
            decimal minimumMagnitude, string? verificationUrl) =>
            NaturalEarthquakeFetchResult.Available(
                Readings.Where(reading => reading.OccurredAt >= startInclusive && reading.OccurredAt < endExclusive &&
                                          reading.Magnitude >= minimumMagnitude)
                    .OrderBy(reading => reading.OccurredAt).ToArray(), "mock://primary", verificationUrl);
    }

    private sealed class NaturalDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<NaturalDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_natural_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new NaturalDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }

            return result;
        }

        public PredictionMarketDbContext CreateDbContext(string? applicationName = null)
        {
            var connectionString = string.IsNullOrWhiteSpace(applicationName)
                ? testConnectionString
                : new NpgsqlConnectionStringBuilder(testConnectionString) { ApplicationName = applicationName }.ConnectionString;
            return new PredictionMarketDbContext(
                new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);
        }

        public NpgsqlConnection OpenConnection() => new(testConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_natural_", StringComparison.Ordinal)) return;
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
