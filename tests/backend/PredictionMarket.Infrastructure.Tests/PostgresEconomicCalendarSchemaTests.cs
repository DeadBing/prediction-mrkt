using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Trading;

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
    private const string ReferenceHealthMigration = "20260813191535_ReferenceSubscriptionHealth";
    private const string ResolvedEvidenceMigration = "20260813214041_EconomicReleaseResolvedEvidenceInvariant";
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Discovery_upgrade_recovers_the_latest_provider_day_and_preserves_frozen_markets()
    {
        const string previous = "20261128095800_GroupResolutionReviews";
        const string current = "20261128113756_EconomicCalendarDiscovery";
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(previous);
        await using var oldWriter = database.CreatePreDiscoveryCalendarContext();
        var category = Category.Create("economy", "Economy");
        oldWriter.Add(category);
        await oldWriter.SaveChangesAsync();
        var group = await SeedReleaseWithMarketsAsync(oldWriter, category.Id, "148387");
        var moved = Publish.AddDays(1);
        var note = $"Provider drift after market creation: publish time moved from {Publish:O} to {moved:O}. The frozen basis is unchanged.";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE economic_releases SET \"ProviderDriftNote\" = {note} WHERE \"Id\" = {group.ReleaseId}");
        await db.Database.MigrateAsync(current);
        db.ChangeTracker.Clear();
        var restored = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(moved, restored.ProviderPublishTime);
        Assert.Equal(Publish, restored.PublishTime);
        Assert.Equal(note, restored.ProviderDriftNote);
        Assert.All(await db.Markets.ToListAsync(), market => Assert.Equal(Publish, market.ExpectedResolutionAt));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(previous));
    }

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
    public async Task Group_close_uses_real_postgres_locks_and_commits_all_siblings()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var legacy = await SeedLegacyMarketAsync(db);
        await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");
        var clock = new FixedClock(Publish.AddMinutes(-5));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = "false",
            ["EconomicCalendar:Mode"] = "Mock"
        }).Build();
        var service = new EfEconomicCalendarAutomationService(db,
            new EfOrderCommandService(db, new OrderMatchingEngine(), clock, configuration),
            new UnusedCalendarProvider(), configuration, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance);

        var result = await service.RunMonitorCycleAsync();

        Assert.False(result.Enabled);
        Assert.True(result.LockAcquired);
        Assert.Equal(3, result.MarketsClosed);
        Assert.Equal(0, result.Failed);
        Assert.All(await db.Markets.AsNoTracking()
                .Where(market => market.Template == MarketTemplate.EconomicRelease).ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
    }

    [Fact]
    public async Task Concurrent_sync_fetches_without_advisory_locks_and_persists_one_market_group()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using (var seed = database.CreateDbContext())
            await SeedAutomationPlatformAsync(seed);

        var configuration = EconomicCalendarConfiguration("Mock");
        var provider = new CoordinatedCalendarProvider("mock",
            [new EconomicCalendarEntry("148387", "PPI m/m", "USD", "high", Publish, "0.2%", "-0.4%", null)],
            expectedDayFetches: 2);
        var first = RunSyncAsync(database, "economic-sync-io-a", provider, configuration);
        var second = RunSyncAsync(database, "economic-sync-io-b", provider, configuration);

        await provider.AllDayFetchesEntered.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(await HasGrantedAdvisoryLockAsync(database, "economic-sync-io-"));
        provider.ReleaseDayFetches();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(2, provider.DayFetches);
        Assert.Single(results, result => result.SyncRan);
        Assert.Equal(1, results.Sum(result => result.MarketGroupsCreated));
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.EconomicReleases.AsNoTracking().ToListAsync());
        Assert.Single(await verify.Events.AsNoTracking().ToListAsync());
        Assert.Equal(3, await verify.Markets.CountAsync());
        Assert.Equal(3, await verify.EconomicReleaseMarkets.CountAsync());
        var state = await verify.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.True(state.IsEpochComplete(EconomicCalendarSyncSchedule.CurrentEpoch(Now)));
        Assert.Equal(0, state.Attempts);
    }

    [Fact]
    public async Task Concurrent_monitor_fetches_without_advisory_locks_and_schedules_one_retry()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using (var seed = database.CreateDbContext())
        {
            var legacy = await SeedLegacyMarketAsync(seed);
            await SeedReleaseWithMarketsAsync(seed, legacy.CategoryId, "148387");
        }

        var configuration = EconomicCalendarConfiguration("ForexFactory");
        var provider = new CoordinatedCalendarProvider("forexfactory",
            [new EconomicCalendarEntry("148387", "PPI m/m", "USD", "high", Publish, "0.2%", "-0.4%", null)],
            expectedConfirmedFetches: 2);
        var first = RunMonitorAsync(database, "economic-monitor-io-a", provider, configuration);
        await provider.FirstConfirmedFetchEntered.WaitAsync(TimeSpan.FromSeconds(10));
        var second = RunMonitorAsync(database, "economic-monitor-io-b", provider, configuration);

        await provider.AllConfirmedFetchesEntered.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(await HasGrantedAdvisoryLockAsync(database, "economic-monitor-io-"));
        provider.ReleaseConfirmedFetches();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(2, provider.ConfirmedFetches);
        Assert.All(results, result => Assert.True(result.LockAcquired));
        Assert.Equal(3, results.Sum(result => result.MarketsClosed));
        Assert.Equal(1, results.Sum(result => result.Retried));
        await using var verify = database.CreateDbContext();
        var release = await verify.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseStatus.AwaitingActual, release.Status);
        Assert.Equal(1, release.Attempts);
        Assert.NotNull(release.NextAttemptAt);
        Assert.All(await verify.Markets.AsNoTracking()
                .Where(market => market.Template == MarketTemplate.EconomicRelease).ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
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
    public async Task A_fresh_database_refuses_a_release_that_has_every_resolution_fact_except_evidence()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var legacy = await SeedLegacyMarketAsync(db);
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");

        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE economic_releases
            SET "Status" = 'Resolved',
                "Result" = 'Up',
                "ActualValueRaw" = '0.1%',
                "ActualValueNum" = 0.1,
                "ActualObservedAt" = @observedAt,
                "ResolvedAt" = @resolvedAt,
                "EvidenceJson" = NULL
            WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", release.ReleaseId);
        command.Parameters.AddWithValue("observedAt", Publish);
        command.Parameters.AddWithValue("resolvedAt", Publish.AddSeconds(1));

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("23514", failure.SqlState);
        Assert.Equal("ck_economic_releases_resolved", failure.ConstraintName);
    }

    [Fact]
    public async Task Upgrade_backfills_release_evidence_from_three_identical_resolutions_and_rollback_preserves_it()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreatePreDiscoveryCalendarContext();
        await MigrateAsync(database, ReferenceHealthMigration);
        var legacy = await SeedLegacyMarketAsync(db);
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");
        var evidence = await ResolveReleaseWithLinkedEvidenceAsync(db, release.ReleaseId);

        await using (var connection = database.OpenAdminConnection())
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                "UPDATE economic_releases SET \"EvidenceJson\" = NULL WHERE \"Id\" = @id", ("id", release.ReleaseId));
        }

        await MigrateAsync(database, ResolvedEvidenceMigration);

        db.ChangeTracker.Clear();
        var upgraded = await db.EconomicReleases.AsNoTracking().SingleAsync(candidate => candidate.Id == release.ReleaseId);
        AssertJsonEqual(evidence, upgraded.EvidenceJson!);
        Assert.Equal(Publish, upgraded.ActualObservedAt);
        Assert.Contains(ResolvedEvidenceMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Contains("\"EvidenceJson\" IS NOT NULL", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);
        Assert.Contains("\"ActualObservedAt\" IS NOT NULL", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);

        await MigrateAsync(database, ReferenceHealthMigration);

        db.ChangeTracker.Clear();
        var rolledBack = await db.EconomicReleases.AsNoTracking().SingleAsync(candidate => candidate.Id == release.ReleaseId);
        AssertJsonEqual(evidence, rolledBack.EvidenceJson!);
        Assert.DoesNotContain(ResolvedEvidenceMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.DoesNotContain("EvidenceJson", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);
        Assert.DoesNotContain("ActualObservedAt", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upgrade_waits_for_an_old_resolution_transaction_then_completes_without_a_deadlock()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using (var setup = database.CreatePreDiscoveryCalendarContext())
        {
            await MigrateAsync(database, ReferenceHealthMigration);
            var legacy = await SeedLegacyMarketAsync(setup);
            var seeded = await SeedReleaseWithMarketsAsync(setup, legacy.CategoryId, "rolling-resolution");

            await using var oldWorker = database.CreatePreDiscoveryCalendarContext();
            await using var oldTransaction = await oldWorker.Database.BeginTransactionAsync();
            await oldWorker.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM economic_releases WHERE \"Id\" = {seeded.ReleaseId} FOR UPDATE");

            await using var observer = database.OpenAdminConnection();
            await observer.OpenAsync();
            var migration = MigrateAsync(database, ResolvedEvidenceMigration);
            await WaitForExclusiveReleaseLockAsync(observer);

            // An old worker takes ROW EXCLUSIVE on market_resolutions only after locking the release row. If the
            // migration had already locked this downstream table, the two transactions would now deadlock. The local
            // timeout makes that regression fail quickly and deterministically instead of relying on deadlock timing.
            await oldWorker.Database.ExecuteSqlRawAsync(
                "SET LOCAL lock_timeout = '5s'; LOCK TABLE market_resolutions IN ROW EXCLUSIVE MODE;");
            var evidence = await ResolveReleaseWithLinkedEvidenceAsync(oldWorker, seeded.ReleaseId);
            await oldWorker.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE economic_releases SET \"EvidenceJson\" = NULL WHERE \"Id\" = {seeded.ReleaseId}");
            await oldTransaction.CommitAsync();

            await migration.WaitAsync(TimeSpan.FromSeconds(10));

            setup.ChangeTracker.Clear();
            var upgraded = await setup.EconomicReleases.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == seeded.ReleaseId);
            AssertJsonEqual(evidence, upgraded.EvidenceJson!);
            Assert.Equal(3, await setup.MarketResolutions.CountAsync());
            Assert.Contains(ResolvedEvidenceMigration, await setup.Database.GetAppliedMigrationsAsync());
        }
    }

    [Fact]
    public async Task Upgrade_fails_closed_when_missing_release_evidence_cannot_be_proven_by_linked_history()
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreatePreDiscoveryCalendarContext();
        await MigrateAsync(database, ReferenceHealthMigration);
        var legacy = await SeedLegacyMarketAsync(db);
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, "148387");
        await ResolveReleaseWithLinkedEvidenceAsync(db, release.ReleaseId);

        await using (var connection = database.OpenAdminConnection())
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                "UPDATE economic_releases SET \"EvidenceJson\" = NULL WHERE \"Id\" = @id", ("id", release.ReleaseId));
            await ExecuteAsync(connection,
                """
                UPDATE market_resolutions
                SET "EvidenceJson" = '{"direction":"conflicting"}'::jsonb
                WHERE "Id" = (
                    SELECT "ResolutionId"
                    FROM economic_release_markets
                    WHERE "ReleaseId" = @releaseId
                    ORDER BY "MarketId"
                    LIMIT 1
                )
                """, ("releaseId", release.ReleaseId));
        }

        var failure = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(database, ResolvedEvidenceMigration));

        Assert.Equal("P0001", failure.SqlState);
        Assert.Contains("Cannot enforce resolved economic-release evidence", failure.MessageText, StringComparison.Ordinal);
        db.ChangeTracker.Clear();
        Assert.DoesNotContain(ResolvedEvidenceMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.DoesNotContain("EvidenceJson", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing-observation-time")]
    [InlineData("incomplete-linked-history")]
    public async Task Upgrade_fails_closed_when_resolved_history_lacks_required_release_evidence(
        string invalidHistory)
    {
        await using var database = await EconomicCalendarDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreatePreDiscoveryCalendarContext();
        await MigrateAsync(database, ReferenceHealthMigration);
        var legacy = await SeedLegacyMarketAsync(db);
        var externalId = invalidHistory == "missing-observation-time" ? "history-missing" : "history-incomplete";
        var release = await SeedReleaseWithMarketsAsync(db, legacy.CategoryId, externalId);
        await ResolveReleaseWithLinkedEvidenceAsync(db, release.ReleaseId);

        await using (var connection = database.OpenAdminConnection())
        {
            await connection.OpenAsync();
            if (invalidHistory == "missing-observation-time")
            {
                await ExecuteAsync(connection,
                    "UPDATE economic_releases SET \"ActualObservedAt\" = NULL WHERE \"Id\" = @id",
                    ("id", release.ReleaseId));
            }
            else
            {
                await ExecuteAsync(connection,
                    "UPDATE economic_releases SET \"EvidenceJson\" = NULL WHERE \"Id\" = @id",
                    ("id", release.ReleaseId));
                await ExecuteAsync(connection,
                    """
                    UPDATE economic_release_markets
                    SET "ResolutionId" = NULL, "ResolvedAt" = NULL
                    WHERE "Id" = (
                        SELECT "Id"
                        FROM economic_release_markets
                        WHERE "ReleaseId" = @releaseId
                        ORDER BY "MarketId"
                        LIMIT 1
                    )
                    """, ("releaseId", release.ReleaseId));
            }
        }

        var failure = await Assert.ThrowsAsync<PostgresException>(
            () => MigrateAsync(database, ResolvedEvidenceMigration));

        Assert.Equal("P0001", failure.SqlState);
        Assert.Contains("Cannot enforce resolved economic-release evidence", failure.MessageText,
            StringComparison.Ordinal);
        db.ChangeTracker.Clear();
        Assert.DoesNotContain(ResolvedEvidenceMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.DoesNotContain("EvidenceJson", await ReadResolvedConstraintAsync(database), StringComparison.Ordinal);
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

    private static async Task<string> ResolveReleaseWithLinkedEvidenceAsync(
        PredictionMarketDbContext db, Guid releaseId)
    {
        const string evidence = "{\"direction\":\"Up\",\"source\":\"linked-market-resolutions\"}";
        var release = await db.EconomicReleases.SingleAsync(candidate => candidate.Id == releaseId);
        var links = await db.EconomicReleaseMarkets.Where(link => link.ReleaseId == releaseId)
            .OrderBy(link => link.MarketId).ToListAsync();
        Assert.Equal(3, links.Count);

        release.MarkAwaitingActual(Publish);
        release.RecordActual("0.1%", 0.1m, "-0.4%", -0.4m,
            "https://calendar.test/day", "https://calendar.test/day#verification", Publish);
        release.MarkResolved(EconomicReleaseDirection.Up, evidence, Publish.AddSeconds(1));

        foreach (var link in links)
        {
            var outcomes = await db.Outcomes.Where(outcome => outcome.MarketId == link.MarketId)
                .OrderBy(outcome => outcome.SortOrder).ToListAsync();
            var winner = link.Variant == EconomicReleaseVariant.Increase
                ? outcomes.Single(outcome => outcome.Slug == "yes")
                : outcomes.Single(outcome => outcome.Slug == "no");
            var resolution = MarketResolution.Propose(link.MarketId, ResolutionMethod.EconomicRelease,
                winner.Id, Guid.NewGuid(), evidence, "https://calendar.test/day", Publish.AddSeconds(1));
            foreach (var outcome in outcomes)
                resolution.AddPayout(outcome.Id, outcome.Id == winner.Id ? MarketConstants.PayoutAtoms : 0);
            resolution.Confirm(Publish.AddSeconds(1));
            db.MarketResolutions.Add(resolution);
            link.MarkResolved(resolution.Id, Publish.AddSeconds(1));
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return evidence;
    }

    private static async Task<string> ReadResolvedConstraintAsync(EconomicCalendarDatabase database)
    {
        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT pg_get_constraintdef(oid)
            FROM pg_constraint
            WHERE conrelid = 'economic_releases'::regclass
              AND conname = 'ck_economic_releases_resolved'
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task MigrateAsync(EconomicCalendarDatabase database, string targetMigration)
    {
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(targetMigration);
    }

    private static async Task WaitForExclusiveReleaseLockAsync(NpgsqlConnection observer)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM pg_locks AS requested
                    INNER JOIN pg_stat_activity AS activity ON activity.pid = requested.pid
                    WHERE activity.datname = current_database()
                      AND requested.locktype = 'relation'
                      AND requested.relation = 'economic_releases'::regclass
                      AND requested.mode = 'ExclusiveLock'
                      AND NOT requested.granted
                )
                """, observer);
            if ((bool)(await command.ExecuteScalarAsync())!) return;
            await Task.Delay(25);
        }

        Assert.Fail("Evidence migration did not wait for the old worker's economic-release row lock.");
    }

    private static void AssertJsonEqual(string expected, string actual)
    {
        using var expectedDocument = JsonDocument.Parse(expected);
        using var actualDocument = JsonDocument.Parse(actual);
        Assert.True(JsonElement.DeepEquals(expectedDocument.RootElement, actualDocument.RootElement),
            $"Expected JSON {expected}; actual JSON {actual}.");
    }

    private static IConfiguration EconomicCalendarConfiguration(string mode) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = "true",
            ["EconomicCalendar:Mode"] = mode,
            ["EconomicCalendar:SyncHorizonDays"] = "1",
            ["EconomicCalendar:RetrySeconds"] = "60"
        }).Build();

    private static async Task SeedAutomationPlatformAsync(PredictionMarketDbContext db)
    {
        db.WalletAccounts.Add(WalletAccount.CreateSystem(
            WalletAccountKind.SystemMarketMaker, "Economic calendar test MM", Now));
        if (!await db.PlatformSafetyStates.AnyAsync())
            db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<EconomicCalendarSyncResult> RunSyncAsync(
        EconomicCalendarDatabase database,
        string applicationName,
        IEconomicCalendarProvider provider,
        IConfiguration configuration)
    {
        await using var db = database.CreateDbContext(applicationName);
        var clock = new FixedClock(Now);
        var service = new EfEconomicCalendarAutomationService(db,
            new EfOrderCommandService(db, new OrderMatchingEngine(), clock, configuration),
            provider, configuration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance);
        return await service.RunSyncCycleAsync();
    }

    private static async Task<EconomicCalendarMonitorResult> RunMonitorAsync(
        EconomicCalendarDatabase database,
        string applicationName,
        IEconomicCalendarProvider provider,
        IConfiguration configuration)
    {
        await using var db = database.CreateDbContext(applicationName);
        var clock = new FixedClock(Publish);
        var service = new EfEconomicCalendarAutomationService(db,
            new EfOrderCommandService(db, new OrderMatchingEngine(), clock, configuration),
            provider, configuration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance);
        return await service.RunMonitorCycleAsync();
    }

    private static async Task<bool> HasGrantedAdvisoryLockAsync(
        EconomicCalendarDatabase database,
        string applicationNamePrefix)
    {
        await using var connection = database.OpenAdminConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1
                FROM pg_locks AS lock
                JOIN pg_stat_activity AS activity ON activity.pid = lock.pid
                WHERE lock.locktype = 'advisory'
                  AND lock.granted
                  AND activity.datname = current_database()
                  AND activity.application_name LIKE @application_name_pattern)
            """, connection);
        command.Parameters.AddWithValue("application_name_pattern", $"{applicationNamePrefix}%");
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private sealed class UnusedCalendarProvider : IEconomicCalendarProvider
    {
        public string Name => "mock";

        public Task<EconomicCalendarFetchResult> FetchDayAsync(
            DateOnly calendarDate,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled close must not fetch the calendar.");

        public Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(
            DateOnly calendarDate,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled close must not fetch the calendar.");
    }

    private sealed class CoordinatedCalendarProvider(
        string name,
        IReadOnlyList<EconomicCalendarEntry> entries,
        int expectedDayFetches = 0,
        int expectedConfirmedFetches = 0) : IEconomicCalendarProvider
    {
        private readonly TaskCompletionSource _allDayFetchesEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseDayFetches =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstConfirmedFetchEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allConfirmedFetchesEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseConfirmedFetches =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _dayFetches;
        private int _confirmedFetches;

        public string Name { get; } = name;
        public int DayFetches => Volatile.Read(ref _dayFetches);
        public int ConfirmedFetches => Volatile.Read(ref _confirmedFetches);
        public Task AllDayFetchesEntered => _allDayFetchesEntered.Task;
        public Task FirstConfirmedFetchEntered => _firstConfirmedFetchEntered.Task;
        public Task AllConfirmedFetchesEntered => _allConfirmedFetchesEntered.Task;

        public async Task<EconomicCalendarFetchResult> FetchDayAsync(
            DateOnly calendarDate,
            CancellationToken cancellationToken = default)
        {
            if (expectedDayFetches <= 0)
                throw new InvalidOperationException("The test did not expect a discovery fetch.");
            if (Interlocked.Increment(ref _dayFetches) >= expectedDayFetches)
                _allDayFetchesEntered.TrySetResult();
            await _releaseDayFetches.Task.WaitAsync(cancellationToken);
            return Available(calendarDate);
        }

        public async Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(
            DateOnly calendarDate,
            CancellationToken cancellationToken = default)
        {
            if (expectedConfirmedFetches <= 0)
                throw new InvalidOperationException("The test did not expect a confirmed fetch.");
            var count = Interlocked.Increment(ref _confirmedFetches);
            _firstConfirmedFetchEntered.TrySetResult();
            if (count >= expectedConfirmedFetches) _allConfirmedFetchesEntered.TrySetResult();
            await _releaseConfirmedFetches.Task.WaitAsync(cancellationToken);
            return Available(calendarDate);
        }

        public void ReleaseDayFetches() => _releaseDayFetches.TrySetResult();
        public void ReleaseConfirmedFetches() => _releaseConfirmedFetches.TrySetResult();

        private EconomicCalendarFetchResult Available(DateOnly calendarDate) =>
            EconomicCalendarFetchResult.Available(
                entries.Where(entry => EconomicCalendarClock.ToProviderDate(entry.PublishTime) == calendarDate).ToArray(),
                "https://calendar.test/primary", "https://calendar.test/verification");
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

    internal sealed class EconomicCalendarDatabase(string adminConnectionString, string testConnectionString, string databaseName)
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

        public PredictionMarketDbContext CreateDbContext(string? applicationName = null)
        {
            var connectionString = string.IsNullOrWhiteSpace(applicationName)
                ? testConnectionString
                : new NpgsqlConnectionStringBuilder(testConnectionString)
                {
                    ApplicationName = applicationName
                }.ConnectionString;
            return new PredictionMarketDbContext(
                new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);
        }

        // Simulate the release and sync rows understood by workers before the discovery checkpoint migration.
        public PredictionMarketDbContext CreatePreDiscoveryCalendarContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString)
                .ReplaceService<IModelCustomizer, PreDiscoveryCalendarModel>().Options);

        private sealed class PreDiscoveryCalendarModel(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
        {
            public override void Customize(ModelBuilder model, DbContext context)
            {
                base.Customize(model, context);
                model.Entity<EconomicRelease>().Ignore(release => release.ProviderPublishTime);
                var sync = model.Entity<EconomicCalendarSyncState>();
                sync.Ignore(state => state.ScanEpoch);
                sync.Ignore(state => state.ScanStartedOn);
                sync.Ignore(state => state.ScannedDates);
                sync.Ignore(state => state.ReadableDates);
            }
        }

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
