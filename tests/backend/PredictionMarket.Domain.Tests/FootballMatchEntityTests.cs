using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class FootballMatchEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = new(2026, 9, 12, 16, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_match_is_discovered_and_has_no_market_group()
    {
        var match = Create();

        Assert.Equal(FootballMatchStatus.Discovered, match.Status);
        Assert.False(match.HasMarkets);
        Assert.False(match.IsActive);
        Assert.Equal("oddsapi", match.Provider);
        Assert.Equal(FootballMatch.SportSoccer, match.Sport);
        Assert.Equal(Kickoff, match.CommenceTime);
    }

    [Fact]
    public void A_kickoff_that_is_not_utc_is_rejected()
    {
        Assert.Throws<DomainException>(() => FootballMatch.Create("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "Borussia Dortmund",
            new DateTimeOffset(2026, 9, 12, 18, 30, 0, TimeSpan.FromHours(2)), Now));
    }

    [Fact]
    public void Home_and_away_must_be_different()
    {
        Assert.Throws<DomainException>(() => FootballMatch.Create("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "bayern munich", Kickoff, Now));
    }

    [Fact]
    public void Only_soccer_sport_keys_and_supported_providers_are_accepted()
    {
        Assert.Throws<DomainException>(() => FootballMatch.Create("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "basketball_nba", "NBA", "Home", "Away", Kickoff, Now));
        Assert.Throws<DomainException>(() => FootballMatch.Create("other", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "soccer_germany_bundesliga", "Bundesliga", "Home", "Away", Kickoff, Now));
    }

    [Fact]
    public void Identity_fields_stay_editable_until_the_market_group_exists()
    {
        var match = Create();

        match.ApplyFixtureReading("soccer_germany_bundesliga", "Bundesliga", "Bayern", "Dortmund",
            Kickoff.AddMinutes(30), Now);

        Assert.Equal("Bayern", match.HomeTeam);
        Assert.Equal(Kickoff.AddMinutes(30), match.CommenceTime);
        Assert.Null(match.ProviderDriftNote);
    }

    [Fact]
    public void After_the_market_group_exists_a_revised_kickoff_is_recorded_but_never_applied()
    {
        var match = WithMarkets();

        match.ApplyFixtureReading("soccer_germany_bundesliga", "Bundesliga", "Bayern Munich", "Borussia Dortmund",
            Kickoff.AddHours(1), Now);

        Assert.Equal(Kickoff, match.CommenceTime);
        Assert.NotNull(match.ProviderDriftNote);
        Assert.Contains("kickoff moved", match.ProviderDriftNote, StringComparison.Ordinal);
        Assert.Contains("frozen basis is unchanged", match.ProviderDriftNote, StringComparison.Ordinal);
    }

    [Fact]
    public void A_match_can_only_receive_one_market_group()
    {
        var match = WithMarkets();

        Assert.Throws<DomainException>(() => match.AttachMarketGroup(Guid.NewGuid(), FootballProbabilitySource.Fallback, Now));
    }

    [Fact]
    public void Attaching_the_market_group_clears_the_skip_reason()
    {
        var match = Create();
        match.RecordSkipReason("Active football events already at the configured cap of 20.", Now);

        match.AttachMarketGroup(Guid.NewGuid(), FootballProbabilitySource.ConsensusOdds, Now);

        Assert.Null(match.SkipReason);
        Assert.Equal(FootballMatchStatus.MarketsCreated, match.Status);
        Assert.True(match.IsActive);
    }

    [Fact]
    public void A_match_without_markets_cannot_record_a_score()
    {
        Assert.Throws<DomainException>(() => Create().RecordScore(1, 0, null, null, Kickoff.AddHours(2)));
    }

    [Fact]
    public void Recording_a_score_does_not_select_a_winner()
    {
        var match = WithMarkets();

        match.RecordScore(2, 1, "https://odds.test/scores", "https://odds.test/scores#verify", Kickoff.AddHours(2));

        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
        Assert.Null(match.Result);
        Assert.Equal(FootballMatchStatus.MarketsCreated, match.Status);
    }

    [Fact]
    public void Resolution_requires_both_scores_and_keeps_the_evidence()
    {
        var match = WithMarkets();
        match.RecordScore(1, 1, "https://odds.test/scores", null, Kickoff.AddHours(2));

        match.MarkResolved(FootballMatchWinner.Draw, """{"Winner":"Draw"}""", Kickoff.AddHours(2));

        Assert.Equal(FootballMatchStatus.Resolved, match.Status);
        Assert.Equal(FootballMatchWinner.Draw, match.Result);
        Assert.False(match.IsActive);
        Assert.NotNull(match.EvidenceJson);
    }

    [Fact]
    public void A_resolved_match_cannot_resolve_without_scores()
    {
        var match = WithMarkets();

        Assert.Throws<DomainException>(() => match.MarkResolved(FootballMatchWinner.Home, "{}", Kickoff.AddHours(2)));
    }

    [Fact]
    public void Retry_accounting_is_monotonic_and_must_be_scheduled_in_the_future()
    {
        var match = WithMarkets();

        Assert.Throws<DomainException>(() => match.ScheduleRetry("missing score", Now, Now));
        match.ScheduleRetry("missing score", Now.AddMinutes(30), Now);

        Assert.Equal(1, match.Attempts);
        Assert.Equal(Now.AddMinutes(30), match.NextAttemptAt);
        Assert.Equal("missing score", match.LastError);
    }

    [Fact]
    public void A_quote_stores_only_a_positive_h2h_price()
    {
        var quote = FootballOddsQuote.Create(Guid.NewGuid(), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", "pinnacle", "H2H",
            "Bayern Munich", 2.10m, Now, Now);

        Assert.Equal("h2h", quote.Market);
        Assert.Equal(2.10m, quote.Price);
        Assert.Throws<DomainException>(() => FootballOddsQuote.Create(Guid.NewGuid(),
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", "pinnacle", "totals", "Over", 1.90m, Now, Now));
        Assert.Throws<DomainException>(() => FootballOddsQuote.Create(Guid.NewGuid(),
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", "pinnacle", "h2h", "Bayern Munich", 0m, Now, Now));
    }

    [Fact]
    public void Monthly_credit_reservation_refuses_to_cross_the_limit()
    {
        var usage = FootballOddsMonthlyCreditUsage.Create(2026, 9, 498, Now);

        Assert.True(usage.TryReserve(2, 500, Now));
        Assert.Equal(500, usage.CreditsUsed);
        Assert.False(usage.TryReserve(1, 500, Now));
        Assert.Equal(500, usage.CreditsUsed);
    }

    [Fact]
    public void A_binary_football_market_requires_the_source_binding_before_it_can_open()
    {
        var category = Category.Create("sports", "Спорт");
        var predictionEvent = PredictionEvent.Create(category.Id, "fb-oddsapi-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
            "Bayern vs Dortmund", null, Now);
        var market = Market.Create(predictionEvent.Id, "fb-oddsapi-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01-home",
            "Will Bayern win?", "Rules", MarketTemplate.FootballMatch, Now, Kickoff, Now, Kickoff.AddMinutes(-5));

        Assert.Throws<DomainException>(() => market.Open(Now));
        market.ConfigureFootballMatch("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", Kickoff.AddHours(2));
        market.AddOutcome("yes", "Да", 4_000, 0);
        market.AddOutcome("no", "Нет", 6_000, 1);
        market.Open(Now);

        Assert.Equal("oddsapi", market.SourceProvider);
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", market.SourceSymbol);
        Assert.Equal("match", market.SourceInterval);
        Assert.True(MarketConstants.SupportsParticipantMint(MarketTemplate.FootballMatch, 2));
    }

    private static FootballMatch Create() =>
        FootballMatch.Create("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", "soccer_germany_bundesliga",
            "Bundesliga", "Bayern Munich", "Borussia Dortmund", Kickoff, Now);

    private static FootballMatch WithMarkets()
    {
        var match = Create();
        match.AttachMarketGroup(Guid.NewGuid(), FootballProbabilitySource.ConsensusOdds, Now);
        return match;
    }
}
