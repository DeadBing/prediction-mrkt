using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class FootballOddsProviderTests
{
    private const string EventsPayload = """
    [
      {
        "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
        "sport_key": "soccer_germany_bundesliga",
        "sport_title": "Bundesliga",
        "commence_time": "2026-09-12T16:30:00Z",
        "home_team": "Bayern Munich",
        "away_team": "Borussia Dortmund"
      },
      {
        "id": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb02",
        "sport_key": "basketball_nba",
        "sport_title": "NBA",
        "commence_time": "2026-09-12T18:00:00Z",
        "home_team": "Lakers",
        "away_team": "Celtics"
      },
      {
        "id": "",
        "home_team": "Missing",
        "away_team": "Identity"
      }
    ]
    """;

    private const string OddsPayload = """
    [
      {
        "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
        "bookmakers": [
          {
            "key": "pinnacle",
            "last_update": "2026-09-11T10:00:00Z",
            "markets": [
              {
                "key": "h2h",
                "last_update": "2026-09-11T10:05:00Z",
                "outcomes": [
                  { "name": "Bayern Munich", "price": 1.95 },
                  { "name": "Draw", "price": 3.60 },
                  { "name": "Borussia Dortmund", "price": 4.10 }
                ]
              },
              {
                "key": "totals",
                "outcomes": [{ "name": "Over", "price": 1.80 }]
              }
            ]
          }
        ]
      }
    ]
    """;

    private const string ScoresPayload = """
    [
      {
        "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
        "sport_key": "soccer_germany_bundesliga",
        "completed": true,
        "home_team": "Bayern Munich",
        "away_team": "Borussia Dortmund",
        "scores": [
          { "name": "Bayern Munich", "score": "2" },
          { "name": "Borussia Dortmund", "score": "1" }
        ],
        "last_update": "2026-09-12T18:25:00Z"
      }
    ]
    """;

    [Fact]
    public void Parses_soccer_fixtures_and_drops_other_sports_or_unreadable_rows()
    {
        using var document = JsonDocument.Parse(EventsPayload);
        var fixtures = OddsApiFootballOddsProvider.ParseEvents(document.RootElement, "soccer_germany_bundesliga");

        Assert.NotNull(fixtures);
        var fixture = Assert.Single(fixtures);
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", fixture.ExternalEventId);
        Assert.Equal("Bayern Munich", fixture.HomeTeam);
        Assert.Equal(new DateTimeOffset(2026, 9, 12, 16, 30, 0, TimeSpan.Zero), fixture.CommenceTime);
    }

    [Fact]
    public void Parses_only_h2h_outcomes_from_a_batched_odds_payload()
    {
        using var document = JsonDocument.Parse(OddsPayload);
        var quotes = OddsApiFootballOddsProvider.ParseOdds(document.RootElement, "soccer_germany_bundesliga");

        Assert.NotNull(quotes);
        Assert.Equal(3, quotes.Count);
        Assert.All(quotes, quote => Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", quote.ExternalEventId));
        Assert.Equal(1.95m, quotes.Single(quote => quote.OutcomeName == "Bayern Munich").Price);
        Assert.DoesNotContain(quotes, quote => quote.OutcomeName == "Over");
        Assert.All(quotes, quote => Assert.Equal(new DateTimeOffset(2026, 9, 11, 10, 5, 0, TimeSpan.Zero), quote.MarketLastUpdate));
    }

    [Fact]
    public void Bookmaker_only_timestamps_remain_distinguishable_from_market_level_MM_evidence()
    {
        using var document = JsonDocument.Parse(OddsPayload.Replace("\"last_update\": \"2026-09-11T10:05:00Z\",", ""));
        var quotes = OddsApiFootballOddsProvider.ParseOdds(document.RootElement, "soccer_germany_bundesliga")!;
        Assert.Equal(3, quotes.Count);
        Assert.All(quotes, quote => { Assert.Null(quote.MarketLastUpdate); Assert.Equal(new DateTimeOffset(2026, 9, 11, 10, 0, 0, TimeSpan.Zero), quote.LastUpdate); });
    }

    [Fact]
    public void Parses_completed_scores_by_matching_the_team_name()
    {
        using var document = JsonDocument.Parse(ScoresPayload);
        var scores = OddsApiFootballOddsProvider.ParseScores(document.RootElement, "soccer_germany_bundesliga");

        var score = Assert.Single(scores!);
        Assert.True(score.Completed);
        Assert.Equal(2, score.HomeScore);
        Assert.Equal(1, score.AwayScore);
    }

    [Fact]
    public void Dual_confirmation_keeps_only_identical_completed_readings()
    {
        var first = new FootballScoreEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", "soccer_germany_bundesliga",
            "Bayern Munich", "Borussia Dortmund", true, 2, 1, null);
        var matching = first;
        var drifted = first with { HomeScore = 3 };

        Assert.Single(OddsApiFootballOddsProvider.IntersectScores([first], [matching]));
        Assert.Empty(OddsApiFootballOddsProvider.IntersectScores([first], [drifted]));
        Assert.Empty(OddsApiFootballOddsProvider.IntersectScores([first], []));
    }

    [Theory]
    [InlineData("12")]
    [InlineData("""{"id":"1"}""")]
    [InlineData("null")]
    public void An_unusable_envelope_is_null_rather_than_an_empty_success(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        Assert.Null(OddsApiFootballOddsProvider.ParseEvents(document.RootElement, "soccer_germany_bundesliga"));
        Assert.Null(OddsApiFootballOddsProvider.ParseOdds(document.RootElement, "soccer_germany_bundesliga"));
        Assert.Null(OddsApiFootballOddsProvider.ParseScores(document.RootElement, "soccer_germany_bundesliga"));
    }

    [Fact]
    public void Live_request_paths_keep_the_v4_prefix()
    {
        var baseAddress = new Uri("https://api.the-odds-api.com/v4/");
        var resolved = OddsApiFootballOddsProvider.ResolveRequestUri(baseAddress,
            "sports/soccer_germany_bundesliga/events?dateFormat=iso");

        Assert.Equal("/v4/sports/soccer_germany_bundesliga/events", resolved.AbsolutePath);
        Assert.Equal("https://api.the-odds-api.com/v4/sports/soccer_germany_bundesliga/events?dateFormat=iso",
            resolved.ToString());
        Assert.Equal("/sports/soccer_germany_bundesliga/events",
            new Uri(baseAddress, "/sports/soccer_germany_bundesliga/events?dateFormat=iso").AbsolutePath);
        Assert.Throws<ArgumentException>(() =>
            OddsApiFootballOddsProvider.ResolveRequestUri(baseAddress,
                "/sports/soccer_germany_bundesliga/events?dateFormat=iso"));
    }

    [Theory]
    [InlineData("events", "eu", 0)]
    [InlineData("odds", "eu", 1)]
    [InlineData("odds", "eu,us", 2)]
    [InlineData("odds", "eu, eu", 1)]
    [InlineData("scores", "eu,us", 2)]
    public void Credit_estimates_scale_odds_by_distinct_regions(string requestType, string regions, int expected)
    {
        Assert.Equal(expected, OddsApiFootballOddsProvider.EstimatedCreditCost(requestType, regions));
    }

    [Fact]
    public async Task The_mock_catalog_is_deterministic_and_never_invents_a_completed_score_before_observation()
    {
        var origin = new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);
        var fixtures = MockFootballOddsProvider.Catalog(origin);
        var firstId = MockFootballOddsProvider.CatalogId(origin, "01");

        Assert.Equal(5, fixtures.Count);
        Assert.All(fixtures, fixture => Assert.StartsWith("soccer_", fixture.SportKey, StringComparison.Ordinal));
        Assert.Equal(firstId, fixtures[0].ExternalEventId);
        Assert.Equal(32, firstId.Length);
        Assert.Equal(origin.AddHours(3), fixtures[0].CommenceTime);

        var provider = new MockFootballOddsProvider(new FixedClock(origin));
        var scores = await provider.FetchConfirmedScoresAsync("soccer_germany_bundesliga",
            [firstId], 1);
        Assert.True(scores.IsAvailable);
        Assert.False(scores.Scores!.Single().Completed);

        var later = new MockFootballOddsProvider(new FixedClock(origin.AddHours(5)));
        var completed = await later.FetchConfirmedScoresAsync("soccer_germany_bundesliga",
            [firstId], 1);
        Assert.True(completed.Scores!.Single().Completed);
        Assert.NotNull(completed.Scores!.Single().HomeScore);
    }

    [Fact]
    public async Task Overnight_mock_fixtures_keep_their_original_kickoff_after_midnight()
    {
        var friday = new DateTimeOffset(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);
        var saturdayMorning = new DateTimeOffset(2026, 9, 12, 4, 0, 0, TimeSpan.Zero);
        var overnight = MockFootballOddsProvider.Catalog(friday)
            .Single(fixture => fixture.ExternalEventId.EndsWith("03", StringComparison.Ordinal));

        Assert.Equal(new DateTimeOffset(2026, 9, 12, 2, 0, 0, TimeSpan.Zero), overnight.CommenceTime);
        Assert.DoesNotContain(MockFootballOddsProvider.Catalog(saturdayMorning),
            fixture => fixture.ExternalEventId == overnight.ExternalEventId);

        var beforeKickoff = await new MockFootballOddsProvider(new FixedClock(saturdayMorning.AddHours(-3)))
            .FetchEventsAsync("soccer_germany_bundesliga");
        Assert.Contains(beforeKickoff.Fixtures!, fixture =>
            fixture.ExternalEventId == overnight.ExternalEventId && fixture.CommenceTime == overnight.CommenceTime);

        var scores = await new MockFootballOddsProvider(new FixedClock(saturdayMorning))
            .FetchConfirmedScoresAsync(overnight.SportKey, [overnight.ExternalEventId], 1);
        var score = Assert.Single(scores.Scores!);
        Assert.True(score.Completed);
        Assert.Equal(overnight.HomeTeam, score.HomeTeam);
        Assert.Equal(overnight.AwayTeam, score.AwayTeam);
        Assert.NotNull(score.HomeScore);
    }

    [Fact]
    public async Task Live_odds_requests_keep_v4_and_reserve_one_credit_per_region()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-odds-http-{Guid.NewGuid():N}").Options);
        var handler = new RecordingHandler(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("x-requests-last", "2");
            response.Headers.TryAddWithoutValidation("x-requests-used", "2");
            response.Headers.TryAddWithoutValidation("x-requests-remaining", "498");
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.the-odds-api.com/v4/") };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FootballOdds:ApiKey"] = "test-key",
            ["FootballOdds:Regions"] = "eu,us",
            ["FootballOdds:MonthlyCreditLimit"] = "500"
        }).Build();
        var clock = new FixedClock(new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero));
        var provider = new OddsApiFootballOddsProvider(http, new OddsApiCreditLedger(db, clock), db, clock,
            configuration);

        var result = await provider.FetchOddsAsync("soccer_germany_bundesliga",
            ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01"]);

        Assert.True(result.IsAvailable);
        Assert.NotNull(handler.LastRequestUri);
        Assert.Equal("/v4/sports/soccer_germany_bundesliga/odds", handler.LastRequestUri.AbsolutePath);
        Assert.Contains("regions=eu%2Cus", handler.LastRequestUri.Query, StringComparison.Ordinal);
        Assert.Equal(2, await db.FootballOddsMonthlyCreditUsages.AsNoTracking().Select(x => x.CreditsUsed).SingleAsync());
        Assert.Equal(2, result.CreditsUsed);
    }

    [Theory]
    [InlineData("odds", HttpStatusCode.OK)]
    [InlineData("odds", HttpStatusCode.BadGateway)]
    [InlineData("scores", HttpStatusCode.OK)]
    [InlineData("scores", HttpStatusCode.BadGateway)]
    public async Task Long_batched_requests_preserve_results_and_credit_logs(string requestType, HttpStatusCode status)
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var eventCount = requestType == "odds" ? 20 : 40;
        var eventIds = Enumerable.Range(2, eventCount - 1).Select(value => value.ToString("x32"))
            .Prepend("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01").ToArray();
        var successful = status == HttpStatusCode.OK;
        var cost = requestType == "odds" ? 1 : 2;
        var requests = 0;
        using var handler = new RecordingHandler(_ =>
        {
            requests++;
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(requestType == "odds" ? OddsPayload : ScoresPayload,
                    Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("x-requests-last", cost.ToString());
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.the-odds-api.com/v4/") };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FootballOdds:ApiKey"] = "test-key"
        }).Build();
        var clock = new FixedClock(new DateTimeOffset(2026, 9, 12, 18, 30, 0, TimeSpan.Zero));
        var provider = new OddsApiFootballOddsProvider(http, new OddsApiCreditLedger(db, clock), db, clock,
            configuration);

        if (requestType == "odds")
        {
            var result = await provider.FetchOddsAsync("soccer_germany_bundesliga", eventIds);
            Assert.Equal(successful, result.IsAvailable);
            if (successful)
            {
                Assert.Equal(3, result.Quotes!.Count);
                Assert.Contains(eventIds[^1], Uri.UnescapeDataString(result.SourceUrl!));
            }
        }
        else
        {
            var result = await provider.FetchConfirmedScoresAsync("soccer_germany_bundesliga", eventIds, 3);
            Assert.Equal(successful, result.IsAvailable);
            if (successful)
            {
                Assert.Single(result.Scores!);
                Assert.Contains(eventIds[^1], Uri.UnescapeDataString(result.SourceUrl!));
                Assert.Contains(eventIds[^1], Uri.UnescapeDataString(result.VerificationSourceUrl!));
            }
        }

        Assert.Equal(requestType == "scores" && successful ? 2 : 1, requests);
        Assert.NotNull(handler.LastRequestUri);
        Assert.Contains($"eventIds={string.Join(',', eventIds)}",
            Uri.UnescapeDataString(handler.LastRequestUri.Query), StringComparison.Ordinal);
        var logs = await db.FootballOddsApiRequestLogs.AsNoTracking().ToListAsync();
        Assert.Equal(requests, logs.Count);
        Assert.All(logs, entry =>
        {
            Assert.InRange(entry.Endpoint.Length, 1, 400);
            Assert.StartsWith($"sports/soccer_germany_bundesliga/{requestType}?", entry.Endpoint, StringComparison.Ordinal);
            Assert.DoesNotContain("test-key", entry.Endpoint, StringComparison.Ordinal);
            Assert.Equal(successful, entry.Success);
            Assert.Equal((int)status, entry.HttpStatus);
            Assert.Equal(cost, entry.CreditsUsed);
        });
        Assert.Equal(cost * requests,
            await db.FootballOddsMonthlyCreditUsages.AsNoTracking().Select(x => x.CreditsUsed).SingleAsync());
    }

    [Fact]
    public async Task Missing_key_transport_failure_and_invalid_headers_preserve_quota_and_redact_diagnostics()
    {
        await using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const string fixtureKey = "only-a-test-credential";
        var count = 0;
        using var http = new HttpClient(new RecordingHandler(request =>
        {
            count++;
            Assert.Equal(fixtureKey, request.Headers.GetValues("x-api-key").Single());
            Assert.DoesNotContain(fixtureKey, request.RequestUri!.OriginalString, StringComparison.Ordinal);
            if (count == 1) throw new HttpRequestException($"deliberately echoed header {fixtureKey}");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.TryAddWithoutValidation("x-requests-last", "-1");
            response.Headers.TryAddWithoutValidation("x-requests-remaining", "-1");
            return response;
        })) { BaseAddress = new Uri("https://league.example/v4/") };
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var clock = new FixedClock(new DateTimeOffset(2026, 9, 11, 10, 0, 0, TimeSpan.Zero));
        IFootballOddsProvider provider = new OddsApiFootballOddsProvider(http, new OddsApiCreditLedger(db, clock), db, clock, config);
        Assert.False(provider.SuppliesRegulationTimeScores);
        Assert.False((await provider.FetchOddsAsync("soccer_test", ["match"])).IsAvailable);
        Assert.Empty(await db.FootballOddsMonthlyCreditUsages.ToListAsync());
        Assert.Equal(0, count);
        config["FootballOdds:ApiKey"] = fixtureKey;
        var failure = await provider.FetchOddsAsync("soccer_test", ["match"]);
        Assert.False(failure.IsAvailable);
        Assert.DoesNotContain(fixtureKey, failure.RetryableError!);
        var recovered = await provider.FetchOddsAsync("soccer_test", ["match"]);
        Assert.True(recovered.IsAvailable);
        Assert.Equal(1, recovered.CreditsUsed);
        Assert.Null(recovered.CreditsRemaining);
        Assert.Equal(2, (await db.FootballOddsMonthlyCreditUsages.SingleAsync()).CreditsUsed);
        Assert.All(await db.FootballOddsApiRequestLogs.ToListAsync(), row =>
            Assert.DoesNotContain(fixtureKey, row.Endpoint + row.Error));
    }

    [Fact]
    public void Ambiguous_duplicate_event_ids_are_excluded_from_odds_and_both_score_confirmations()
    {
        using var original = JsonDocument.Parse(OddsPayload);
        var item = original.RootElement[0].GetRawText();
        using var duplicate = JsonDocument.Parse($"[{item},{item}]");
        Assert.Empty(OddsApiFootballOddsProvider.ParseOdds(duplicate.RootElement, "soccer_test")!);
        var now = DateTimeOffset.UnixEpoch;
        var score = new FootballScoreEntry("match", "soccer_test", "Home", "Away", true, 2, 0, now, now);
        Assert.Empty(OddsApiFootballOddsProvider.IntersectScores([score], [score, score]));
        Assert.Empty(OddsApiFootballOddsProvider.IntersectScores([score, score], [score]));
        Assert.Empty(OddsApiFootballOddsProvider.IntersectScores([score], [score with { Kickoff = now.AddHours(1) }]));
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }
}
