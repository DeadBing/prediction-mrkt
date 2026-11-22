using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class FootballOddsPlannerTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 9, 12, 16, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Kickoff.AddHours(-3);

    [Fact]
    public void Plans_betting_close_at_kickoff_minus_cutoff_and_resolution_after_the_observation_delay()
    {
        var window = FootballMatchPlanner.TryPlan(Kickoff, Now,
            FootballMatchPlanner.DefaultBettingCutoff,
            FootballMatchPlanner.DefaultMinimumLead,
            FootballMatchPlanner.DefaultObservationDelay);

        Assert.NotNull(window);
        Assert.Equal(Now, window.OpensAt);
        Assert.Equal(Kickoff.AddMinutes(-5), window.TradingClosesAt);
        Assert.Equal(Kickoff, window.ClosesAt);
        Assert.Equal(Kickoff.AddHours(2), window.ExpectedResolutionAt);
    }

    [Fact]
    public void A_match_inside_the_minimum_lead_never_opens()
    {
        Assert.Null(FootballMatchPlanner.TryPlan(Kickoff, Kickoff.AddMinutes(-14),
            TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void A_match_that_has_already_started_never_opens()
    {
        Assert.Null(FootballMatchPlanner.TryPlan(Kickoff, Kickoff.AddMinutes(1),
            TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void SelectNearest_keeps_only_the_soonest_upcoming_fixtures_up_to_the_remaining_slots()
    {
        var fixtures = new[]
        {
            Fixture("c", Kickoff.AddHours(8)),
            Fixture("a", Kickoff.AddHours(2)),
            Fixture("past", Now.AddHours(-1)),
            Fixture("b", Kickoff.AddHours(2))
        };

        var selected = FootballMatchPlanner.SelectNearest(fixtures, Now, 2);

        Assert.Equal(["a", "b"], selected.Select(fixture => fixture.ExternalEventId));
    }

    [Fact]
    public void SelectNearest_returns_nothing_when_the_active_cap_is_full()
    {
        Assert.Empty(FootballMatchPlanner.SelectNearest([Fixture("a", Kickoff)], Now, 0));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(23, 1)]
    [InlineData(25, 2)]
    [InlineData(49, 3)]
    public void ScoreDaysFrom_widens_only_as_far_as_the_elapsed_window(int hoursAfterKickoff, int expected)
    {
        Assert.Equal(expected, FootballMatchPlanner.ScoreDaysFrom(Kickoff, Kickoff.AddHours(hoursAfterKickoff)));
    }

    [Fact]
    public void Identity_helpers_are_stable_and_lowercase()
    {
        Assert.Equal("football-match:v1:oddsapi:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            FootballMatchPlanner.AutomationKey("OddsApi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01"));
        Assert.Equal("fb-oddsapi-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            FootballMatchPlanner.EventSlug("OddsApi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01"));
        Assert.Equal("fb-oddsapi-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01-draw",
            FootballMatchPlanner.MarketSlug("OddsApi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", FootballMatchWinner.Draw));
        Assert.Equal("football:oddsapi:soccer_germany_bundesliga",
            FootballMatchPlanner.SeriesKey("OddsApi", "soccer_germany_bundesliga"));
    }

    [Fact]
    public void Consensus_odds_normalise_to_10_000_bps_and_never_invent_a_winner()
    {
        var snapshot = FootballMatchProbabilities.Resolve("Bayern Munich", "Borussia Dortmund",
        [
            new("id", "book-a", "Bayern Munich", 2.00m, Now),
            new("id", "book-a", "Draw", 3.50m, Now),
            new("id", "book-a", "Borussia Dortmund", 4.00m, Now),
            new("id", "book-b", "Bayern Munich", 2.20m, Now),
            new("id", "book-b", "Draw", 3.30m, Now),
            new("id", "book-b", "Borussia Dortmund", 3.80m, Now)
        ]);

        Assert.Equal(FootballProbabilitySource.ConsensusOdds, snapshot.Source);
        Assert.Equal(MarketConstants.ProbabilityBasisPoints,
            snapshot.HomeYesBps + snapshot.DrawYesBps + snapshot.AwayYesBps);
        Assert.True(snapshot.HomeYesBps > snapshot.AwayYesBps);
        Assert.InRange(snapshot.HomeYesBps, FootballMatchProbabilities.MinimumYesBps,
            FootballMatchProbabilities.MaximumYesBps);
    }

    [Fact]
    public void Extreme_favourite_odds_keep_the_three_yes_vectors_at_10_000_bps()
    {
        var snapshot = FootballMatchProbabilities.Resolve("Home", "Away",
        [
            new("id", "book", "Home", 1.01m, Now),
            new("id", "book", "Draw", 100m, Now),
            new("id", "book", "Away", 100m, Now)
        ]);

        Assert.Equal(FootballProbabilitySource.ConsensusOdds, snapshot.Source);
        Assert.Equal(MarketConstants.ProbabilityBasisPoints,
            snapshot.HomeYesBps + snapshot.DrawYesBps + snapshot.AwayYesBps);
        Assert.Equal(FootballMatchProbabilities.MinimumYesBps, snapshot.DrawYesBps);
        Assert.Equal(FootballMatchProbabilities.MinimumYesBps, snapshot.AwayYesBps);
        Assert.Equal(MarketConstants.ProbabilityBasisPoints - 2 * FootballMatchProbabilities.MinimumYesBps,
            snapshot.HomeYesBps);
        Assert.InRange(snapshot.HomeYesBps, FootballMatchProbabilities.MinimumYesBps,
            FootballMatchProbabilities.MaximumYesBps);
    }

    [Fact]
    public void Missing_or_unusable_odds_fall_back_to_the_documented_40_20_40_split()
    {
        Assert.Equal(FootballMatchProbabilities.Fallback,
            FootballMatchProbabilities.Resolve("Home", "Away", []));
        Assert.Equal(FootballMatchProbabilities.Fallback,
            FootballMatchProbabilities.Resolve("Home", "Away",
            [
                new("id", "book", "Home", 1.00m, Now),
                new("id", "book", "Draw", 3.00m, Now)
            ]));
        Assert.Equal(4_000, FootballMatchProbabilities.Fallback.HomeYesBps);
        Assert.Equal(2_000, FootballMatchProbabilities.Fallback.DrawYesBps);
        Assert.Equal(4_000, FootballMatchProbabilities.Fallback.AwayYesBps);
    }

    [Theory]
    [InlineData(2, 1, FootballMatchWinner.Home)]
    [InlineData(0, 0, FootballMatchWinner.Draw)]
    [InlineData(1, 3, FootballMatchWinner.Away)]
    public void Resolver_assigns_equality_to_draw(int home, int away, FootballMatchWinner expected)
    {
        Assert.Equal(expected, FootballMatchResolver.Decide(home, away));
    }

    [Fact]
    public void Copy_states_the_three_variant_questions_and_the_frozen_odds_note()
    {
        var title = FootballMatchCopy.MarketTitle(FootballMatchWinner.Home, "Bayern Munich", "Borussia Dortmund");
        var rules = FootballMatchCopy.MarketRules(FootballMatchWinner.Draw, "Bayern Munich", "Borussia Dortmund",
            "Bundesliga", Kickoff, Kickoff.AddMinutes(-5), Kickoff.AddHours(2),
            FootballProbabilitySource.ConsensusOdds);

        Assert.Contains("Bayern Munich", title, StringComparison.Ordinal);
        Assert.Contains("ничью", FootballMatchCopy.MarketTitle(FootballMatchWinner.Draw, "Bayern Munich", "Borussia Dortmund"),
            StringComparison.Ordinal);
        Assert.Contains("консенсуса коэффициентов", rules, StringComparison.Ordinal);
        Assert.Contains("за 90 минут с компенсированным временем", rules, StringComparison.Ordinal);
        Assert.Contains("два разных администратора", rules, StringComparison.Ordinal);
        Assert.Contains("никогда не выбирают победителя", rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_team_and_league_names_fit_the_event_and_market_titles_without_splitting_characters()
    {
        var team = string.Concat(Enumerable.Repeat("⚽🏟️", 28));
        var league = new string('Л', 120);
        var titles = FootballMatchPlanner.Variants.Select(variant => FootballMatchCopy.MarketTitle(variant, team, team))
            .Append(FootballMatchCopy.EventTitle(team, team, league));
        foreach (var title in titles)
        {
            Assert.InRange(title.Length, 1, 200);
            Assert.EndsWith("…", title);
            Assert.Equal(title, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(title)));
        }
    }

    private static FootballFixtureEntry Fixture(string id, DateTimeOffset commence) =>
        new(id, "soccer_germany_bundesliga", "Bundesliga", "Home", "Away", commence);
}
