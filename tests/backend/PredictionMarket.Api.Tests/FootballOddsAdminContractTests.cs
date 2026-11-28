using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Api;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class FootballOddsAdminContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = new(2026, 9, 12, 16, 30, 0, TimeSpan.Zero);
    private const string ExternalId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01";

    [Fact]
    public async Task The_admin_football_read_model_exposes_the_frozen_fixture_and_the_three_variant_markets()
    {
        await using var db = CreateDb();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.Resolved);

        var payload = await AdminReadEndpoints.LoadFootballOddsAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var match = json.RootElement.GetProperty("Matches").EnumerateArray().Single();

        Assert.Equal("mock", match.GetProperty("Provider").GetString());
        Assert.Equal(ExternalId, match.GetProperty("ExternalEventId").GetString());
        Assert.Equal("Bayern Munich", match.GetProperty("HomeTeam").GetString());
        Assert.Equal("Borussia Dortmund", match.GetProperty("AwayTeam").GetString());
        Assert.Equal("soccer_germany_bundesliga", match.GetProperty("SportKey").GetString());
        Assert.Equal("Resolved", match.GetProperty("Status").GetString());
        Assert.Equal("Home", match.GetProperty("Result").GetString());
        Assert.Equal(2, match.GetProperty("HomeScore").GetInt32());
        Assert.Equal(1, match.GetProperty("AwayScore").GetInt32());
        Assert.Equal("ConsensusOdds", match.GetProperty("ProbabilitySource").GetString());
        Assert.Contains("kickoff moved", match.GetProperty("ProviderDriftNote").GetString()!, StringComparison.Ordinal);
        Assert.Equal(seeded.PredictionEventId, match.GetProperty("PredictionEventId").GetGuid());

        var markets = match.GetProperty("Markets").EnumerateArray().ToArray();
        Assert.Equal(3, markets.Length);
        Assert.Equal(["Away", "Draw", "Home"], markets.Select(item => item.GetProperty("Variant").GetString()).OrderBy(value => value));
        Assert.All(markets, market =>
        {
            Assert.Equal(Kickoff, market.GetProperty("ClosesAt").GetDateTimeOffset());
            Assert.Equal(Kickoff.AddHours(2), market.GetProperty("ExpectedResolutionAt").GetDateTimeOffset());
            Assert.StartsWith("fb-mock-", market.GetProperty("Slug").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_match_stored_without_markets_reports_why_it_was_skipped()
    {
        await using var db = CreateDb();
        var match = FootballMatch.Create("mock", ExternalId, "soccer_germany_bundesliga", "Bundesliga",
            "Bayern Munich", "Borussia Dortmund", Kickoff, Now);
        match.RecordSkipReason("The match starts too soon to open a tradeable market.", Now);
        db.FootballMatches.Add(match);
        await db.SaveChangesAsync();

        var payload = await AdminReadEndpoints.LoadFootballOddsAsync(db, FootballMatchStatus.Discovered, 100,
            CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var stored = json.RootElement.GetProperty("Matches").EnumerateArray().Single();

        Assert.Equal("Discovered", stored.GetProperty("Status").GetString());
        Assert.Equal("The match starts too soon to open a tradeable market.", stored.GetProperty("SkipReason").GetString());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("PredictionEventId").ValueKind);
        Assert.Empty(stored.GetProperty("Markets").EnumerateArray());
    }

    [Fact]
    public async Task Protocol_queue_filters_before_pagination_and_moves_a_proposal_to_second_signature()
    {
        await using var db = CreateDb();
        var (matchId, _) = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.Stalled);
        for (var i = 0; i < 51; i++)
            db.FootballMatches.Add(FootballMatch.Create("mock", i.ToString("D30"), "soccer_germany_bundesliga",
                "Bundesliga", "Other Home", "Other Away", Kickoff.AddDays(3), Kickoff.AddDays(2)));
        await db.SaveChangesAsync();
        async Task<JsonElement> Queue(bool second, int offset = 0)
        {
            var result = await AdminReadEndpoints.LoadFootballOddsAsync(db, null, 1, default, true, offset, second);
            return JsonSerializer.SerializeToElement(result);
        }
        var first = await Queue(false);
        Assert.Equal(1, first.GetProperty("QueueTotal").GetInt32());
        Assert.Equal(matchId, first.GetProperty("Matches")[0].GetProperty("Id").GetGuid());
        Assert.Empty((await Queue(false, 1)).GetProperty("Matches").EnumerateArray());
        db.Add(FootballProtocol.Propose(matchId, 1, 0, "https://league.test/report", Guid.NewGuid(), Kickoff.AddDays(1)));
        await db.SaveChangesAsync();
        Assert.Equal(0, (await Queue(false)).GetProperty("QueueTotal").GetInt32());
        Assert.True((await Queue(true)).GetProperty("Matches")[0].GetProperty("AwaitingConfirmation").GetBoolean());
    }

    [Fact]
    public async Task The_status_filter_selects_only_matching_matches()
    {
        await using var db = CreateDb();
        await SeedMatchWithMarketsAsync(db, FootballMatchStatus.Resolved);

        var resolved = await AdminReadEndpoints.LoadFootballOddsAsync(db, FootballMatchStatus.Resolved, 100,
            CancellationToken.None);
        var stalled = await AdminReadEndpoints.LoadFootballOddsAsync(db, FootballMatchStatus.Stalled, 100,
            CancellationToken.None);

        using var resolvedJson = JsonDocument.Parse(JsonSerializer.Serialize(resolved));
        using var stalledJson = JsonDocument.Parse(JsonSerializer.Serialize(stalled));
        Assert.Single(resolvedJson.RootElement.GetProperty("Matches").EnumerateArray());
        Assert.Empty(stalledJson.RootElement.GetProperty("Matches").EnumerateArray());
    }

    [Fact]
    public async Task Leagues_sync_and_credits_are_reported()
    {
        await using var db = CreateDb();
        db.FootballLeagues.Add(FootballLeague.Create("soccer_germany_bundesliga", "Bundesliga", "Бундеслига", 10, Now));
        var sync = FootballOddsSyncState.Create("mock", Now);
        sync.RecordSuccess(Now, TimeSpan.FromHours(6), 487);
        db.FootballOddsSyncStates.Add(sync);
        db.FootballOddsApiRequestLogs.Add(FootballOddsApiRequestLog.Create(Now, "https://api.the-odds-api.com/v4/sports/soccer_germany_bundesliga/odds",
            "odds", "soccer_germany_bundesliga", 1, 487, 13, true, null, 200));
        await db.SaveChangesAsync();

        var payload = await AdminReadEndpoints.LoadFootballOddsAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var league = json.RootElement.GetProperty("Leagues").EnumerateArray().Single();
        var state = json.RootElement.GetProperty("Sync").EnumerateArray().Single();
        var credits = json.RootElement.GetProperty("Credits");

        Assert.Equal("soccer_germany_bundesliga", league.GetProperty("SportKey").GetString());
        Assert.Equal("mock", state.GetProperty("Provider").GetString());
        Assert.Equal(487, state.GetProperty("LastCreditsRemaining").GetInt32());
        Assert.Equal(487, credits.GetProperty("CreditsRemaining").GetInt32());
        Assert.Equal("odds", credits.GetProperty("RequestType").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_single_variant_market_cannot_be_resolved_by_hand(bool asVoid)
    {
        await using var db = CreateDb();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        var link = await db.FootballMatchMarkets.AsNoTracking().FirstAsync(x => x.MatchId == seeded.MatchId);
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == link.MarketId);
        await CloseAsync(db, market.Id);

        var result = await AdminEndpoints.PreviewResolutionAsync(market.Id,
            new ResolutionPreviewRequest(asVoid ? null : market.Outcomes[0].Id, asVoid, "{}", null),
            db, Guid.NewGuid(), Kickoff.AddHours(2), CancellationToken.None);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("football_match_group_resolution_required", json.RootElement.GetProperty("error").GetString());
        Assert.Contains("официальный протокол", json.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("open")]
    [InlineData("suspend")]
    [InlineData("resume")]
    [InlineData("close")]
    public async Task Per_market_lifecycle_actions_are_rejected_before_mutating_a_football_group(string action)
    {
        await using var db = CreateDb();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        var link = await db.FootballMatchMarkets.AsNoTracking().FirstAsync(x => x.MatchId == seeded.MatchId);

        var result = await AdminEndpoints.GuardFootballMatchLifecycleAsync(link.MarketId, action, db, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("football_match_group_lifecycle_required", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Generic_admin_market_creation_cannot_create_an_orphan_football_template()
    {
        var result = AdminEndpoints.GuardFootballMatchCreation(MarketTemplate.FootballMatch);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("football_match_automation_only", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Football_variants_do_not_enter_the_manual_resolution_queue()
    {
        await using var db = CreateDb();
        var seeded = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.MarketsCreated);
        var link = await db.FootballMatchMarkets.AsNoTracking().FirstAsync(x => x.MatchId == seeded.MatchId);
        await CloseAsync(db, link.MarketId);

        var candidates = await AdminReadEndpoints.LoadResolutionCandidatesAsync(
            db, Kickoff.AddHours(2), 100, CancellationToken.None);

        Assert.DoesNotContain(candidates, candidate =>
            candidate.GetType().GetProperty("MarketId")?.GetValue(candidate)?.ToString() == link.MarketId.ToString());
    }

    [Fact]
    public async Task The_jobs_snapshot_reports_the_football_odds_automation()
    {
        await using var db = CreateDb();
        await SeedMatchWithMarketsAsync(db, FootballMatchStatus.Stalled);
        var sync = FootballOddsSyncState.Create("mock", Now);
        sync.RecordFailure("odds host down", Now, TimeSpan.FromMinutes(30));
        db.FootballOddsSyncStates.Add(sync);
        await db.SaveChangesAsync();

        var jobs = await AdminReadEndpoints.LoadJobsAsync(db, Now, FootballEnabled(), CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(jobs));
        var football = json.RootElement.EnumerateArray()
            .Single(job => job.GetProperty("Id").GetString() == "football-odds");

        Assert.Equal("Футбол: ближайшие матчи и разрешение счёта", football.GetProperty("Name").GetString());
        Assert.Equal("Lifecycle", football.GetProperty("Group").GetString());
        Assert.Equal("warning", football.GetProperty("Status").GetString());
        Assert.True(football.GetProperty("Failed").GetInt32() >= 1);
    }

    [Fact]
    public async Task The_football_job_is_paused_while_disabled_and_healthy_when_enabled_without_errors()
    {
        await using var db = CreateDb();

        Assert.Equal("paused", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, new ConfigurationBuilder().Build(), CancellationToken.None)));
        Assert.Equal("healthy", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, FootballEnabled(), CancellationToken.None)));
    }

    private static IConfiguration FootballEnabled() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FootballOdds:Enabled"] = "true",
            ["FootballOdds:Mode"] = "Mock"
        })
        .Build();

    private static object FootballJob(IReadOnlyList<object> jobs) => Assert.Single(jobs,
        job => job.GetType().GetProperty("Id")?.GetValue(job) as string == "football-odds");

    private static string JobStatus(IReadOnlyList<object> jobs) =>
        Assert.IsType<string>(FootballJob(jobs).GetType().GetProperty("Status")!.GetValue(FootballJob(jobs)));

    private static object ConflictValue(IResult result)
    {
        var value = result.GetType().GetProperty("Value")?.GetValue(result);
        return value ?? throw new InvalidOperationException($"Expected a conflict payload but got {result.GetType().Name}.");
    }

    private static async Task CloseAsync(PredictionMarketDbContext db, Guid marketId)
    {
        var market = await db.Markets.Include(x => x.Outcomes).SingleAsync(x => x.Id == marketId);
        market.BeginClosing(Kickoff);
        market.CompleteClosing(Kickoff);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData("""{"homeScore":0,"sourceUrl":"https://league.example/report"}""")]
    [InlineData("""{"awayScore":0,"sourceUrl":"https://league.example/report"}""")]
    [InlineData("""{"homeScore":0,"awayScore":0}""")]
    public void A_missing_official_score_or_source_fails_binding_instead_of_defaulting_to_a_draw(string body)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FootballProtocolRequest>(body, JsonSerializerOptions.Web));
        var scoreless = JsonSerializer.Deserialize<FootballProtocolRequest>(
            """{"homeScore":0,"awayScore":0,"sourceUrl":"https://league.example/report"}""", JsonSerializerOptions.Web);
        Assert.Equal(new FootballProtocolRequest(0, 0, "https://league.example/report"), scoreless);
    }

    [Fact]
    public async Task Historical_provider_credentials_are_redacted_in_public_and_admin_reads_without_rewriting_evidence()
    {
        await using var db = CreateDb();
        var (matchId, _) = await SeedMatchWithMarketsAsync(db, FootballMatchStatus.AwaitingScore);
        const string oldKey = "retired-symbolic-credential";
        var url = $"https://api.the-odds-api.com/v4/sports/test/scores?daysFrom=1&apiKey={oldKey}&eventIds=match";
        var evidence = JsonSerializer.Serialize(new { PreviousObservation = new { PrimarySourceUrl = url }, Keys = new[] { new { apiKey = oldKey } } });
        var match = await db.FootballMatches.SingleAsync(m => m.Id == matchId);
        match.RecordScore(2, 1, url, url, Kickoff.AddHours(2));
        match.ScheduleRetry($"Request to {url} failed", Kickoff.AddHours(3), Kickoff.AddHours(2));
        var state = FootballOddsSyncState.Create("mock", Now);
        state.RecordFailure($"Request to {url} failed", Now, TimeSpan.FromMinutes(30));
        db.FootballOddsSyncStates.Add(state);
        var market = await db.Markets.Include(m => m.Outcomes).FirstAsync();
        market.BeginClosing(Kickoff);
        market.CompleteClosing(Kickoff);
        market.BeginResolving(Kickoff.AddHours(2));
        var outcomes = market.Outcomes.OrderBy(o => o.SortOrder).ToArray();
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.OddsApiScores, outcomes[0].Id,
            Guid.NewGuid(), evidence, url, Kickoff.AddHours(2));
        resolution.AddPayout(outcomes[0].Id, MarketConstants.PayoutAtoms);
        resolution.AddPayout(outcomes[1].Id, 0);
        resolution.Confirm(Kickoff.AddHours(2));
        db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var admin = await AdminReadEndpoints.LoadFootballOddsAsync(db, null, 100, default);
        Assert.DoesNotContain(oldKey, JsonSerializer.Serialize(admin));
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration)
            .AddLogging().AddSingleton(TimeProvider.System).AddPredictionMarketInfrastructure(configuration).AddSingleton(db);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var protocolView = await scope.ServiceProvider.GetRequiredService<IFootballProtocolService>().GetAsync(market.Id, default);
        var protocolJson = JsonSerializer.SerializeToElement(protocolView, JsonSerializerOptions.Web);
        Assert.False(protocolJson.GetProperty("reviewsPriorResult").GetBoolean());
        Assert.Equal(matchId, protocolJson.GetProperty("matchId").GetGuid());
        var detail = await scope.ServiceProvider.GetRequiredService<IMarketQueryService>().GetMarketAsync(market.Id);
        Assert.DoesNotContain(oldKey, detail!.Resolution!.SourceUrl!);
        using var safeEvidence = JsonDocument.Parse(detail.Resolution.EvidenceJson);
        Assert.Contains("apiKey=[redacted]&eventIds=match", safeEvidence.RootElement
            .GetProperty("PreviousObservation").GetProperty("PrimarySourceUrl").GetString());
        Assert.Equal("[redacted]", safeEvidence.RootElement.GetProperty("Keys")[0].GetProperty("apiKey").GetString());
        Assert.Equal(evidence, await db.MarketResolutions.AsNoTracking().Select(r => r.EvidenceJson).SingleAsync());
        Assert.Equal(url, await db.FootballMatches.AsNoTracking().Select(m => m.SourceUrl).SingleAsync());
    }

    private static async Task<(Guid MatchId, Guid PredictionEventId)> SeedMatchWithMarketsAsync(
        PredictionMarketDbContext db, FootballMatchStatus status)
    {
        var category = Category.Create("sports", "Спорт");
        var predictionEvent = PredictionEvent.Create(category.Id, "fb-mock-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "Bayern Munich vs Borussia Dortmund — Bundesliga", null, Now);
        var match = FootballMatch.Create("mock", ExternalId, "soccer_germany_bundesliga", "Bundesliga",
            "Bayern Munich", "Borussia Dortmund", Kickoff, Now);
        match.AttachMarketGroup(predictionEvent.Id, FootballProbabilitySource.ConsensusOdds, Now);
        if (status is FootballMatchStatus.AwaitingScore or FootballMatchStatus.Stalled or FootballMatchStatus.Resolved)
            match.MarkAwaitingScore(Kickoff);
        if (status == FootballMatchStatus.Stalled) match.MarkStalled(Kickoff.AddHours(24));
        if (status == FootballMatchStatus.Resolved)
        {
            match.RecordScore(2, 1, "https://odds.test/scores", "https://odds.test/scores#verify", Kickoff.AddHours(2));
            match.MarkResolved(FootballMatchWinner.Home, "{\"winner\":\"Home\"}", Kickoff.AddHours(2));
            match.ApplyFixtureReading("soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "Borussia Dortmund",
                Kickoff.AddHours(1), Kickoff.AddHours(3));
        }

        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        db.FootballMatches.Add(match);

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
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (match.Id, predictionEvent.Id);
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"football-odds-admin-{Guid.NewGuid():N}").Options);
}
