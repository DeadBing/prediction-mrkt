using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for the football-odds schema. EF InMemory cannot validate unique indexes, check
/// constraints, advisory locks or migration SQL, so these scenarios only run when a connection string is supplied.
/// Without <c>ConnectionStrings__Postgres</c> every test returns without asserting anything, and the suite must not
/// then be reported as lock, race or migration coverage.
/// </summary>
public sealed class PostgresFootballOddsSchemaTests
{
    private const string PreviousMigration = "20260909155530_MarketMakerRiskCapital";
    private const string FootballMigration = "20260911110508_FootballOddsMarkets";
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = new(2026, 9, 12, 16, 30, 0, TimeSpan.Zero);
    private const string ExternalId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01";

    [Fact]
    public async Task Upgrading_from_the_previous_schema_preserves_existing_market_history_and_seeds_mvp_leagues()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        // Seeded with raw SQL on purpose: the EF model already knows columns the old schema does not have, so an
        // ORM insert would exercise the new schema instead of the upgrade path.
        var legacy = await SeedLegacyMarketWithSqlAsync(database);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        var preserved = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == legacy.MarketId);
        Assert.Equal(MarketTemplate.ManualBinary, preserved.Template);
        Assert.Equal(2, preserved.Outcomes.Count);
        Assert.Equal("legacy-mm-risk-preserved", preserved.Slug);

        var leagues = await db.FootballLeagues.AsNoTracking().OrderBy(league => league.SortOrder).ToListAsync();
        Assert.Equal(2, leagues.Count);
        Assert.Equal("soccer_germany_bundesliga", leagues[0].SportKey);
        Assert.Equal("soccer_uefa_champs_league", leagues[1].SportKey);
        Assert.Empty(await db.FootballMatches.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_fresh_database_creates_the_football_tables_and_the_two_mvp_leagues()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        Assert.Equal(2, await db.FootballLeagues.CountAsync());
        Assert.False(await db.FootballMatches.AnyAsync());
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT to_regclass('public.football_matches') IS NOT NULL AND to_regclass('public.football_match_markets') IS NOT NULL",
            connection);
        Assert.True((bool)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task The_new_template_and_match_status_round_trip_as_strings()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.Resolved);

        db.ChangeTracker.Clear();
        var stored = await db.FootballMatches.AsNoTracking().SingleAsync(match => match.Id == seeded.MatchId);
        Assert.Equal(FootballMatchStatus.Resolved, stored.Status);
        Assert.Equal(FootballMatchWinner.Home, stored.Result);
        Assert.Equal(FootballProbabilitySource.ConsensusOdds, stored.ProbabilitySource);
        Assert.Equal(2, stored.HomeScore);
        Assert.Equal(1, stored.AwayScore);

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Template\" FROM markets WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", seeded.MarketIds[0]);
        Assert.Equal("FootballMatch", (string?)await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task One_provider_fixture_cannot_be_stored_twice()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        db.FootballMatches.Add(NewMatch(ExternalId));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.FootballMatches.Add(NewMatch(ExternalId));

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", (failure.InnerException as PostgresException)?.SqlState);
    }

    [Fact]
    public async Task One_match_cannot_own_two_markets_for_the_same_variant()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        db.ChangeTracker.Clear();

        var spare = Market.Create(seeded.PredictionEventId, $"fb-spare-{ExternalId}", "Spare", "Rules",
            MarketTemplate.ManualBinary, Now, Kickoff, Now);
        spare.AddOutcome("yes", "Да", 5_000, 0);
        spare.AddOutcome("no", "Нет", 5_000, 1);
        db.Markets.Add(spare);
        db.FootballMatchMarkets.Add(FootballMatchMarket.Create(seeded.MatchId, spare.Id,
            FootballMatchWinner.Home, Now));

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", (failure.InnerException as PostgresException)?.SqlState);
    }

    [Fact]
    public async Task A_fresh_database_refuses_a_resolved_match_that_is_missing_its_evidence()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.AwaitingScore);

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE football_matches
            SET "Status" = 'Resolved',
                "Result" = 'Home',
                "HomeScore" = 2,
                "AwayScore" = 1,
                "ScoreObservedAt" = @observedAt,
                "ResolvedAt" = @resolvedAt,
                "EvidenceJson" = NULL
            WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", seeded.MatchId);
        command.Parameters.AddWithValue("observedAt", Kickoff.AddHours(2));
        command.Parameters.AddWithValue("resolvedAt", Kickoff.AddHours(2));

        var failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("23514", failure.SqlState);
        Assert.Equal("ck_football_matches_resolved", failure.ConstraintName);
    }

    [Fact]
    public async Task Concurrent_sync_fetches_without_holding_the_advisory_lock_and_persists_one_market_group()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using (var seed = database.CreateDbContext())
            await SeedAutomationPlatformAsync(seed);

        var configuration = FootballConfiguration();
            var provider = new CoordinatedFootballOddsProvider(
            [Fixture()], Quotes(), expectedEventFetches: 2);
        var first = RunSyncAsync(database, "football-sync-io-a", provider, configuration);
        var second = RunSyncAsync(database, "football-sync-io-b", provider, configuration);

        await provider.AllEventFetchesEntered.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(await HasGrantedAdvisoryLockAsync(database, "football-sync-io-"));
        provider.ReleaseEventFetches();
        var results = await Task.WhenAll(first, second);

        Assert.True(provider.EventFetches >= 4);
        Assert.Contains(results, result => result.SyncRan);
        Assert.Equal(1, results.Sum(result => result.MarketGroupsCreated));
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.FootballMatches.AsNoTracking().ToListAsync());
        Assert.Single(await verify.Events.AsNoTracking().ToListAsync());
        Assert.Equal(3, await verify.Markets.CountAsync(market => market.Template == MarketTemplate.FootballMatch));
        Assert.Equal(3, await verify.FootballMatchMarkets.CountAsync());
        Assert.Equal(MarketGrouping.MutuallyExclusive, (await verify.Events.AsNoTracking().SingleAsync()).Grouping);
    }

    [Fact]
    public async Task Group_close_uses_real_postgres_locks_and_commits_all_siblings()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        var clock = new FixedClock(Kickoff);
        var service = CreateService(db, new UnusedFootballOddsProvider(), clock, enabled: false);

        var result = await service.RunMonitorCycleAsync();

        Assert.False(result.Enabled);
        Assert.True(result.LockAcquired);
        Assert.Equal(3, result.MarketsClosed);
        Assert.Equal(0, result.Failed);
        Assert.All(await db.Markets.AsNoTracking()
                .Where(market => market.Template == MarketTemplate.FootballMatch).ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
        Assert.Equal(FootballMatchStatus.AwaitingScore, (await db.FootballMatches.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Concurrent_score_persistence_cannot_overwrite_a_resolved_match()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using (var seed = database.CreateDbContext())
        {
            await SeedAutomationPlatformAsync(seed);
            await SeedMatchWithMarketsAsync(seed, FootballMatchStatus.MarketsCreated);
            foreach (var market in await seed.Markets.Where(item => item.Template == MarketTemplate.FootballMatch)
                         .ToListAsync())
            {
                market.BeginClosing(Kickoff);
                market.CompleteClosing(Kickoff);
            }

            var seededMatch = await seed.FootballMatches.SingleAsync();
            seededMatch.MarkAwaitingScore(Kickoff);
            await seed.SaveChangesAsync();
        }

        var provider = new CoordinatedFootballScoreProvider();
        // The monitor lock is try-lock and is released before score I/O. Start the second worker only after
        // the first has left that lock and entered the score fetch, so both persist paths can overlap.
        var first = RunMonitorAsync(database, "football-score-io-a", provider);
        await provider.FirstScoreFetchEntered.WaitAsync(TimeSpan.FromSeconds(10));
        var second = RunMonitorAsync(database, "football-score-io-b", provider);
        await provider.AllScoreFetchesEntered.WaitAsync(TimeSpan.FromSeconds(10));
        provider.ReleaseScoreFetches();
        await Task.WhenAll(first, second);

        await using var verify = database.CreateDbContext();
        var match = await verify.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(FootballMatchStatus.Resolved, match.Status);
        Assert.NotNull(match.HomeScore);
        Assert.NotNull(match.AwayScore);
        Assert.Equal(FootballMatchResolver.Decide(match.HomeScore.Value, match.AwayScore.Value), match.Result);
        Assert.False(match.Result == FootballMatchWinner.Home && match.HomeScore == 1 && match.AwayScore == 2);
    }

    [Fact]
    public async Task Stall_cannot_overwrite_a_match_resolved_by_another_worker()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using (var seed = database.CreateDbContext())
        {
            await SeedAutomationPlatformAsync(seed);
            await SeedMatchWithMarketsAsync(seed, FootballMatchStatus.MarketsCreated);
            foreach (var market in await seed.Markets.Where(item => item.Template == MarketTemplate.FootballMatch)
                         .ToListAsync())
            {
                market.BeginClosing(Kickoff);
                market.CompleteClosing(Kickoff);
            }

            var seededMatch = await seed.FootballMatches.SingleAsync();
            seededMatch.MarkAwaitingScore(Kickoff);
            await seed.SaveChangesAsync();
        }

        var stallProvider = new IncompleteScoreProvider();
        var resolveProvider = new CompletedScoreProvider();
        var extra = new Dictionary<string, string?> { ["FootballOdds:StallAfterHours"] = "2" };
        var clock = new FixedClock(Kickoff.AddHours(2));
        // The stall worker leaves the monitor try-lock before score I/O. Start the resolver only after that
        // so both the stall write and the resolve write can contend for the match row.
        var stalling = RunMonitorAsync(database, "football-stall-io-a", stallProvider, clock, extra);
        await stallProvider.ScoreFetchEntered.WaitAsync(TimeSpan.FromSeconds(10));
        var resolving = RunMonitorAsync(database, "football-stall-io-b", resolveProvider, clock, extra);
        await Task.WhenAll(stalling, resolving);

        await using var verify = database.CreateDbContext();
        var match = await verify.FootballMatches.AsNoTracking().SingleAsync();
        if (match.Result is not null || match.ResolvedAt is not null)
        {
            Assert.Equal(FootballMatchStatus.Resolved, match.Status);
            Assert.Equal(FootballMatchWinner.Home, match.Result);
            Assert.False(match.IsActive);
        }
        else
        {
            Assert.Equal(FootballMatchStatus.Stalled, match.Status);
            Assert.Null(match.HomeScore);
            Assert.True(match.IsActive);
        }
    }

    [Fact]
    public async Task Credit_reconcile_adjusts_the_reserved_month_across_a_utc_boundary()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        var september = new DateTimeOffset(2026, 9, 30, 23, 59, 59, TimeSpan.Zero);
        var october = new DateTimeOffset(2026, 10, 1, 0, 0, 1, TimeSpan.Zero);
        var clock = new MutableClock(september);
        await using var db = database.CreateDbContext();
        var ledger = new OddsApiCreditLedger(db, clock);

        var reservation = await ledger.TryReserveAsync(2, 500);
        clock.Set(october);
        var released = await ledger.ReconcileAsync(2, 1, 500, reservation.PeriodUtc);

        Assert.True(released.Acquired);
        var usage = Assert.Single(await db.FootballOddsMonthlyCreditUsages.AsNoTracking().ToListAsync());
        Assert.Equal(2026, usage.UtcYear);
        Assert.Equal(9, usage.UtcMonth);
        Assert.Equal(1, usage.CreditsUsed);
    }

    [Fact]
    public async Task Rolling_back_the_migration_succeeds_when_no_football_market_was_published()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        db.FootballMatches.Add(NewMatch(ExternalId));
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync(PreviousMigration);

        Assert.DoesNotContain(FootballMigration, await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Rolling_back_the_migration_fails_closed_once_a_football_market_exists()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);

        var failure = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(PreviousMigration));

        Assert.Contains("Cannot roll back FootballOddsMarkets", failure.MessageText, StringComparison.Ordinal);
        db.ChangeTracker.Clear();
        Assert.Contains(FootballMigration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(3, await db.FootballMatchMarkets.CountAsync());
        Assert.Equal(3, await db.Markets.CountAsync(market => market.Template == MarketTemplate.FootballMatch));
    }

    private static FootballMatch NewMatch(string externalId) =>
        FootballMatch.Create("mock", externalId, "soccer_germany_bundesliga", "Bundesliga",
            "Bayern Munich", "Borussia Dortmund", Kickoff, Now);

    private static FootballFixtureEntry Fixture() =>
        new(ExternalId, "soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "Borussia Dortmund", Kickoff);

    private static IReadOnlyList<FootballOddsQuoteEntry> Quotes() =>
    [
        new(ExternalId, "pinnacle", "Bayern Munich", 1.70m, Now),
        new(ExternalId, "pinnacle", "Draw", 4.00m, Now),
        new(ExternalId, "pinnacle", "Borussia Dortmund", 5.00m, Now)
    ];

    private static IConfiguration FootballConfiguration(bool enabled = true, IDictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["FootballOdds:Enabled"] = enabled ? "true" : "false",
            ["FootballOdds:Mode"] = "Mock",
            ["FootballOdds:SyncIntervalHours"] = "6"
        };
        if (extra is not null)
            foreach (var pair in extra) values[pair.Key] = pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EfFootballOddsAutomationService CreateService(
        PredictionMarketDbContext db,
        IFootballOddsProvider provider,
        TimeProvider clock,
        bool enabled = true,
        IDictionary<string, string?>? extra = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            provider, FootballConfiguration(enabled, extra), clock, NullLogger<EfFootballOddsAutomationService>.Instance);

    private static async Task SeedAutomationPlatformAsync(PredictionMarketDbContext db)
    {
        var admin = User.Register("admin@premarex.test", "Admin", Now);
        admin.SetPasswordHash("test-password-hash", Now);
        admin.PromoteToAdmin(Now);
        db.Users.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(
            WalletAccountKind.SystemMarketMaker, "Football odds test MM", Now));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", Now));
        if (!await db.PlatformSafetyStates.AnyAsync())
            db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<FootballOddsMonitorResult> RunMonitorAsync(
        FootballOddsDatabase database,
        string applicationName,
        IFootballOddsProvider provider,
        TimeProvider? clock = null,
        IDictionary<string, string?>? extra = null)
    {
        await using var db = database.CreateDbContext(applicationName);
        return await CreateService(db, provider, clock ?? new FixedClock(Kickoff.AddHours(2)), extra: extra)
            .RunMonitorCycleAsync();
    }

    private static async Task<FootballOddsSyncResult> RunSyncAsync(
        FootballOddsDatabase database,
        string applicationName,
        IFootballOddsProvider provider,
        IConfiguration configuration)
    {
        await using var db = database.CreateDbContext(applicationName);
        var clock = new FixedClock(Now);
        return await CreateService(db, provider, clock).RunSyncCycleAsync();
    }

    private static async Task<bool> HasGrantedAdvisoryLockAsync(
        FootballOddsDatabase database,
        string applicationNamePrefix)
    {
        await using var connection = database.OpenConnection();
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

    private static async Task<(Guid MatchId, Guid PredictionEventId, Guid[] MarketIds)> SeedMatchWithMarketsAsync(
        PredictionMarketDbContext db, FootballMatchStatus status)
    {
        var category = Category.Create("sports", "Спорт");
        var predictionEvent = PredictionEvent.Create(category.Id, FootballMatchPlanner.EventSlug("mock", ExternalId),
            FootballMatchCopy.EventTitle("Bayern Munich", "Borussia Dortmund", "Bundesliga"), null, Now);
        predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive,
            FootballMatchPlanner.SeriesKey("mock", "soccer_germany_bundesliga"), Now);
        var match = NewMatch(ExternalId);
        match.AttachMarketGroup(predictionEvent.Id, FootballProbabilitySource.ConsensusOdds, Now);
        if (status is FootballMatchStatus.AwaitingScore or FootballMatchStatus.Stalled or FootballMatchStatus.Resolved)
            match.MarkAwaitingScore(Kickoff);
        if (status == FootballMatchStatus.Stalled) match.MarkStalled(Kickoff.AddHours(24));
        if (status == FootballMatchStatus.Resolved)
        {
            match.RecordScore(2, 1, "https://odds.test/scores", "https://odds.test/scores#verify", Kickoff.AddHours(2));
            match.MarkResolved(FootballMatchWinner.Home, "{\"winner\":\"Home\"}", Kickoff.AddHours(2));
        }

        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        db.FootballMatches.Add(match);
        var marketIds = new List<Guid>(3);
        foreach (var variant in FootballMatchPlanner.Variants)
        {
            var market = Market.Create(predictionEvent.Id,
                FootballMatchPlanner.MarketSlug("mock", ExternalId, variant),
                FootballMatchCopy.MarketTitle(variant, "Bayern Munich", "Borussia Dortmund"),
                "Rules", MarketTemplate.FootballMatch, Now, Kickoff, Now, Kickoff.AddMinutes(-5));
            market.ConfigureFootballMatch("mock", ExternalId, Kickoff.AddHours(2));
            market.AddOutcome("yes", "Да", 5_000, 0);
            market.AddOutcome("no", "Нет", 5_000, 1);
            market.Open(Now);
            db.Markets.Add(market);
            db.FootballMatchMarkets.Add(FootballMatchMarket.Create(match.Id, market.Id, variant, Now));
            marketIds.Add(market.Id);
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (match.Id, predictionEvent.Id, marketIds.ToArray());
    }

    private static async Task<LegacyMarket> SeedLegacyMarketWithSqlAsync(FootballOddsDatabase database)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO categories ("Id", "Slug", "Title", "IsActive", "SortOrder")
            VALUES (@categoryId, 'legacy-cat', 'Legacy', true, 0);
            INSERT INTO events ("Id", "CategoryId", "Slug", "Title", "CreatedAt", "UpdatedAt", "Grouping")
            VALUES (@eventId, @categoryId, 'legacy-event', 'Legacy event', @now, @now, 'None');
            INSERT INTO markets ("Id", "EventId", "Slug", "Title", "Rules", "Template", "Status", "PayoutAtoms",
                                 "OpensAt", "ClosesAt", "BookVersion", "CreatedAt", "UpdatedAt")
            VALUES (@marketId, @eventId, 'legacy-mm-risk-preserved', 'Legacy market',
                    'Must survive the football migration.', 'ManualBinary', 'Open', 10000,
                    @now, @closesAt, 0, @now, @now);
            INSERT INTO outcomes ("Id", "MarketId", "Slug", "Title", "InitialProbabilityBps", "SortOrder")
            VALUES (gen_random_uuid(), @marketId, 'yes', 'Да', 5000, 0),
                   (gen_random_uuid(), @marketId, 'no', 'Нет', 5000, 1);
            """, connection);
        command.Parameters.AddWithValue("categoryId", categoryId);
        command.Parameters.AddWithValue("eventId", eventId);
        command.Parameters.AddWithValue("marketId", marketId);
        command.Parameters.AddWithValue("now", Now);
        command.Parameters.AddWithValue("closesAt", Kickoff);
        await command.ExecuteNonQueryAsync();
        return new LegacyMarket(categoryId, eventId, marketId);
    }

    private sealed record LegacyMarket(Guid CategoryId, Guid EventId, Guid MarketId);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class IncompleteScoreProvider : IFootballOddsProvider
    {
        private readonly TaskCompletionSource _scoreFetchEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => "mock";
        public Task ScoreFetchEntered => _scoreFetchEntered.Task;

        public Task<FootballEventsFetchResult> FetchEventsAsync(
            string sportKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football events.");

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football odds.");

        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default)
        {
            _scoreFetchEntered.TrySetResult();
            return Task.FromResult(FootballScoresFetchResult.Available(
            [
                new FootballScoreEntry(ExternalId, "soccer_germany_bundesliga", "Bayern Munich", "Borussia Dortmund",
                    false, null, null, null)
            ], "mock://scores", "mock://scores#verify", 2, 498, 2));
        }
    }

    private sealed class CompletedScoreProvider : IFootballOddsProvider
    {
        public string Name => "mock";

        public Task<FootballEventsFetchResult> FetchEventsAsync(
            string sportKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football events.");

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football odds.");

        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default) =>
            Task.FromResult(FootballScoresFetchResult.Available(
            [
                new FootballScoreEntry(ExternalId, "soccer_germany_bundesliga", "Bayern Munich", "Borussia Dortmund",
                    true, 2, 1, Kickoff.AddHours(2))
            ], "mock://scores", "mock://scores#verify", 2, 498, 2));
    }

    private sealed class UnusedFootballOddsProvider : IFootballOddsProvider
    {
        public string Name => "mock";

        public Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled close must not fetch football events.");

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled close must not fetch football odds.");

        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled close must not fetch football scores.");
    }

    private sealed class CoordinatedFootballScoreProvider : IFootballOddsProvider
    {
        private readonly TaskCompletionSource _firstScoreFetchEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allScoreFetchesEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseScoreFetches =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _scoreFetches;

        public string Name => "mock";
        public Task FirstScoreFetchEntered => _firstScoreFetchEntered.Task;
        public Task AllScoreFetchesEntered => _allScoreFetchesEntered.Task;

        public Task<FootballEventsFetchResult> FetchEventsAsync(
            string sportKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Score race must not fetch football events.");

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Score race must not fetch football odds.");

        public async Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default)
        {
            var ticket = Interlocked.Increment(ref _scoreFetches);
            if (ticket == 1) _firstScoreFetchEntered.TrySetResult();
            if (ticket >= 2) _allScoreFetchesEntered.TrySetResult();
            await _releaseScoreFetches.Task.WaitAsync(cancellationToken);
            var home = ticket == 1 ? 2 : 1;
            var away = ticket == 1 ? 1 : 2;
            return FootballScoresFetchResult.Available(
            [
                new FootballScoreEntry(ExternalId, "soccer_germany_bundesliga", "Bayern Munich", "Borussia Dortmund",
                    true, home, away, Kickoff.AddHours(2))
            ], "mock://scores", "mock://scores#verify", 2, 498, 2);
        }

        public void ReleaseScoreFetches() => _releaseScoreFetches.TrySetResult();
    }

    private sealed class CoordinatedFootballOddsProvider(
        IReadOnlyList<FootballFixtureEntry> fixtures,
        IReadOnlyList<FootballOddsQuoteEntry> quotes,
        int expectedEventFetches) : IFootballOddsProvider
    {
        private readonly TaskCompletionSource _allEventFetchesEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseEventFetches =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _eventFetches;

        public string Name => "mock";
        public int EventFetches => Volatile.Read(ref _eventFetches);
        public Task AllEventFetchesEntered => _allEventFetchesEntered.Task;

        public async Task<FootballEventsFetchResult> FetchEventsAsync(
            string sportKey, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _eventFetches) >= expectedEventFetches)
                _allEventFetchesEntered.TrySetResult();
            await _releaseEventFetches.Task.WaitAsync(cancellationToken);
            return FootballEventsFetchResult.Available(
                fixtures.Where(fixture => fixture.SportKey == sportKey).ToArray(), "mock://events");
        }

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(FootballOddsFetchResult.Available(
                quotes.Where(quote => eventIds.Contains(quote.ExternalEventId, StringComparer.OrdinalIgnoreCase)).ToArray(),
                "mock://odds", 1, 499, 1));

        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default) =>
            Task.FromResult(FootballScoresFetchResult.Available([], "mock://scores", "mock://scores#verify", 0, 499, 0));

        public void ReleaseEventFetches() => _releaseEventFetches.TrySetResult();
    }

    private sealed class FootballOddsDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<FootballOddsDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_football_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new FootballOddsDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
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

        public NpgsqlConnection OpenConnection() => new(testConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_football_", StringComparison.Ordinal)) return;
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
