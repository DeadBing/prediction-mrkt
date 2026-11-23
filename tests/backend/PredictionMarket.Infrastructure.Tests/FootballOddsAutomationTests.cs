using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class FootballOddsAutomationTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = new(2026, 9, 12, 16, 30, 0, TimeSpan.Zero);
    private const string ExternalId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01";
    private const string SecondId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa02";

    [Fact]
    public async Task Sync_creates_one_event_with_three_binary_variant_markets()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes());

        var result = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(result.SyncRan);
        Assert.Equal(1, result.MatchesDiscovered);
        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal(0, result.Failed);

        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(FootballMatchStatus.MarketsCreated, match.Status);
        Assert.Equal(FootballProbabilitySource.ConsensusOdds, match.ProbabilitySource);
        Assert.Equal("Bayern Munich", match.HomeTeam);
        Assert.Equal(Kickoff, match.CommenceTime);

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        Assert.Equal(3, markets.Count);
        Assert.Single(await db.Events.AsNoTracking().ToListAsync());
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketTemplate.FootballMatch, market.Template);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(Kickoff, market.ClosesAt);
            Assert.Equal(Kickoff.AddMinutes(-5), market.TradingClosesAt);
            Assert.Equal(Kickoff.AddHours(2), market.ExpectedResolutionAt);
            Assert.Equal(["yes", "no"], market.Outcomes.OrderBy(outcome => outcome.SortOrder).Select(outcome => outcome.Slug));
            Assert.Equal(MarketConstants.ProbabilityBasisPoints, market.Outcomes.Sum(outcome => outcome.InitialProbabilityBps));
        });

        var links = await db.FootballMatchMarkets.AsNoTracking().ToListAsync();
        Assert.Equal(3, links.Count);
        Assert.Equal(FootballMatchPlanner.Variants.OrderBy(variant => variant),
            links.Select(link => link.Variant).OrderBy(variant => variant));
        Assert.Equal(3, await db.MarketCollaterals.CountAsync());
    }

    [Fact]
    public async Task Every_variant_market_can_mint_a_complete_set_from_two_opposing_participant_buys()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        await CreateService(db, new StubFootballOddsProvider([Fixture()], Quotes()), clock).RunSyncCycleAsync();

        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var buyer = await CreateFundedUserAsync(db, "buyer@premarex.test");
        var seller = await CreateFundedUserAsync(db, "counterparty@premarex.test");

        foreach (var market in await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync())
        {
            var yes = market.Outcomes.Single(outcome => outcome.Slug == "yes");
            var no = market.Outcomes.Single(outcome => outcome.Slug == "no");
            await orders.PlaceAsync(new PlaceOrderCommand(buyer, market.Id, yes.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
            var taker = await orders.PlaceAsync(new PlaceOrderCommand(seller, market.Id, no.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 5, Guid.NewGuid()));

            Assert.Equal(5, taker.FilledQuantity);
        }

        Assert.Equal(3, await db.MarketCollaterals.CountAsync(x => x.OutstandingSets == 5));
        Assert.All(await db.Fills.AsNoTracking().ToListAsync(), fill => Assert.Equal(FillKind.CompleteSetMint, fill.Kind));
    }

    [Fact]
    public async Task Missing_odds_publish_the_documented_fallback_split_instead_of_inventing_a_winner()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubFootballOddsProvider([Fixture()], []) { OddsError = "odds host down" };

        var result = await CreateService(db, provider, new MutableClock(Now)).RunSyncCycleAsync();

        Assert.Equal(1, result.MarketGroupsCreated);
        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(FootballProbabilitySource.Fallback, match.ProbabilitySource);

        var links = await db.FootballMatchMarkets.AsNoTracking().ToListAsync();
        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        var yesByVariant = links.ToDictionary(link => link.Variant,
            link => markets.Single(market => market.Id == link.MarketId).Outcomes.Single(outcome => outcome.Slug == "yes")
                .InitialProbabilityBps);
        Assert.Equal(4_000, yesByVariant[FootballMatchWinner.Home]);
        Assert.Equal(2_000, yesByVariant[FootballMatchWinner.Draw]);
        Assert.Equal(4_000, yesByVariant[FootballMatchWinner.Away]);
    }

    [Fact]
    public async Task A_failed_events_fetch_never_invents_a_fixture()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubFootballOddsProvider([], []) { EventsError = "events host down" };

        var result = await CreateService(db, provider, new MutableClock(Now)).RunSyncCycleAsync();

        Assert.True(result.SyncRan);
        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.Empty(await db.FootballMatches.AsNoTracking().ToListAsync());
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_match_starting_inside_the_minimum_lead_gets_no_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var late = new FootballFixtureEntry(ExternalId, "soccer_germany_bundesliga", "Bundesliga",
            "Bayern Munich", "Borussia Dortmund", Now.AddMinutes(14));

        var result = await CreateService(db, new StubFootballOddsProvider([late], Quotes()), new MutableClock(Now))
            .RunSyncCycleAsync();

        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.True(result.Skipped >= 1);
        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(FootballMatchStatus.Discovered, match.Status);
        Assert.Contains("too soon", match.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_active_event_cap_blocks_a_new_group_until_a_slot_frees()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubFootballOddsProvider(
        [
            Fixture(),
            new FootballFixtureEntry(SecondId, "soccer_germany_bundesliga", "Bundesliga",
                "RB Leipzig", "Bayer Leverkusen", Kickoff.AddHours(3))
        ], Quotes());

        var result = await CreateService(db, provider, new MutableClock(Now), extra: new Dictionary<string, string?>
        {
            ["FootballOdds:MaxActiveEvents"] = "1"
        }).RunSyncCycleAsync();

        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal(3, await db.Markets.CountAsync());
        var skipped = await db.FootballMatches.AsNoTracking()
            .SingleAsync(match => match.ExternalEventId == SecondId);
        Assert.Equal(FootballMatchStatus.Discovered, skipped.Status);
        Assert.Contains("cap of 1", skipped.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Re_running_the_sync_never_duplicates_a_match_event_or_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes());

        var first = await CreateService(db, provider, clock).RunSyncCycleAsync();
        var sameInterval = await CreateService(db, provider, clock).RunSyncCycleAsync();
        clock.Advance(TimeSpan.FromHours(6));
        var later = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(first.SyncRan);
        Assert.False(sameInterval.SyncRan);
        Assert.True(later.SyncRan);
        Assert.Equal(0, later.MarketGroupsCreated);
        Assert.Single(await db.FootballMatches.AsNoTracking().ToListAsync());
        Assert.Single(await db.Events.AsNoTracking().ToListAsync());
        Assert.Equal(3, await db.Markets.CountAsync());
        Assert.Equal(3, await db.FootballMatchMarkets.CountAsync());
    }

    [Fact]
    public async Task After_publication_a_revised_kickoff_is_recorded_but_never_applied()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes());
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        provider.Fixtures =
        [
            new FootballFixtureEntry(ExternalId, "soccer_germany_bundesliga", "Bundesliga",
                "Bayern Munich", "Borussia Dortmund", Kickoff.AddHours(1))
        ];
        clock.Advance(TimeSpan.FromHours(6));
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(Kickoff, match.CommenceTime);
        Assert.NotNull(match.ProviderDriftNote);
        Assert.Contains("kickoff moved", match.ProviderDriftNote, StringComparison.Ordinal);
        Assert.Contains("frozen basis is unchanged", match.ProviderDriftNote, StringComparison.Ordinal);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(Kickoff, market.ClosesAt));
    }

    [Fact]
    public async Task Monitor_closes_the_group_at_kickoff_even_when_automation_is_disabled()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes());
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        clock.Set(Kickoff);
        var result = await CreateService(db, provider, clock, enabled: false).RunMonitorCycleAsync();

        Assert.False(result.Enabled);
        Assert.Equal(3, result.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
        Assert.Equal(FootballMatchStatus.AwaitingScore, (await db.FootballMatches.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Two_agreeing_scores_resolve_exactly_one_yes_variant()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes())
        {
            Scores =
            [
                new FootballScoreEntry(ExternalId, "soccer_germany_bundesliga", "Bayern Munich", "Borussia Dortmund",
                    true, 2, 1, Kickoff.AddHours(2))
            ]
        };
        await CreateService(db, provider, clock).RunSyncCycleAsync();
        clock.Set(Kickoff);
        await CreateService(db, provider, clock).RunMonitorCycleAsync();

        clock.Set(Kickoff.AddHours(2));
        var result = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(1, result.ScoresObserved);
        Assert.Equal(1, result.MatchesResolved);
        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.Equal(FootballMatchStatus.Resolved, match.Status);
        Assert.Equal(FootballMatchWinner.Home, match.Result);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);

        var links = await db.FootballMatchMarkets.AsNoTracking().ToListAsync();
        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).ToListAsync();
        Assert.Equal(3, resolutions.Count);
        Assert.All(resolutions, resolution => Assert.Equal(ResolutionMethod.MockOddsApiScores, resolution.Method));
        foreach (var link in links)
        {
            var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == link.MarketId);
            var resolution = resolutions.Single(item => item.MarketId == market.Id);
            var yes = market.Outcomes.Single(outcome => outcome.Slug == "yes");
            var expectedWinner = link.Variant == FootballMatchWinner.Home ? yes.Id
                : market.Outcomes.Single(outcome => outcome.Slug == "no").Id;
            Assert.Equal(expectedWinner, resolution.WinningOutcomeId);
        }
    }

    [Fact]
    public async Task A_single_variant_market_cannot_be_corrected_on_its_own()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        await CreateService(db, new StubFootballOddsProvider([Fixture()], Quotes()), clock).RunSyncCycleAsync();
        var marketId = (await db.FootballMatchMarkets.AsNoTracking().FirstAsync()).MarketId;

        var failure = await Assert.ThrowsAsync<DomainException>(() => new EfResolutionCorrectionService(db, clock)
            .ProposeAsync(new ProposeResolutionCorrectionCommand(marketId, null, Guid.NewGuid(), null, false,
                "Проверено оператором", "{}", null), CancellationToken.None));

        Assert.Contains("football-match", failure.Message, StringComparison.Ordinal);
        Assert.Contains("whole group", failure.Message, StringComparison.Ordinal);
        Assert.Empty(await db.Set<ResolutionCorrection>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_score_disagreement_stays_retryable_and_never_selects_a_winner()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes())
        {
            ScoresError = "confirmations disagreed"
        };
        await CreateService(db, provider, clock).RunSyncCycleAsync();
        clock.Set(Kickoff);
        await CreateService(db, provider, clock).RunMonitorCycleAsync();
        clock.Set(Kickoff.AddHours(2));

        var result = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(0, result.MatchesResolved);
        Assert.True(result.Failed >= 1);
        var match = await db.FootballMatches.AsNoTracking().SingleAsync();
        Assert.NotEqual(FootballMatchStatus.Resolved, match.Status);
        Assert.Null(match.Result);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Official_protocol_after_archive_expiry_requires_two_admins_and_confirms_all_three_regulation_time_markets_once()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var proposer = await db.AdminAccounts.SingleAsync();
        var reviewer = TestAdmins.Platform("review@premarex.test", "Reviewer", Now);
        db.AdminAccounts.Add(reviewer);
        await db.SaveChangesAsync();
        var clock = new MutableClock(Now);
        var service = CreateService(db, new StubFootballOddsProvider([Fixture()], Quotes()), clock);
        await service.RunSyncCycleAsync();
        var match = await db.FootballMatches.SingleAsync();
        var request = new FootballProtocolRequest(1, 1, "https://competition.example/match/official");
        var siblingId = await db.FootballMatchMarkets.Select(link => link.MarketId).FirstAsync();
        Assert.False((await service.GetAsync(siblingId, default))!.ReviewsPriorResult);
        await Assert.ThrowsAsync<DomainException>(() => service.ProposeAsync(match.Id, request, proposer.Id, default));
        clock.Set(Kickoff.AddDays(4));
        await service.RunMonitorCycleAsync();
        var earlier = await service.ProposeAsync(match.Id, request with { HomeScore = 2 }, proposer.Id, default);
        var proposal = await service.ProposeAsync(match.Id, request, proposer.Id, default);
        Assert.Equal(proposal, await service.ProposeAsync(match.Id, request, proposer.Id, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(match.Id, earlier, reviewer.Id, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(match.Id, proposal, proposer.Id, default));
        Assert.Empty(await db.MarketResolutions.ToListAsync());
        await service.ConfirmAsync(match.Id, proposal, reviewer.Id, default);
        await service.ConfirmAsync(match.Id, proposal, reviewer.Id, default);
        Assert.Equal(proposal, await service.ProposeAsync(match.Id, request, proposer.Id, default));
        var rows = await db.MarketResolutions.Include(x => x.Payouts).ToListAsync();
        Assert.False((await service.GetAsync(siblingId, default))!.ReviewsPriorResult);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(ResolutionMethod.Manual, row.Method);
            Assert.Equal(clock.GetUtcNow().AddMinutes(5), row.GetSettlementEligibleAt());
            Assert.Equal(MarketConstants.PayoutAtoms, row.Payouts.Sum(x => x.PayoutAtoms));
        });
        Assert.Equal(FootballMatchWinner.Draw, (await db.FootballMatches.AsNoTracking().SingleAsync()).Result);
        Assert.Equal(reviewer.Id, (await db.Set<FootballProtocol>().SingleAsync(x => x.Id == proposal)).ConfirmedBy);
    }

    [Fact]
    public async Task Official_protocol_rejects_unusable_sources_disabled_reviewer_and_incomplete_siblings_without_partial_results()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var proposer = await db.AdminAccounts.SingleAsync();
        var reviewer = TestAdmins.Platform("review@premarex.test", "Reviewer", Now);
        reviewer.Disable(Now);
        db.AdminAccounts.Add(reviewer);
        await db.SaveChangesAsync();
        var clock = new MutableClock(Now);
        var service = CreateService(db, new StubFootballOddsProvider([Fixture()], Quotes()), clock);
        await service.RunSyncCycleAsync();
        clock.Set(Kickoff.AddDays(4));
        await service.RunMonitorCycleAsync();
        var matchId = await db.FootballMatches.Select(m => m.Id).SingleAsync();
        var request = new FootballProtocolRequest(0, 0, "https://league.example/report");
        foreach (var invalid in new[] { request with { AwayScore = -1 }, request with { HomeScore = 100 },
                     request with { SourceUrl = "http://league.example/report" },
                     request with { SourceUrl = "https://reviewer@league.example/report" },
                     request with { SourceUrl = "https://league.example/report?apiKey=fixture-token" } })
            await Assert.ThrowsAsync<DomainException>(() => service.ProposeAsync(matchId, invalid, proposer.Id, default));
        var valid = await service.ProposeAsync(matchId, request, proposer.Id, default);
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, valid, reviewer.Id, default));
        var third = TestAdmins.Platform("third@premarex.test", "Third", Now);
        db.AdminAccounts.Add(third);
        (await db.AdminAccounts.SingleAsync(a => a.Id == proposer.Id)).Disable(clock.GetUtcNow());
        (await db.AdminAccounts.SingleAsync(a => a.Id == reviewer.Id)).Enable(clock.GetUtcNow());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, valid, reviewer.Id, default));
        var replacement = await service.ProposeAsync(matchId, request, third.Id, default);
        Assert.NotEqual(valid, replacement);
        db.FootballMatchMarkets.Remove(await db.FootballMatchMarkets.FirstAsync());
        await db.SaveChangesAsync();
        var remaining = await db.FootballMatchMarkets.Select(m => m.MarketId).FirstAsync();
        Assert.False((await service.GetAsync(remaining, default))!.CanPropose);
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(matchId, replacement, reviewer.Id, default));
        Assert.All(await db.Set<FootballProtocol>().AsNoTracking().ToListAsync(), p => Assert.Null(p.ConfirmedBy));
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.Type == "admin.football-protocol-confirmed"));
    }

    [Fact]
    public async Task Only_current_fixtures_in_active_leagues_get_markets_and_odds_slots()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var league = FootballLeague.Create("soccer_uefa_champs_league", "Champions League", "ЛЧ", 2, Now);
        league.Update(league.TitleEn, league.TitleRu, league.SortOrder, false, Now);
        db.FootballLeagues.Add(league);
        var disappeared = FootballMatch.Create("mock", SecondId, Fixture().SportKey, "Bundesliga", "Old", "Schedule",
            Kickoff.AddHours(-1), Now.AddHours(-6));
        db.FootballMatches.Add(disappeared);
        await db.SaveChangesAsync();
        var late = Fixture() with { ExternalEventId = "near", CommenceTime = Now.AddMinutes(10) };
        var disabled = Fixture() with { ExternalEventId = "inactive", SportKey = league.SportKey };
        var duplicate = Fixture() with { ExternalEventId = "duplicate" };
        var provider = new StubFootballOddsProvider([late, disabled, duplicate, duplicate, Fixture()], Quotes());
        var result = await CreateService(db, provider, clock, extra: new Dictionary<string, string?>
        {
            ["FootballOdds:MaxActiveEvents"] = "1"
        }).RunSyncCycleAsync();
        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal([ExternalId], provider.OddsIds);
        Assert.DoesNotContain(league.SportKey, provider.EventsLeagues);
        Assert.False((await db.FootballLeagues.AsNoTracking().SingleAsync(l => l.Id == league.Id)).IsActive);
        Assert.Null((await db.FootballMatches.AsNoTracking().SingleAsync(m => m.Id == disappeared.Id)).PredictionEventId);
        Assert.Contains("too soon", (await db.FootballMatches.AsNoTracking().SingleAsync(m => m.ExternalEventId == "near")).SkipReason);
        Assert.False(await db.FootballMatches.AnyAsync(m => m.ExternalEventId == "duplicate" || m.ExternalEventId == "inactive"));
        Assert.Equal(FootballProbabilitySource.ConsensusOdds,
            (await db.FootballMatches.AsNoTracking().SingleAsync(m => m.ExternalEventId == ExternalId)).ProbabilitySource);
    }

    [Fact]
    public async Task A_failed_group_keeps_the_short_retry_interval()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        db.WalletAccounts.Remove(await db.WalletAccounts.SingleAsync(w => w.Kind == WalletAccountKind.SystemMarketMaker));
        await db.SaveChangesAsync();
        var result = await CreateService(db, new StubFootballOddsProvider([Fixture()], Quotes()), new MutableClock(Now))
            .RunSyncCycleAsync();
        Assert.Equal(1, result.Failed);
        var state = await db.FootballOddsSyncStates.AsNoTracking().SingleAsync();
        Assert.Null(state.LastSuccessAt);
        Assert.Equal(Now.AddMinutes(30), state.NextEligibleAt);
    }

    [Fact]
    public async Task Ambiguous_or_expired_provider_scores_cannot_pay_even_when_a_final_score_was_previously_stored()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Now);
        var provider = new StubFootballOddsProvider([Fixture()], Quotes()) { SuppliesRegulationTimeScores = false };
        var service = CreateService(db, provider, clock);
        await service.RunSyncCycleAsync();
        clock.Set(Kickoff.AddDays(4));
        var match = await db.FootballMatches.SingleAsync();
        match.RecordScore(2, 1, "https://league.example/final", null, clock.GetUtcNow());
        await db.SaveChangesAsync();
        await service.RunMonitorCycleAsync();
        Assert.Equal(0, provider.ScoreReads);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        var link = await db.FootballMatchMarkets.AsNoTracking().FirstAsync();
        Assert.True((await service.GetAsync(link.MarketId, default))!.CanPropose);
    }

    private static EfFootballOddsAutomationService CreateService(
        PredictionMarketDbContext db, IFootballOddsProvider provider, TimeProvider clock, bool enabled = true,
        IDictionary<string, string?>? extra = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            provider, Configuration(enabled, extra), clock, NullLogger<EfFootballOddsAutomationService>.Instance);

    private static IConfiguration Configuration(bool enabled, IDictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["FootballOdds:Enabled"] = enabled ? "true" : "false",
            ["FootballOdds:SyncIntervalHours"] = "6"
        };
        if (extra is not null)
            foreach (var pair in extra) values[pair.Key] = pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"football-odds-{Guid.NewGuid():N}")
            .Options);

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db)
    {
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Now);
        db.AdminAccounts.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", Now));
        if (!await db.PlatformSafetyStates.AnyAsync()) db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Guid> CreateFundedUserAsync(PredictionMarketDbContext db, string email)
    {
        var user = User.Register(email, email.Split('@')[0], Now);
        var wallet = WalletAccount.CreateUser(user.Id, Now);
        wallet.Credit(1_000_000, Now);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return wallet.Id;
    }

    private static FootballFixtureEntry Fixture() =>
        new(ExternalId, "soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "Borussia Dortmund", Kickoff);

    private static IReadOnlyList<FootballOddsQuoteEntry> Quotes() =>
    [
        new(ExternalId, "pinnacle", "Bayern Munich", 1.70m, Now),
        new(ExternalId, "pinnacle", "Draw", 4.00m, Now),
        new(ExternalId, "pinnacle", "Borussia Dortmund", 5.00m, Now)
    ];

    private sealed class StubFootballOddsProvider(
        IReadOnlyList<FootballFixtureEntry> fixtures,
        IReadOnlyList<FootballOddsQuoteEntry> quotes) : IFootballOddsProvider
    {
        public string Name => "mock";
        public bool SuppliesRegulationTimeScores { get; init; } = true;
        public List<string> EventsLeagues { get; } = [];
        public List<string> OddsIds { get; } = [];
        public int ScoreReads { get; private set; }
        public IReadOnlyList<FootballFixtureEntry> Fixtures { get; set; } = fixtures;
        public IReadOnlyList<FootballOddsQuoteEntry> Quotes { get; set; } = quotes;
        public IReadOnlyList<FootballScoreEntry> Scores { get; set; } = [];
        public string? EventsError { get; set; }
        public string? OddsError { get; set; }
        public string? ScoresError { get; set; }

        public Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default)
        {
            EventsLeagues.Add(sportKey);
            return Task.FromResult(EventsError is null
                ? FootballEventsFetchResult.Available(
                    Fixtures.Where(fixture => fixture.SportKey == sportKey).ToArray(), "mock://events")
                : FootballEventsFetchResult.Retryable(EventsError));
        }

        public Task<FootballOddsFetchResult> FetchOddsAsync(
            string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default)
        {
            OddsIds.AddRange(eventIds);
            return Task.FromResult(OddsError is null
                ? FootballOddsFetchResult.Available(
                    Quotes.Where(quote => eventIds.Contains(quote.ExternalEventId, StringComparer.OrdinalIgnoreCase)).ToArray(),
                    "mock://odds", 1, 499, 1)
                : FootballOddsFetchResult.Retryable(OddsError));
        }

        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
            string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default)
        {
            ScoreReads++;
            return Task.FromResult(ScoresError is null
                ? FootballScoresFetchResult.Available(
                    Scores.Where(score => eventIds.Contains(score.ExternalEventId, StringComparer.OrdinalIgnoreCase)).ToArray(),
                    "mock://scores", "mock://scores#verify", 1, 498, 2)
                : FootballScoresFetchResult.Retryable(ScoresError));
        }
    }
}
