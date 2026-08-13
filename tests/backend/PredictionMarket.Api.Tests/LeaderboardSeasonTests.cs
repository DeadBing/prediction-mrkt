namespace PredictionMarket.Api.Tests;

public sealed class LeaderboardSeasonTests
{
    private static readonly DateTimeOffset EarliestSettledAt = new(2026, 2, 3, 9, 15, 0, TimeSpan.Zero);

    [Fact]
    public void Month_season_describes_the_month_the_entries_come_from()
    {
        var start = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);

        var season = ProfileEndpoints.BuildSeason("month", start, EarliestSettledAt);

        Assert.Equal("2026-m08", season.Id);
        Assert.Equal(start, season.StartsAt);
        Assert.Equal(start.AddMonths(1), season.EndsAt);
    }

    [Fact]
    public void Week_season_describes_the_week_the_entries_come_from()
    {
        var start = new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.Zero);

        var season = ProfileEndpoints.BuildSeason("week", start, EarliestSettledAt);

        Assert.StartsWith("2026-w", season.Id, StringComparison.Ordinal);
        Assert.Equal(start, season.StartsAt);
        Assert.Equal(start.AddDays(7), season.EndsAt);
    }

    [Fact]
    public void All_time_season_has_no_end_and_starts_at_the_earliest_counted_result()
    {
        var season = ProfileEndpoints.BuildSeason("all", DateTimeOffset.UnixEpoch, EarliestSettledAt);

        Assert.Equal("all-time", season.Id);
        Assert.Null(season.EndsAt);
        // The Unix epoch would render as a January 1970 start date on the leaderboard.
        Assert.Equal(EarliestSettledAt, season.StartsAt);
        Assert.NotEqual(DateTimeOffset.UnixEpoch, season.StartsAt);
    }

    [Fact]
    public void Season_window_never_contradicts_the_requested_period()
    {
        var august = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        var week = new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.Zero);

        var monthSeason = ProfileEndpoints.BuildSeason("month", august, EarliestSettledAt);
        var weekSeason = ProfileEndpoints.BuildSeason("week", week, EarliestSettledAt);

        // A quarter-long window under a weekly or monthly request was the original defect.
        Assert.Equal(TimeSpan.FromDays(7), weekSeason.EndsAt!.Value - weekSeason.StartsAt);
        Assert.Equal(31, (monthSeason.EndsAt!.Value - monthSeason.StartsAt).Days);
        Assert.NotEqual(monthSeason.Id, weekSeason.Id);
        Assert.DoesNotContain("q", monthSeason.Id, StringComparison.OrdinalIgnoreCase);
    }
}
