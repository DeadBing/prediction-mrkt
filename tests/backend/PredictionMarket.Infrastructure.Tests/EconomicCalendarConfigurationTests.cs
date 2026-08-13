using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class EconomicCalendarConfigurationTests
{
    private const string MigrationId = "20260813154321_EconomicCalendarMarkets";
    private const string GroupingMigrationId = "20260813154951_EventMarketGrouping";
    private const string ReferenceHealthMigrationId = "20260813191535_ReferenceSubscriptionHealth";
    private const string ResolvedEvidenceMigrationId = "20260813214041_EconomicReleaseResolvedEvidenceInvariant";

    [Fact]
    public void One_provider_release_can_only_exist_once()
    {
        var release = Model<EconomicRelease>();

        var identity = release.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(EconomicRelease.Provider), nameof(EconomicRelease.ExternalId)]));

        Assert.True(identity.IsUnique);
    }

    [Fact]
    public void One_release_owns_at_most_one_prediction_event()
    {
        var release = Model<EconomicRelease>();

        var eventIndex = release.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(EconomicRelease.PredictionEventId)]));

        Assert.True(eventIndex.IsUnique);
        Assert.Equal("\"PredictionEventId\" IS NOT NULL", eventIndex.GetFilter());
    }

    [Fact]
    public void One_release_owns_at_most_one_market_per_variant_and_one_market_belongs_to_one_release()
    {
        var link = Model<EconomicReleaseMarket>();

        var variantIndex = link.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(EconomicReleaseMarket.ReleaseId), nameof(EconomicReleaseMarket.Variant)]));
        var marketIndex = link.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(EconomicReleaseMarket.MarketId)]));

        Assert.True(variantIndex.IsUnique);
        Assert.True(marketIndex.IsUnique);
    }

    [Fact]
    public void One_calendar_provider_has_exactly_one_sync_state_row()
    {
        var state = Model<EconomicCalendarSyncState>();

        var providerIndex = state.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(EconomicCalendarSyncState.Provider)]));

        Assert.True(providerIndex.IsUnique);
    }

    [Fact]
    public void Economic_tables_use_the_repository_naming_and_column_types()
    {
        Assert.Equal("economic_releases", Model<EconomicRelease>().GetTableName());
        Assert.Equal("economic_release_markets", Model<EconomicReleaseMarket>().GetTableName());
        Assert.Equal("economic_calendar_sync_states", Model<EconomicCalendarSyncState>().GetTableName());

        var release = Model<EconomicRelease>();
        Assert.Equal("jsonb", release.FindProperty(nameof(EconomicRelease.EvidenceJson))!.GetColumnType());
        foreach (var name in new[]
                 {
                     nameof(EconomicRelease.ForecastValueNum), nameof(EconomicRelease.PreviousValueNum),
                     nameof(EconomicRelease.ActualValueNum), nameof(EconomicRelease.ObservedPreviousValueNum),
                     nameof(EconomicRelease.EpsilonUsed)
                 })
            Assert.Equal("numeric(38,18)", release.FindProperty(name)!.GetColumnType());

        // Enums are stored as strings so an unreadable value is visible rather than a silently shifted ordinal.
        Assert.Equal("character varying(30)", release.FindProperty(nameof(EconomicRelease.Status))!.GetColumnType());
        Assert.Equal("character varying(8)", release.FindProperty(nameof(EconomicRelease.Country))!.GetColumnType());
        Assert.Equal("character varying(20)", release.FindProperty(nameof(EconomicRelease.Result))!.GetColumnType());
        Assert.Equal("character varying(20)",
            Model<EconomicReleaseMarket>().FindProperty(nameof(EconomicReleaseMarket.Variant))!.GetColumnType());

        // Drift is its own column so a retry message cannot overwrite it.
        Assert.Equal("character varying(300)", release.FindProperty(nameof(EconomicRelease.ProviderDriftNote))!.GetColumnType());
    }

    [Fact]
    public void The_database_refuses_a_resolved_release_without_its_evidence()
    {
        var constraints = Model<EconomicRelease>().GetCheckConstraints().ToArray();
        var resolved = constraints.Single(constraint => constraint.Name == "ck_economic_releases_resolved");

        Assert.Contains("\"ActualObservedAt\" IS NOT NULL", resolved.Sql, StringComparison.Ordinal);
        Assert.Contains("\"EvidenceJson\" IS NOT NULL", resolved.Sql, StringComparison.Ordinal);
        Assert.Contains(constraints, constraint => constraint.Name == "ck_economic_releases_status");
        Assert.Contains(constraints, constraint => constraint.Name == "ck_economic_releases_market_group");
        Assert.Contains(constraints, constraint => constraint.Name == "ck_economic_releases_actual");
    }

    [Fact]
    public void The_economic_calendar_migration_is_registered()
    {
        using var db = CreateModelOnlyContext();

        Assert.Contains(MigrationId, db.Database.GetMigrations());
        Assert.Contains(ResolvedEvidenceMigrationId, db.Database.GetMigrations());
    }

    [Fact]
    public void The_resolved_evidence_migration_adopts_only_matching_complete_history_and_is_rolling_compatible()
    {
        using var db = CreateModelOnlyContext();

        var upgrade = db.GetService<IMigrator>().GenerateScript(ReferenceHealthMigrationId, ResolvedEvidenceMigrationId);
        var rollback = db.GetService<IMigrator>().GenerateScript(ResolvedEvidenceMigrationId, ReferenceHealthMigrationId);

        Assert.Contains("LOCK TABLE economic_releases IN EXCLUSIVE MODE", upgrade, StringComparison.Ordinal);
        Assert.Contains("COUNT(*) = 3", upgrade, StringComparison.Ordinal);
        Assert.Contains("COUNT(DISTINCT mr.\"EvidenceJson\"::text) = 1", upgrade, StringComparison.Ordinal);
        Assert.Contains("SET \"EvidenceJson\" = linked.\"EvidenceJson\"", upgrade, StringComparison.Ordinal);
        Assert.Contains("Cannot enforce resolved economic-release evidence", upgrade, StringComparison.Ordinal);
        Assert.Contains("\"ActualObservedAt\" IS NOT NULL", upgrade, StringComparison.Ordinal);
        Assert.Contains("\"EvidenceJson\" IS NOT NULL", upgrade, StringComparison.Ordinal);

        Assert.Contains("DROP CONSTRAINT ck_economic_releases_resolved", rollback, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP COLUMN", rollback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE FROM economic_", rollback, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rolling_back_the_migration_fails_closed_once_a_release_owns_markets()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript(MigrationId, "20260813142810_TwelveDataRestObservations");

        Assert.Contains("Cannot drop the economic-calendar tables", script, StringComparison.Ordinal);
        Assert.Contains("FROM economic_release_markets", script, StringComparison.Ordinal);
        Assert.Contains("RAISE EXCEPTION", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_newest_rollback_step_fails_closed_before_anything_is_dropped()
    {
        using var db = CreateModelOnlyContext();

        // Rolling back one step at a time must not remove the grouping columns first and only then hit the guard,
        // because that leaves a schema the head binary cannot read.
        var script = db.GetService<IMigrator>().GenerateScript(GroupingMigrationId, MigrationId);
        var guardIndex = script.IndexOf("Cannot roll back the economic-calendar schema", StringComparison.Ordinal);
        var dropIndex = script.IndexOf("DROP COLUMN", StringComparison.OrdinalIgnoreCase);

        Assert.True(guardIndex >= 0, "the newest rollback step carries the fail-closed guard");
        Assert.True(dropIndex >= 0, "the newest rollback step drops the grouping columns");
        Assert.True(guardIndex < dropIndex, "the guard runs before anything is dropped");
    }

    [Fact]
    public void Both_rollback_guards_lock_the_tables_before_checking_them()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript(GroupingMigrationId, "20260813142810_TwelveDataRestObservations");

        // Without the lock a concurrent worker could insert between the check and the drop.
        Assert.Equal(2, CountOccurrences(script, "LOCK TABLE economic_releases IN ACCESS EXCLUSIVE MODE"));
        Assert.Equal(2, CountOccurrences(script, "LOCK TABLE economic_release_markets IN ACCESS EXCLUSIVE MODE"));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    [Fact]
    public void The_migration_only_adds_tables_so_an_older_binary_keeps_reading_the_existing_schema()
    {
        using var db = CreateModelOnlyContext();

        var script = db.GetService<IMigrator>().GenerateScript("20260813142810_TwelveDataRestObservations", MigrationId);

        Assert.Contains("CREATE TABLE economic_releases", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE economic_release_markets", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE economic_calendar_sync_states", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE markets", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE outcomes", script, StringComparison.Ordinal);
    }

    private static IEntityType Model<T>()
    {
        using var db = CreateModelOnlyContext();
        return db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(T))!;
    }

    private static PredictionMarketDbContext CreateModelOnlyContext() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);
}
