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
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Settlement;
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
        var extra = new Dictionary<string, string?> { ["FootballOdds:StallAfterHours"] = "3" };
        var clock = new MutableClock(Kickoff.AddHours(2));
        // The stall worker leaves the monitor try-lock before score I/O. Start the resolver only after that
        // so both the stall write and the resolve write can contend for the match row.
        var stalling = RunMonitorAsync(database, "football-stall-io-a", stallProvider, clock, extra);
        await stallProvider.ScoreFetchEntered.WaitAsync(TimeSpan.FromSeconds(10));
        var resolving = RunMonitorAsync(database, "football-stall-io-b", resolveProvider, clock, extra);
        await resolving.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromHours(1));
        stallProvider.ReleaseScoreFetch();
        await stalling.WaitAsync(TimeSpan.FromSeconds(10));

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
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Now);
        admin.SetPasswordHash("test-password-hash", Now);
        db.AdminAccounts.Add(admin);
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

    [Fact]
    public async Task Losing_the_football_monitor_lock_releases_its_database_connection()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var owner = database.CreateDbContext();
        await using var waiting = database.CreateDbContext();
        const string monitor = "prediction-market:football-odds-monitor:v1";
        Assert.True(await CycleAdvisoryLock.TryAcquireAsync(owner, monitor, default));
        try
        {
            var result = await CreateService(waiting, new UnusedFootballOddsProvider(), new FixedClock(Now), enabled: false)
                .RunMonitorCycleAsync();
            Assert.False(result.LockAcquired);
            Assert.Equal(System.Data.ConnectionState.Closed, waiting.Database.GetDbConnection().State);
        }
        finally
        {
            await CycleAdvisoryLock.ReleaseAsync(owner, monitor);
            await owner.Database.CloseConnectionAsync();
        }
    }

    [Fact]
    public async Task An_orphan_football_market_cannot_enter_a_single_market_dispute_or_settlement_scope()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var (_, _, markets) = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        await db.FootballMatchMarkets.Where(l => l.MarketId == markets[0]).ExecuteDeleteAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<DomainException>(() => GroupedMarketTransactionLock.LoadScopeMarketIdsAsync(db, markets[0], default));
        await Assert.ThrowsAsync<DomainException>(() => GroupedMarketTransactionLock.AcquireAndLoadAsync(db, markets[0], default));
        await Assert.ThrowsAsync<DomainException>(() => GroupedMarketTransactionLock.AcquireAndLoadAsync(db, markets[1], default));
    }

    [Fact]
    public async Task Group_close_waits_for_fixture_before_market_locks_used_by_disputes()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var owner = database.CreateDbContext();
        await SeedAutomationPlatformAsync(owner);
        var (matchId, _, markets) = await SeedMatchWithMarketsAsync(owner, FootballMatchStatus.MarketsCreated);
        await using var transaction = await owner.Database.BeginTransactionAsync();
        await owner.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM football_matches WHERE \"Id\" = {matchId} FOR UPDATE");
        await using var workerDb = database.CreateDbContext("football-close-wait");
        var closing = CreateService(workerDb, new UnusedFootballOddsProvider(), new FixedClock(Kickoff), enabled: false)
            .RunMonitorCycleAsync();
        await WaitForLockAsync(database, "football-close-wait");
        // A dispute owns the fixture first and can still acquire the complete market group while close is queued.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var group = await FootballMatchMarketTransactionLock.TryAcquireAndLoadAsync(owner, markets[0], deadline.Token);
        Assert.Equal(3, group!.MarketIds.Count);
        await transaction.CommitAsync();
        Assert.Equal(3, (await closing.WaitAsync(TimeSpan.FromSeconds(10))).MarketsClosed);
    }

    [Fact]
    public async Task Competing_official_reviews_confirm_one_90_minute_result_and_pay_each_variant_after_the_full_challenge()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        var proposer = await db.AdminAccounts.AsNoTracking().SingleAsync();
        var reviewer = TestAdmins.Platform("first@premarex.test", "First reviewer", Now);
        var otherReviewer = TestAdmins.Platform("second@premarex.test", "Second reviewer", Now);
        reviewer.SetPasswordHash("reviewer-password-hash", Now);
        otherReviewer.SetPasswordHash("reviewer-password-hash", Now);
        db.AdminAccounts.AddRange(reviewer, otherReviewer);
        var clock = new MutableClock(Now);
        var yesOwner = User.Register("yes@premarex.test", "Yes buyer", Now);
        var noOwner = User.Register("no@premarex.test", "No buyer", Now);
        yesOwner.SetPasswordHash("participant-password-hash", Now);
        noOwner.SetPasswordHash("participant-password-hash", Now);
        var yesWallet = WalletAccount.CreateUser(yesOwner.Id, Now);
        var noWallet = WalletAccount.CreateUser(noOwner.Id, Now);
        yesWallet.Credit(100_000, Now);
        noWallet.Credit(100_000, Now);
        db.Users.AddRange(yesOwner, noOwner);
        db.WalletAccounts.AddRange(yesWallet, noWallet);
        await db.SaveChangesAsync();
        var fixtures = new CoordinatedFootballOddsProvider([Fixture()], Quotes(), expectedEventFetches: 1);
        fixtures.ReleaseEventFetches();
        var created = await CreateService(db, fixtures, clock).RunSyncCycleAsync();
        Assert.Equal(1, created.MarketGroupsCreated);
        var matchId = await db.FootballMatches.Select(m => m.Id).SingleAsync();
        var marketIds = await db.FootballMatchMarkets.Select(link => link.MarketId).ToArrayAsync();
        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        foreach (var market in await db.Markets.AsNoTracking().Include(m => m.Outcomes).ToListAsync())
        {
            await orders.PlaceAsync(new PlaceOrderCommand(yesWallet.Id, market.Id, market.Outcomes.Single(o => o.Slug == "yes").Id,
                OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 1, Guid.NewGuid()));
            await orders.PlaceAsync(new PlaceOrderCommand(noWallet.Id, market.Id, market.Outcomes.Single(o => o.Slug == "no").Id,
                OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1, Guid.NewGuid()));
        }
        var before = await db.WalletAccounts.AsNoTracking().Where(w => w.Id == yesWallet.Id || w.Id == noWallet.Id)
            .ToDictionaryAsync(w => w.Id, w => w.AvailableAtoms);
        var service = CreateService(db, new UnusedFootballOddsProvider(), clock, enabled: false);
        clock.Set(Kickoff.AddHours(2).AddTicks(-1));
        await service.RunMonitorCycleAsync();
        var request = new FootballProtocolRequest(1, 1, "https://league.example/results/regulation-match");
        await Assert.ThrowsAsync<DomainException>(() => service.ProposeAsync(matchId, request, proposer.Id, default));
        clock.Set(Kickoff.AddHours(2));
        var match = await db.FootballMatches.SingleAsync();
        match.RecordScore(2, 1, "https://league.example/final-with-overtime", null, clock.GetUtcNow());
        await db.SaveChangesAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        var wrong = await service.ProposeAsync(matchId, request with { HomeScore = 2 }, proposer.Id, default);
        var proposal = await service.ProposeAsync(matchId, request, proposer.Id, default);
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, wrong, reviewer.Id, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, proposal, proposer.Id, default));

        await using var retained = database.CreateDbContext();
        await using var blocker = await retained.Database.BeginTransactionAsync();
        await MarketTransactionLock.AcquireAsync(retained, marketIds.Order().Last(), default);
        await using var first = database.CreateDbContext("protocol-first");
        await using var second = database.CreateDbContext("protocol-second");
        var firstReview = CreateService(first, new UnusedFootballOddsProvider(), clock).ConfirmAsync(matchId, proposal, reviewer.Id, default);
        await WaitForLockAsync(database, "protocol-first");
        var secondReview = CreateService(second, new UnusedFootballOddsProvider(), clock).ConfirmAsync(matchId, proposal, otherReviewer.Id, default);
        await WaitForLockAsync(database, "protocol-second");
        clock.Advance(TimeSpan.FromSeconds(23));
        await blocker.CommitAsync();
        await firstReview;
        await Assert.ThrowsAsync<DomainException>(() => secondReview);
        await service.ConfirmAsync(matchId, proposal, reviewer.Id, default);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.Type == "admin.football-protocol-confirmed"));
        Assert.Equal(3, await db.OutboxMessages.CountAsync(m => m.Type == "market.resolution-confirmed"));
        var history = await db.Set<FootballProtocol>().AsNoTracking().OrderBy(p => p.HomeScore).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.Equal(reviewer.Id, history[0].ConfirmedBy);
        Assert.Equal(history[0].ProposedAt, (await db.FootballMatches.AsNoTracking().SingleAsync()).ScoreObservedAt);
        Assert.NotNull(history[1].SupersededAt);
        var rows = await db.MarketResolutions.AsNoTracking().Include(r => r.Payouts).ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Single(rows.Select(r => r.EvidenceJson).Distinct());
        foreach (var row in rows)
        {
            var variant = await db.FootballMatchMarkets.Where(l => l.MarketId == row.MarketId).Select(l => l.Variant).SingleAsync();
            var winner = await db.Outcomes.Where(o => o.Id == row.WinningOutcomeId).Select(o => o.Slug).SingleAsync();
            Assert.Equal(variant == FootballMatchWinner.Draw ? "yes" : "no", winner);
            Assert.Equal(proposer.Id, row.ProposedByUserId);
            Assert.Equal(clock.GetUtcNow(), row.ConfirmedAt);
            Assert.Equal(MarketConstants.PayoutAtoms, row.Payouts.Single(p => p.OutcomeId == row.WinningOutcomeId).PayoutAtoms);
            Assert.Equal(0, row.Payouts.Single(p => p.OutcomeId != row.WinningOutcomeId).PayoutAtoms);
            Assert.Contains("final-with-overtime", row.EvidenceJson, StringComparison.Ordinal);
        }
        var settlement = new EfMarketSettlementService(db, orders, clock, NullLogger<EfMarketSettlementService>.Instance);
        clock.Set(rows[0].GetSettlementEligibleAt().AddTicks(-1));
        foreach (var marketId in marketIds)
            await Assert.ThrowsAsync<DomainException>(() => settlement.SettleAsync(marketId));
        clock.Advance(TimeSpan.FromTicks(1));
        foreach (var marketId in marketIds)
        {
            Assert.Equal(MarketConstants.PayoutAtoms, (await settlement.SettleAsync(marketId)).PaidAtoms);
            Assert.True((await settlement.SettleAsync(marketId)).AlreadyTerminal);
        }
        var after = await db.WalletAccounts.AsNoTracking().Where(w => w.Id == yesWallet.Id || w.Id == noWallet.Id)
            .ToDictionaryAsync(w => w.Id, w => w.AvailableAtoms);
        Assert.Equal(MarketConstants.PayoutAtoms, after[yesWallet.Id] - before[yesWallet.Id]);
        Assert.Equal(2 * MarketConstants.PayoutAtoms, after[noWallet.Id] - before[noWallet.Id]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 10_000)]
    [InlineData(3, 20_000)]
    public async Task Legacy_live_final_requires_group_revision_and_pays_only_positive_Treasury_differences(
        int previouslySettled, long compensationAtoms)
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        var proposer = await db.AdminAccounts.SingleAsync();
        var reviewer = TestAdmins.Platform("reviewer@premarex.test", "Reviewer", Now);
        reviewer.SetPasswordHash("test-hash", Now);
        db.AdminAccounts.Add(reviewer);
        var participants = new List<WalletAccount>();
        foreach (var side in new[] { "yes", "no" })
        {
            var user = User.Register($"{side}@premarex.test", $"{side} buyer", Now);
            user.SetPasswordHash("test-hash", Now);
            var wallet = WalletAccount.CreateUser(user.Id, Now);
            wallet.Credit(100_000, Now);
            db.Users.Add(user);
            db.WalletAccounts.Add(wallet);
            participants.Add(wallet);
        }
        await db.SaveChangesAsync();
        var clock = new MutableClock(Now);
        var fixtures = new CoordinatedFootballOddsProvider([Fixture()], Quotes(), expectedEventFetches: 1) { Name = "oddsapi" };
        fixtures.ReleaseEventFetches();
        Assert.Equal(1, (await CreateService(db, fixtures, clock).RunSyncCycleAsync()).MarketGroupsCreated);
        var group = await db.FootballMatchMarkets.OrderBy(l => l.MarketId).ToListAsync();
        var marketIds = group.OrderBy(l => l.Variant == FootballMatchWinner.Home ? 0 : l.Variant == FootballMatchWinner.Draw ? 1 : 2)
            .Select(l => l.MarketId).ToArray();
        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var settlement = new EfMarketSettlementService(db, orders, clock, NullLogger<EfMarketSettlementService>.Instance);
        var service = CreateService(db, fixtures, clock, enabled: false);
        var markets = await db.Markets.Include(m => m.Outcomes).AsNoTracking().ToListAsync();
        await using var oldWriter = TradingFeeTestModel.OpenPreReceiptWriter(db);
        var priorOrders = new EfOrderCommandService(oldWriter, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        foreach (var market in markets)
        {
            await priorOrders.PlaceAsync(new PlaceOrderCommand(participants[0].Id, market.Id, market.Outcomes.Single(o => o.Slug == "yes").Id,
                OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 1, Guid.NewGuid()));
            await priorOrders.PlaceAsync(new PlaceOrderCommand(participants[1].Id, market.Id, market.Outcomes.Single(o => o.Slug == "no").Id,
                OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1, Guid.NewGuid()));
        }
        clock.Set(Kickoff.AddHours(2));
        Assert.Equal(3, (await service.RunMonitorCycleAsync()).MarketsClosed);
        var match = await db.FootballMatches.SingleAsync();
        var matchId = match.Id;
        const string oldEvidence = """{"HomeScore":2,"AwayScore":1,"Winner":"Home"}""";
        foreach (var link in await db.FootballMatchMarkets.ToListAsync())
        {
            var market = await db.Markets.Include(m => m.Outcomes).SingleAsync(m => m.Id == link.MarketId);
            var paying = market.Outcomes.Single(o => o.Slug == (link.Variant == FootballMatchWinner.Home ? "yes" : "no")).Id;
            var original = MarketResolution.Propose(market.Id, ResolutionMethod.OddsApiScores, paying, proposer.Id,
                """{"Scope":"regulation-time","HomeScore":2,"AwayScore":1,"Winner":"Home"}""", null, clock.GetUtcNow());
            foreach (var o in market.Outcomes) original.AddPayout(o.Id, o.Id == paying ? MarketConstants.PayoutAtoms : 0);
            original.Confirm(clock.GetUtcNow());
            db.MarketResolutions.Add(original);
            market.BeginResolving(clock.GetUtcNow());
            link.MarkResolved(original.Id, clock.GetUtcNow());
        }
        match.RecordScore(2, 1, "https://results.example/final", "https://results.example/final", clock.GetUtcNow());
        match.MarkResolved(FootballMatchWinner.Home, oldEvidence, clock.GetUtcNow());
        await db.SaveChangesAsync();
        clock.Advance(MarketResolution.SettlementChallengeWindow);
        foreach (var id in marketIds.Take(previouslySettled)) await settlement.SettleAsync(id);
        // Reproduce the already-paid and still-unpaid rows that could coexist at upgrade. Restore the actual
        // pre-migration JSON in this isolated database before running either version of the payout checks.
        await using (var fixture = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE market_resolutions DISABLE TRIGGER premarex_require_regulation_score");
            await db.Database.ExecuteSqlRawAsync("""UPDATE market_resolutions SET "EvidenceJson"="EvidenceJson"-'Scope'""");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE market_resolutions ENABLE TRIGGER premarex_require_regulation_score");
            await fixture.CommitAsync();
        }
        db.ChangeTracker.Clear();
        var originalRows = await db.MarketResolutions.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.EvidenceJson);
        if (previouslySettled == 0)
        {
            var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync("20261120205806_MarketMakingReportedCosts"));
            Assert.Contains("Unpaid legacy football results", downgrade.MessageText);
            await db.Database.MigrateAsync();
        }
        Assert.Empty(await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, clock.GetUtcNow(), 20, default));
        foreach (var id in marketIds.Skip(previouslySettled))
        {
            Assert.Equal("football_protocol_required", (await Assert.ThrowsAsync<DomainException>(() => settlement.SettleAsync(id))).Message);
            var oldWorker = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE markets SET \"Status\"='Settled' WHERE \"Id\"={id}"));
            Assert.Equal("ck_legacy_football_payout_protocol", oldWorker.ConstraintName);
        }
        foreach (var id in marketIds)
        {
            var view = (await service.GetAsync(id, default))!;
            Assert.True(view.CanPropose);
            Assert.True(view.ReviewsPriorResult);
        }
        var proposal = await service.ProposeAsync(matchId, new FootballProtocolRequest(1, 1, "https://league.example/official"),
            proposer.Id, default);
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, proposal, proposer.Id, default));
        (await db.PlatformSafetyStates.SingleAsync()).StopForReconciliationDrift(marketIds[0], ["test drift"], clock.GetUtcNow());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, proposal, reviewer.Id, default));
        Assert.Empty(await db.Set<ResolutionCorrection>().ToListAsync());
        (await db.PlatformSafetyStates.SingleAsync()).Recover(reviewer.Id, "Test reconciliation completed", clock.GetUtcNow());
        await db.SaveChangesAsync();
        if (compensationAtoms > 0)
        {
            var partialFunding = previouslySettled == 3 ? MarketConstants.PayoutAtoms : 0;
            if (partialFunding > 0)
            {
                (await db.WalletAccounts.SingleAsync(w => w.Kind == WalletAccountKind.Treasury)).Credit(partialFunding, clock.GetUtcNow());
                await db.SaveChangesAsync();
            }
            await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, proposal, reviewer.Id, default));
            Assert.False(await db.Set<ResolutionCorrection>().AnyAsync());
            Assert.False(await db.Set<ResolutionIncident>().AnyAsync());
            Assert.Null((await db.Set<FootballProtocol>().AsNoTracking().SingleAsync()).ConfirmedAt);
            var treasury = await db.WalletAccounts.SingleAsync(w => w.Kind == WalletAccountKind.Treasury);
            Assert.Equal(partialFunding, treasury.AvailableAtoms);
            treasury.Credit(compensationAtoms - partialFunding, clock.GetUtcNow());
            await db.SaveChangesAsync();
        }
        var paidBefore = await db.WalletAccounts.AsNoTracking().Where(w => w.Kind == WalletAccountKind.User).ToDictionaryAsync(w => w.Id, w => w.AvailableAtoms);
        await service.ConfirmAsync(matchId, proposal, reviewer.Id, default);
        await service.ConfirmAsync(matchId, proposal, reviewer.Id, default);
        var revised = await db.Set<ResolutionCorrection>().AsNoTracking().ToListAsync();
        Assert.Equal(3, revised.Count);
        var confirmed = (await service.GetAsync(marketIds[0], default))!;
        Assert.False(confirmed.CanPropose);
        Assert.True(confirmed.ReviewsPriorResult);
        Assert.All(revised, r => Assert.Equal(clock.GetUtcNow(), r.ConfirmedAt));
        Assert.Equal(compensationAtoms, revised.Sum(r => r.CompensationAtoms));
        Assert.Equal(compensationAtoms, await db.Set<ResolutionCompensationPayment>().SumAsync(p => (long?)p.PaidAtoms) ?? 0);
        var paidAfter = await db.WalletAccounts.AsNoTracking().Where(w => w.Kind == WalletAccountKind.User)
            .ToDictionaryAsync(w => w.Id, w => w.AvailableAtoms);
        Assert.Equal(previouslySettled == 3 ? MarketConstants.PayoutAtoms : 0, paidAfter[participants[0].Id] - paidBefore[participants[0].Id]);
        Assert.Equal(previouslySettled >= 1 ? MarketConstants.PayoutAtoms : 0, paidAfter[participants[1].Id] - paidBefore[participants[1].Id]);
        Assert.Equal(0, (await db.WalletAccounts.AsNoTracking().SingleAsync(w => w.Kind == WalletAccountKind.Treasury)).AvailableAtoms);
        Assert.Equal(FootballMatchWinner.Draw, (await db.FootballMatches.AsNoTracking().SingleAsync()).Result);
        if (previouslySettled == 1)
        {
            var disputes = new EfDisputeWorkflowService(db, clock);
            var firstUser = participants[0].OwnerUserId!.Value;
            var secondUser = participants[1].OwnerUserId!.Value;
            clock.Advance(MarketResolution.SettlementChallengeWindow - TimeSpan.FromSeconds(1));
            var eligible = await disputes.GetEligibilityAsync(firstUser, marketIds[1]);
            Assert.True(eligible.IsEligible, eligible.IneligibilityReason);
            Assert.False((await disputes.GetEligibilityAsync(firstUser, marketIds[0])).IsEligible);
            var dispute = await disputes.SubmitAsync(new(firstUser, marketIds[1], eligible.ResolutionId!.Value,
                Guid.NewGuid(), "Review the official regulation time score"));
            await disputes.DecideAsync(new(dispute.Id, reviewer.Id, DisputeDecisionKind.Accept, "Regulation score needs review"));
            var incident = await db.Set<ResolutionIncident>().AsNoTracking().SingleAsync(i => i.Status == ResolutionIncidentStatus.Open);

            var other = await db.MarketResolutions.AsNoTracking().SingleAsync(x => x.MarketId == marketIds[2]);
            db.Add(ResolutionIncident.OpenManually(marketIds[2], other.Id, reviewer.Id, "Related official score incident", clock.GetUtcNow()));
            await db.SaveChangesAsync();
            var request = new FootballProtocolRequest(2, 1, "https://league.example/revised-score", incident.Id);
            await Assert.ThrowsAsync<DomainException>(() => service.ProposeAsync(matchId, request with { IncidentId = Guid.NewGuid() }, proposer.Id, default));
            var repeated = await service.ProposeAsync(matchId, request, proposer.Id, default);
            Assert.Equal(repeated, await service.ProposeAsync(matchId, request, proposer.Id, default));
            foreach (var id in marketIds)
            {
                var view = (await service.GetAsync(id, default))!;
                Assert.True(view.CanPropose);
                Assert.Equal(repeated, view.ProposalId);
                Assert.Equal(incident.Id, view.IncidentId);
                Assert.Equal(proposal, view.PreviousProtocolId);
            }
            Assert.Equal("second_admin_required", (await Assert.ThrowsAsync<DomainException>(() =>
                service.ConfirmAsync(matchId, repeated, proposer.Id, default))).Message);
            await using (var concurrent = database.CreateDbContext())
                await Task.WhenAll(service.ConfirmAsync(matchId, repeated, reviewer.Id, default),
                    CreateService(concurrent, fixtures, clock, enabled: false).ConfirmAsync(matchId, repeated, reviewer.Id, default));
            Assert.Equal(repeated, await service.ProposeAsync(matchId, request, proposer.Id, default));
            Assert.Empty(await db.Set<ResolutionIncident>().Where(i => i.Status == ResolutionIncidentStatus.Open).ToArrayAsync());
            Assert.Equal(MarketDisputeStatus.Resolved, (await db.Set<MarketDispute>().AsNoTracking().SingleAsync()).Status);
            var allRevisions = await db.Set<ResolutionCorrection>().AsNoTracking().ToArrayAsync();
            Assert.Equal(6, allRevisions.Length);
            Assert.Equal(compensationAtoms, allRevisions.Sum(x => x.CompensationAtoms));
            Assert.Equal(FootballMatchWinner.Home, (await db.FootballMatches.AsNoTracking().SingleAsync()).Result);

            clock.Advance(TimeSpan.FromSeconds(1));
            var freshChallenge = await disputes.GetEligibilityAsync(secondUser, marketIds[2]);
            Assert.True(freshChallenge.IsEligible, freshChallenge.IneligibilityReason);
            Assert.Equal(clock.GetUtcNow().Add(MarketResolution.SettlementChallengeWindow).AddSeconds(-1), freshChallenge.ChallengeEndsAt);
            var followup = await disputes.SubmitAsync(new(secondUser, marketIds[2], freshChallenge.ResolutionId!.Value,
                Guid.NewGuid(), "Confirm the further corrected result"));
            await disputes.DecideAsync(new(followup.Id, reviewer.Id, DisputeDecisionKind.Accept, "Check the latest official report"));
            var followupId = await db.Set<ResolutionIncident>().Where(i => i.Status == ResolutionIncidentStatus.Open).Select(i => i.Id).SingleAsync();
            var later = await service.ProposeAsync(matchId, request with { IncidentId = followupId, HomeScore = 0 }, proposer.Id, default);
            await service.ConfirmAsync(matchId, later, reviewer.Id, default);
            var chain = await db.Set<FootballProtocolRevision>().AsNoTracking().OrderBy(x => x.RevisionNumber).ToArrayAsync();
            Assert.Collection(chain, x => Assert.Null(x.PreviousRevisionId), x => Assert.Equal(repeated, x.PreviousRevisionId));
            Assert.All(chain, x => Assert.Equal(proposal, x.OriginalProtocolId));
            Assert.Equal(compensationAtoms, await db.Set<ResolutionCompensationPayment>().SumAsync(p => (long?)p.PaidAtoms) ?? 0);
            var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync("20261122174331_OutboxDispatchLeases"));
            Assert.Contains("Football protocol revision history exists", downgrade.MessageText);
        }
        foreach (var row in await db.MarketResolutions.AsNoTracking().ToListAsync()) Assert.Equal(originalRows[row.Id], row.EvidenceJson);
        foreach (var id in marketIds.Skip(previouslySettled)) await Assert.ThrowsAsync<DomainException>(() => settlement.SettleAsync(id));
        clock.Advance(MarketResolution.SettlementChallengeWindow);
        Assert.Equal(3 - previouslySettled, (await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, clock.GetUtcNow(), 20, default)).Count);
        foreach (var id in marketIds.Skip(previouslySettled)) Assert.Equal(MarketConstants.PayoutAtoms, (await settlement.SettleAsync(id)).PaidAtoms);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), m => Assert.Equal(MarketStatus.Settled, m.Status));
        Assert.True((await settlement.SettleAsync(marketIds[0])).AlreadyTerminal);
    }

    [Fact]
    public async Task Open_incident_can_replace_a_verified_provider_score_with_the_first_official_protocol()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        var proposer = await db.AdminAccounts.Select(a => a.Id).SingleAsync();
        var reviewer = TestAdmins.Platform("reviews@premarex.test", "Reviewer", Now);
        reviewer.SetPasswordHash("test-hash", Now);
        db.AdminAccounts.Add(reviewer);
        var (matchId, _, marketIds) = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.AwaitingScore);
        foreach (var market in await db.Markets.ToListAsync())
        {
            market.BeginClosing(Kickoff);
            market.CompleteClosing(Kickoff);
        }
        await db.SaveChangesAsync();

        var clock = new MutableClock(Kickoff.AddHours(2));
        var provider = new CompletedScoreProvider();
        await RunMonitorAsync(database, "football-first-official-review", provider, clock);
        db.ChangeTracker.Clear();
        var baselines = await db.MarketResolutions.AsNoTracking().ToDictionaryAsync(r => r.MarketId);
        Assert.Equal(3, baselines.Count);
        Assert.All(baselines.Values, row => Assert.True(FootballProtocol.HasRegulationScope(row.EvidenceJson)));
        Assert.Empty(await db.Set<FootballProtocol>().ToArrayAsync());
        var service = CreateService(db, provider, clock, enabled: false);
        Assert.False((await service.GetAsync(marketIds[0], default))!.CanPropose);

        var incident = ResolutionIncident.OpenManually(marketIds[1], baselines[marketIds[1]].Id, proposer,
            "Official league report corrects the provider score", clock.GetUtcNow());
        db.Add(incident);
        await db.SaveChangesAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        foreach (var id in marketIds)
        {
            var view = (await service.GetAsync(id, default))!;
            Assert.True(view.CanPropose);
            Assert.True(view.ReviewsPriorResult);
            Assert.Equal(incident.Id, view.IncidentId);
            Assert.Null(view.PreviousProtocolId);
        }
        var change = new FootballProtocolRequest(1, 1, "https://league.example/match", incident.Id);
        Assert.Equal("football_protocol_closed", (await Assert.ThrowsAsync<DomainException>(() =>
            service.ProposeAsync(matchId, change with { IncidentId = Guid.NewGuid() }, proposer, default))).Message);
        var proposalId = await service.ProposeAsync(matchId, change, proposer, default);
        Assert.Equal("second_admin_required", (await Assert.ThrowsAsync<DomainException>(() =>
            service.ConfirmAsync(matchId, proposalId, proposer, default))).Message);
        var outdatedWrite = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE football_protocols SET "ConfirmedAt" = {clock.GetUtcNow()}, "ConfirmedBy" = {reviewer.Id} WHERE "Id" = {proposalId}"""));
        Assert.Equal("ck_football_protocol_incident_evidence", outdatedWrite.ConstraintName);

        await service.ConfirmAsync(matchId, proposalId, reviewer.Id, default);
        await service.ConfirmAsync(matchId, proposalId, reviewer.Id, default);
        var protocol = await db.Set<FootballProtocol>().AsNoTracking().SingleAsync();
        Assert.Equal(incident.Id, protocol.IncidentId);
        Assert.Equal(reviewer.Id, protocol.ConfirmedBy);
        Assert.Equal(FootballMatchWinner.Draw, (await db.FootballMatches.AsNoTracking().SingleAsync()).Result);
        Assert.Equal(3, await db.Set<ResolutionIncident>().CountAsync(i => i.Status == ResolutionIncidentStatus.Resolved));
        var revisions = await db.Set<ResolutionCorrection>().AsNoTracking().ToArrayAsync();
        Assert.Equal(3, revisions.Length);
        Assert.All(revisions, revision =>
        {
            Assert.Equal(baselines[revision.MarketId].Id, revision.BaselineResolutionId);
            Assert.Equal(ResolutionCorrectionStatus.Confirmed, revision.Status);
            Assert.Equal(clock.GetUtcNow().AddMinutes(5), revision.GetSettlementEligibleAt());
        });
        Assert.Empty(await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, clock.GetUtcNow(), 20, default));
        clock.Advance(MarketResolution.SettlementChallengeWindow);
        Assert.Equal(3, (await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, clock.GetUtcNow(), 20, default)).Count);
    }

    [Fact]
    public async Task Publication_commits_the_three_markets_and_their_original_odds_together()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION fail_test_odds_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'test odds evidence write unavailable'; END $$;
            CREATE TRIGGER test_odds_write BEFORE INSERT ON football_odds_quotes
                FOR EACH ROW EXECUTE FUNCTION fail_test_odds_write();
            """);
        var clock = new MutableClock(Now);
        var fixtures = new CoordinatedFootballOddsProvider([Fixture()], Quotes(), expectedEventFetches: 1);
        fixtures.ReleaseEventFetches();
        var service = CreateService(db, fixtures, clock);
        var failed = await service.RunSyncCycleAsync();
        Assert.Equal(1, failed.Failed);
        Assert.False(await db.Markets.AnyAsync());
        Assert.False(await db.Events.AnyAsync());
        Assert.False(await db.OutboxMessages.AnyAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER test_odds_write ON football_odds_quotes");
        clock.Advance(TimeSpan.FromMinutes(30));
        var recovered = await service.RunSyncCycleAsync();
        Assert.Equal(1, recovered.MarketGroupsCreated);
        Assert.Equal(3, recovered.OddsQuotesStored);
        Assert.Equal(3, await db.FootballMatchMarkets.CountAsync());
        Assert.Equal(3, await db.FootballOddsQuotes.CountAsync());
    }

    [Fact]
    public async Task Old_worker_cannot_insert_an_unqualified_live_final_during_rollout()
    {
        await using var database = await FootballOddsDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await SeedAutomationPlatformAsync(db);
        var (_, _, marketIds) = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.AwaitingScore);
        var market = await db.Markets.Include(m => m.Outcomes).SingleAsync(m => m.Id == marketIds[0]);
        var actor = await db.AdminAccounts.Select(a => a.Id).SingleAsync();
        var outcomes = market.Outcomes.OrderBy(o => o.SortOrder).ToArray();
        var legacy = MarketResolution.Propose(market.Id, ResolutionMethod.OddsApiScores, outcomes[0].Id, actor,
            """{"HomeScore":2,"AwayScore":1,"Confirmations":2}""", null, Kickoff.AddHours(2));
        legacy.AddPayout(outcomes[0].Id, MarketConstants.PayoutAtoms);
        legacy.AddPayout(outcomes[1].Id, 0);
        legacy.Confirm(Kickoff.AddHours(2));
        db.MarketResolutions.Add(legacy);
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(rejected.InnerException).SqlState);
        Assert.False(await db.MarketResolutions.AsNoTracking().AnyAsync());
    }

    private static async Task WaitForLockAsync(FootballOddsDatabase database, string application)
    {
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND application_name = @application AND wait_event_type = 'Lock')
            """, connection);
        command.Parameters.AddWithValue("application", application);
        for (var i = 0; i < 200; i++)
        {
            if ((bool)(await command.ExecuteScalarAsync())!) return;
            await Task.Delay(25);
        }
        Assert.Fail($"The football transaction {application} did not wait for its expected lock.");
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

    private sealed class IncompleteScoreProvider : IFootballOddsProvider
    {
        private readonly TaskCompletionSource _scoreFetchEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseScoreFetch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => "mock";
        public bool SuppliesRegulationTimeScores => true;
        public Task ScoreFetchEntered => _scoreFetchEntered.Task;
        public void ReleaseScoreFetch() => _releaseScoreFetch.TrySetResult();

        public Task<FootballEventsFetchResult> FetchEventsAsync(
            string sportKey, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football events.");

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stall race must not fetch football odds.");

        public async Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default)
        {
            _scoreFetchEntered.TrySetResult();
            await _releaseScoreFetch.Task.WaitAsync(cancellationToken);
            return FootballScoresFetchResult.Available(
            [
                new FootballScoreEntry(ExternalId, "soccer_germany_bundesliga", "Bayern Munich", "Borussia Dortmund",
                    false, null, null, null)
            ], "mock://scores", "mock://scores#verify", 2, 498, 2);
        }
    }

    private sealed class CompletedScoreProvider : IFootballOddsProvider
    {
        public string Name => "mock";
        public bool SuppliesRegulationTimeScores => true;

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
        public bool SuppliesRegulationTimeScores => true;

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
        public bool SuppliesRegulationTimeScores => true;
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

        public string Name { get; init; } = "mock";
        public bool SuppliesRegulationTimeScores => true;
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
