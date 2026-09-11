using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class FootballOddsConfigurationTests
{
    private const string MigrationId = "20260911110508_FootballOddsMarkets";
    private const string PreviousMigrationId = "20260909155530_MarketMakerRiskCapital";

    [Fact]
    public void One_provider_fixture_can_only_exist_once()
    {
        var match = Model<FootballMatch>();
        var identity = match.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(FootballMatch.Provider), nameof(FootballMatch.ExternalEventId)]));
        Assert.True(identity.IsUnique);
    }

    [Fact]
    public void One_match_owns_at_most_one_prediction_event()
    {
        var match = Model<FootballMatch>();
        var eventIndex = match.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(FootballMatch.PredictionEventId)]));
        Assert.True(eventIndex.IsUnique);
        Assert.Equal("\"PredictionEventId\" IS NOT NULL", eventIndex.GetFilter());
    }

    [Fact]
    public void One_match_owns_at_most_one_market_per_variant_and_one_market_belongs_to_one_match()
    {
        var link = Model<FootballMatchMarket>();
        var variantIndex = link.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(FootballMatchMarket.MatchId), nameof(FootballMatchMarket.Variant)]));
        var marketIndex = link.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(FootballMatchMarket.MarketId)]));
        Assert.True(variantIndex.IsUnique);
        Assert.True(marketIndex.IsUnique);
    }

    [Fact]
    public void One_football_provider_has_exactly_one_sync_state_row()
    {
        var state = Model<FootballOddsSyncState>();
        var providerIndex = state.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(FootballOddsSyncState.Provider)]));
        Assert.True(providerIndex.IsUnique);
    }

    [Fact]
    public void Football_tables_use_the_repository_naming_and_column_types()
    {
        Assert.Equal("football_matches", Model<FootballMatch>().GetTableName());
        Assert.Equal("football_match_markets", Model<FootballMatchMarket>().GetTableName());
        Assert.Equal("football_leagues", Model<FootballLeague>().GetTableName());
        Assert.Equal("football_odds_sync_states", Model<FootballOddsSyncState>().GetTableName());
        Assert.Equal("football_odds_api_request_logs", Model<FootballOddsApiRequestLog>().GetTableName());
        Assert.Equal("football_odds_monthly_credit_usage", Model<FootballOddsMonthlyCreditUsage>().GetTableName());
        Assert.Equal("jsonb", Model<FootballMatch>().FindProperty(nameof(FootballMatch.EvidenceJson))!.GetColumnType());
        Assert.Equal("character varying(30)", Model<FootballMatch>().FindProperty(nameof(FootballMatch.Status))!.GetColumnType());
        Assert.Equal("character varying(20)", Model<FootballMatchMarket>().FindProperty(nameof(FootballMatchMarket.Variant))!.GetColumnType());
    }

    [Fact]
    public void The_database_refuses_a_resolved_match_without_its_evidence()
    {
        var constraints = Model<FootballMatch>().GetCheckConstraints().ToArray();
        var resolved = constraints.Single(constraint => constraint.Name == "ck_football_matches_resolved");
        Assert.Contains("\"EvidenceJson\" IS NOT NULL", resolved.Sql, StringComparison.Ordinal);
        Assert.Contains("\"HomeScore\" IS NOT NULL", resolved.Sql, StringComparison.Ordinal);
        Assert.Contains(constraints, constraint => constraint.Name == "ck_football_matches_status");
        Assert.Contains(constraints, constraint => constraint.Name == "ck_football_matches_scores");
    }

    [Fact]
    public void The_football_odds_migration_is_registered()
    {
        using var db = CreateModelOnlyContext();
        Assert.Contains(MigrationId, db.Database.GetMigrations());
    }

    [Fact]
    public void Rolling_back_the_migration_fails_closed_once_a_football_market_exists()
    {
        using var db = CreateModelOnlyContext();
        var script = db.GetService<IMigrator>().GenerateScript(MigrationId, PreviousMigrationId);
        Assert.Contains("Cannot roll back FootballOddsMarkets", script, StringComparison.Ordinal);
        Assert.Contains("Template\" = 'FootballMatch'", script, StringComparison.Ordinal);
        Assert.Contains("RAISE EXCEPTION", script, StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE football_matches IN ACCESS EXCLUSIVE MODE", script, StringComparison.Ordinal);
        var guardIndex = script.IndexOf("Cannot roll back FootballOddsMarkets", StringComparison.Ordinal);
        var dropIndex = script.IndexOf("DROP TABLE", StringComparison.OrdinalIgnoreCase);
        Assert.True(guardIndex >= 0 && dropIndex > guardIndex, "the fail-closed guard runs before any football table is dropped");
    }

    [Fact]
    public void The_migration_only_adds_tables_so_an_older_binary_keeps_reading_the_existing_schema()
    {
        using var db = CreateModelOnlyContext();
        var script = db.GetService<IMigrator>().GenerateScript(PreviousMigrationId, MigrationId);
        Assert.Contains("CREATE TABLE football_matches", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE football_match_markets", script, StringComparison.Ordinal);
        Assert.Contains("soccer_germany_bundesliga", script, StringComparison.Ordinal);
        Assert.Contains("soccer_uefa_champs_league", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE markets", script, StringComparison.Ordinal);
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
