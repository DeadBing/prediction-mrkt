using System.Text.Json;
using PredictionMarket.Application.Automation;
using PredictionMarket.Infrastructure.Automation;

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
    public void The_mock_catalog_is_deterministic_and_never_invents_a_completed_score_before_observation()
    {
        var origin = new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);
        var fixtures = MockFootballOddsProvider.Catalog(origin);

        Assert.Equal(5, fixtures.Count);
        Assert.All(fixtures, fixture => Assert.StartsWith("soccer_", fixture.SportKey, StringComparison.Ordinal));
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", fixtures[0].ExternalEventId);
        Assert.Equal(origin.AddHours(3), fixtures[0].CommenceTime);

        var provider = new MockFootballOddsProvider(new FixedClock(origin));
        var scores = provider.FetchConfirmedScoresAsync("soccer_germany_bundesliga",
            ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01"], 1).GetAwaiter().GetResult();
        Assert.True(scores.IsAvailable);
        Assert.False(scores.Scores!.Single().Completed);

        var later = new MockFootballOddsProvider(new FixedClock(origin.AddHours(5)));
        var completed = later.FetchConfirmedScoresAsync("soccer_germany_bundesliga",
            ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01"], 1).GetAwaiter().GetResult();
        Assert.True(completed.Scores!.Single().Completed);
        Assert.NotNull(completed.Scores!.Single().HomeScore);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
