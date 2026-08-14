using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class NaturalMarketConfigurationTests
{
    private const string MigrationId = "20260814101051_NaturalMarkets";
    private const string PreviousMigrationId = "20260813214041_EconomicReleaseResolvedEvidenceInvariant";

    [Fact]
    public void Natural_tables_use_the_repository_naming()
    {
        Assert.Equal("natural_earthquake_countries", Model<NaturalEarthquakeCountry>().GetTableName());
        Assert.Equal("natural_weather_cities", Model<NaturalWeatherCity>().GetTableName());
        Assert.Equal("natural_earthquake_observations", Model<NaturalEarthquakeObservation>().GetTableName());
        Assert.Equal("natural_earthquake_ingestions", Model<NaturalEarthquakeIngestion>().GetTableName());
        Assert.Equal("natural_earthquake_occurrences", Model<NaturalEarthquakeOccurrence>().GetTableName());
        Assert.Equal("natural_earthquake_markets", Model<NaturalEarthquakeMarket>().GetTableName());
        Assert.Equal("natural_weather_occurrences", Model<NaturalWeatherOccurrence>().GetTableName());
        Assert.Equal("natural_weather_markets", Model<NaturalWeatherMarket>().GetTableName());
    }

    /// <summary>The provider event id is the deduplication key, so one quake can never be counted twice.</summary>
    [Fact]
    public void One_provider_quake_can_only_exist_once()
    {
        var index = Index<NaturalEarthquakeObservation>(nameof(NaturalEarthquakeObservation.Provider),
            nameof(NaturalEarthquakeObservation.ExternalId));

        Assert.True(index.IsUnique);
    }

    /// <summary>
    /// A different boundary dataset or magnitude filter answers a different question, so it is a different ingestion
    /// rather than a reuse of an existing one.
    /// </summary>
    [Fact]
    public void An_ingestion_window_is_identified_by_its_boundary_dataset_and_magnitude_filter()
    {
        var index = Index<NaturalEarthquakeIngestion>(nameof(NaturalEarthquakeIngestion.Provider),
            nameof(NaturalEarthquakeIngestion.WindowStart), nameof(NaturalEarthquakeIngestion.GeoVersion),
            nameof(NaturalEarthquakeIngestion.MinimumMagnitude));

        Assert.True(index.IsUnique);
    }

    [Fact]
    public void One_country_month_can_only_be_traded_once()
    {
        var index = Index<NaturalEarthquakeOccurrence>(nameof(NaturalEarthquakeOccurrence.Provider),
            nameof(NaturalEarthquakeOccurrence.CountryCode), nameof(NaturalEarthquakeOccurrence.PeriodStart));

        Assert.True(index.IsUnique);
    }

    [Fact]
    public void One_city_day_can_only_be_traded_once()
    {
        var index = Index<NaturalWeatherOccurrence>(nameof(NaturalWeatherOccurrence.Provider),
            nameof(NaturalWeatherOccurrence.CityCode), nameof(NaturalWeatherOccurrence.TargetDate));

        Assert.True(index.IsUnique);
    }

    [Fact]
    public void An_occurrence_owns_at_most_one_prediction_event()
    {
        foreach (var index in new[]
                 {
                     Index<NaturalEarthquakeOccurrence>(nameof(NaturalEarthquakeOccurrence.PredictionEventId)),
                     Index<NaturalWeatherOccurrence>(nameof(NaturalWeatherOccurrence.PredictionEventId))
                 })
        {
            Assert.True(index.IsUnique);
            Assert.Equal("\"PredictionEventId\" IS NOT NULL", index.GetFilter());
        }
    }

    [Fact]
    public void An_occurrence_owns_at_most_one_market_per_question_and_a_market_belongs_to_one_occurrence()
    {
        Assert.True(Index<NaturalEarthquakeMarket>(nameof(NaturalEarthquakeMarket.OccurrenceId),
            nameof(NaturalEarthquakeMarket.Kind)).IsUnique);
        Assert.True(Index<NaturalEarthquakeMarket>(nameof(NaturalEarthquakeMarket.MarketId)).IsUnique);
        Assert.True(Index<NaturalWeatherMarket>(nameof(NaturalWeatherMarket.OccurrenceId),
            nameof(NaturalWeatherMarket.Kind)).IsUnique);
        Assert.True(Index<NaturalWeatherMarket>(nameof(NaturalWeatherMarket.MarketId)).IsUnique);
    }

    [Fact]
    public void A_resolution_belongs_to_at_most_one_natural_market_link()
    {
        foreach (var index in new[]
                 {
                     Index<NaturalEarthquakeMarket>(nameof(NaturalEarthquakeMarket.ResolutionId)),
                     Index<NaturalWeatherMarket>(nameof(NaturalWeatherMarket.ResolutionId))
                 })
        {
            Assert.True(index.IsUnique);
            Assert.Equal("\"ResolutionId\" IS NOT NULL", index.GetFilter());
        }
    }

    /// <summary>
    /// Provider readings keep their own precision, because settlement compares the unrounded value against the
    /// threshold. A coarser column would round 33.9 into a win against a 34 threshold.
    /// </summary>
    [Fact]
    public void Temperature_columns_keep_the_provider_precision()
    {
        var occurrence = Model<NaturalWeatherOccurrence>();

        foreach (var name in new[]
                 {
                     nameof(NaturalWeatherOccurrence.ForecastMaximumCelsius),
                     nameof(NaturalWeatherOccurrence.ForecastMinimumCelsius),
                     nameof(NaturalWeatherOccurrence.ActualMaximumCelsius),
                     nameof(NaturalWeatherOccurrence.ActualMinimumCelsius)
                 })
            Assert.Equal("numeric(8,4)", occurrence.FindProperty(name)!.GetColumnType());
    }

    [Fact]
    public void Coordinate_and_magnitude_columns_use_the_documented_precision()
    {
        var observation = Model<NaturalEarthquakeObservation>();

        Assert.Equal("numeric(5,2)", observation.FindProperty(nameof(NaturalEarthquakeObservation.Magnitude))!.GetColumnType());
        Assert.Equal("numeric(9,6)", observation.FindProperty(nameof(NaturalEarthquakeObservation.Latitude))!.GetColumnType());
        Assert.Equal("numeric(9,6)", observation.FindProperty(nameof(NaturalEarthquakeObservation.Longitude))!.GetColumnType());
        Assert.Equal("numeric(9,6)", Model<NaturalWeatherCity>()
            .FindProperty(nameof(NaturalWeatherCity.Latitude))!.GetColumnType());
    }

    /// <summary>Enum-backed columns are stored as strings so a payout-relevant value is readable in the database.</summary>
    [Fact]
    public void Natural_enums_are_stored_as_strings()
    {
        Assert.Equal(typeof(string), Model<NaturalEarthquakeOccurrence>()
            .FindProperty(nameof(NaturalEarthquakeOccurrence.Status))!.GetProviderClrType());
        Assert.Equal(typeof(string), Model<NaturalEarthquakeOccurrence>()
            .FindProperty(nameof(NaturalEarthquakeOccurrence.MagnitudeThresholdSource))!.GetProviderClrType());
        Assert.Equal(typeof(string), Model<NaturalWeatherOccurrence>()
            .FindProperty(nameof(NaturalWeatherOccurrence.ProbabilitySource))!.GetProviderClrType());
        Assert.Equal(typeof(string), Model<NaturalWeatherOccurrence>()
            .FindProperty(nameof(NaturalWeatherOccurrence.FallbackReason))!.GetProviderClrType());
        Assert.Equal(typeof(string), Model<NaturalEarthquakeMarket>()
            .FindProperty(nameof(NaturalEarthquakeMarket.Kind))!.GetProviderClrType());
        Assert.Equal(typeof(string), Model<NaturalWeatherMarket>()
            .FindProperty(nameof(NaturalWeatherMarket.Kind))!.GetProviderClrType());
    }

    [Fact]
    public void Immutable_evidence_and_history_are_stored_as_json()
    {
        var occurrence = Model<NaturalEarthquakeOccurrence>();

        Assert.Equal("jsonb", occurrence.FindProperty(nameof(NaturalEarthquakeOccurrence.MonthlyMaximumMagnitudesJson))!.GetColumnType());
        Assert.Equal("jsonb", occurrence.FindProperty(nameof(NaturalEarthquakeOccurrence.MonthlyCountsJson))!.GetColumnType());
        Assert.Equal("jsonb", occurrence.FindProperty(nameof(NaturalEarthquakeOccurrence.EvidenceJson))!.GetColumnType());
        Assert.Equal("jsonb", Model<NaturalWeatherOccurrence>()
            .FindProperty(nameof(NaturalWeatherOccurrence.EvidenceJson))!.GetColumnType());
    }

    /// <summary>The local target day is a calendar date, not an instant, so it is stored as a date.</summary>
    [Fact]
    public void The_weather_target_day_is_stored_as_a_calendar_date() =>
        Assert.Equal("date", Model<NaturalWeatherOccurrence>()
            .FindProperty(nameof(NaturalWeatherOccurrence.TargetDate))!.GetColumnType());

    /// <summary>
    /// Every invariant the automation depends on is also a database constraint, so a defect in a future code path
    /// cannot persist an unpublishable occurrence.
    /// </summary>
    [Fact]
    public void The_documented_check_constraints_exist()
    {
        AssertConstraints<NaturalEarthquakeOccurrence>(
            "ck_natural_earthquake_occurrences_period",
            "ck_natural_earthquake_occurrences_history",
            "ck_natural_earthquake_occurrences_thresholds",
            "ck_natural_earthquake_occurrences_probability",
            "ck_natural_earthquake_occurrences_markets",
            "ck_natural_earthquake_occurrences_resolved",
            "ck_natural_earthquake_occurrences_observation",
            "ck_natural_earthquake_occurrences_retry",
            "ck_natural_earthquake_occurrences_attempts");
        AssertConstraints<NaturalWeatherOccurrence>(
            "ck_natural_weather_occurrences_day",
            "ck_natural_weather_occurrences_thresholds",
            "ck_natural_weather_occurrences_forecast",
            "ck_natural_weather_occurrences_probability",
            "ck_natural_weather_occurrences_fallback",
            "ck_natural_weather_occurrences_markets",
            "ck_natural_weather_occurrences_actual",
            "ck_natural_weather_occurrences_resolved",
            "ck_natural_weather_occurrences_unit");
        AssertConstraints<NaturalEarthquakeIngestion>(
            "ck_natural_earthquake_ingestions_window",
            "ck_natural_earthquake_ingestions_completed",
            "ck_natural_earthquake_ingestions_retry");
        AssertConstraints<NaturalEarthquakeMarket>(
            "ck_natural_earthquake_markets_resolved",
            "ck_natural_earthquake_markets_result");
        AssertConstraints<NaturalWeatherMarket>(
            "ck_natural_weather_markets_resolved",
            "ck_natural_weather_markets_result");
        AssertConstraints<NaturalWeatherCity>(
            "ck_natural_weather_cities_latitude",
            "ck_natural_weather_cities_longitude",
            "ck_natural_weather_cities_elevation");
    }

    /// <summary>Migrations are append-only schema history, so the natural migration keeps its original id.</summary>
    [Fact]
    public void The_natural_migration_is_registered()
    {
        using var db = CreateModelOnlyContext();

        Assert.Contains(MigrationId, db.Database.GetMigrations());
    }

    /// <summary>
    /// An older binary must keep reading the existing schema during a rolling deployment, so the migration only adds
    /// tables and never touches the ones the previous release already writes.
    /// </summary>
    [Fact]
    public void The_migration_only_adds_tables()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript(PreviousMigrationId, MigrationId);

        foreach (var table in new[]
                 {
                     "natural_earthquake_countries", "natural_weather_cities", "natural_earthquake_observations",
                     "natural_earthquake_ingestions", "natural_earthquake_occurrences", "natural_earthquake_markets",
                     "natural_weather_occurrences", "natural_weather_markets"
                 })
            Assert.Contains($"CREATE TABLE {table}", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE markets", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE events", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE outcomes", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// The seed rows are part of the migration so a fresh database can open its first market without an operator, and
    /// every one of them carries the Russian locative phrase the published titles are composed from.
    /// </summary>
    [Fact]
    public void The_migration_seeds_the_coverage_the_requirement_names()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript(PreviousMigrationId, MigrationId);

        Assert.Contains("INSERT INTO natural_earthquake_countries", script, StringComparison.Ordinal);
        Assert.Contains("INSERT INTO natural_weather_cities", script, StringComparison.Ordinal);
        Assert.Contains("в Японии", script, StringComparison.Ordinal);
        // The preposition itself differs for the Philippines, which is why the whole phrase is stored.
        Assert.Contains("на Филиппинах", script, StringComparison.Ordinal);
        Assert.Contains("washington-dc", script, StringComparison.Ordinal);
        Assert.Contains("Asia/Tokyo", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rolling back would leave markets and resolutions carrying template and method values an older binary cannot
    /// deserialise, with the occurrence rows that explain them gone. That cannot be restored, so it fails closed.
    /// </summary>
    [Fact]
    public void Rolling_back_fails_closed_once_a_natural_market_is_published()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript(MigrationId, PreviousMigrationId);
        var guardIndex = script.IndexOf("Cannot roll back NaturalMarkets", StringComparison.Ordinal);
        var dropIndex = script.IndexOf("DROP TABLE", StringComparison.OrdinalIgnoreCase);

        Assert.True(guardIndex >= 0, "the rollback carries the fail-closed guard");
        Assert.True(dropIndex >= 0, "the rollback drops the natural tables");
        Assert.True(guardIndex < dropIndex, "the guard runs before anything is dropped");
        Assert.Contains("'NaturalEarthquake', 'NaturalWeather'", script, StringComparison.Ordinal);
        Assert.Contains("RAISE EXCEPTION", script, StringComparison.Ordinal);
    }

    private static IEntityType Model<TEntity>()
    {
        using var db = CreateModelOnlyContext();
        return db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(TEntity))!;
    }

    private static PredictionMarketDbContext CreateModelOnlyContext() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

    private static IIndex Index<TEntity>(params string[] properties) =>
        Model<TEntity>().GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name).SequenceEqual(properties));

    private static void AssertConstraints<TEntity>(params string[] names)
    {
        var declared = Model<TEntity>().GetCheckConstraints().Select(constraint => constraint.Name).ToArray();
        foreach (var name in names) Assert.Contains(name, declared);
    }
}
