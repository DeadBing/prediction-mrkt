using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class NaturalMarketPlannerTests
{
    // ---------------------------------------------------------------- rounding

    [Theory]
    [InlineData(6.4, 6)]
    [InlineData(6.5, 7)]
    [InlineData(6.8, 7)]
    [InlineData(33.4, 33)]
    [InlineData(33.5, 34)]
    [InlineData(33.6, 34)]
    [InlineData(7.5, 8)]
    [InlineData(0.5, 1)]
    [InlineData(0.4, 0)]
    public void Half_rounds_up(decimal value, int expected) =>
        Assert.Equal(expected, NaturalRounding.RoundHalfUp(value));

    /// <summary>
    /// Half rounds toward positive infinity, so a negative half rounds toward zero. This is deliberately not
    /// "away from zero", which would turn a -3.5 °C forecast into a -4 °C threshold.
    /// </summary>
    [Theory]
    [InlineData(-3.4, -3)]
    [InlineData(-3.5, -3)]
    [InlineData(-3.6, -4)]
    [InlineData(-0.5, 0)]
    [InlineData(-0.6, -1)]
    public void A_negative_half_rounds_toward_zero(decimal value, int expected) =>
        Assert.Equal(expected, NaturalRounding.RoundHalfUp(value));

    // ---------------------------------------------------------------- statistics

    [Fact]
    public void An_odd_sample_median_is_its_central_value() =>
        Assert.Equal(5m, NaturalStatistics.Median([7m, 3m, 5m]));

    [Fact]
    public void An_even_sample_median_averages_the_two_central_values() =>
        Assert.Equal(7.5m, NaturalStatistics.Median([5m, 7m, 8m, 12m]));

    [Fact]
    public void A_median_does_not_depend_on_the_input_order() =>
        Assert.Equal(NaturalStatistics.Median([5.4m, 6.1m, 4.8m, 7.0m]),
            NaturalStatistics.Median([7.0m, 4.8m, 6.1m, 5.4m]));

    [Fact]
    public void An_empty_sample_has_no_median() =>
        Assert.Throws<DomainException>(() => NaturalStatistics.Median([]));

    // ---------------------------------------------------------------- probability

    [Theory]
    [InlineData(12, 24, 5_000)]
    [InlineData(24, 24, 10_000)]
    [InlineData(0, 24, 0)]
    [InlineData(13, 24, 5_417)]
    [InlineData(1, 3, 3_333)]
    public void A_raw_probability_is_the_share_of_the_sample_in_basis_points(int matching, int total, int expected) =>
        Assert.Equal(expected, NaturalProbability.RawBps(matching, total));

    [Fact]
    public void A_raw_probability_requires_a_sample_the_count_can_belong_to()
    {
        Assert.Throws<DomainException>(() => NaturalProbability.RawBps(1, 0));
        Assert.Throws<DomainException>(() => NaturalProbability.RawBps(25, 24));
        Assert.Throws<DomainException>(() => NaturalProbability.RawBps(-1, 24));
    }

    /// <summary>A published probability is never certain in either direction, and is never silently 50%.</summary>
    [Theory]
    [InlineData(0, 500)]
    [InlineData(400, 500)]
    [InlineData(500, 500)]
    [InlineData(5_417, 5_417)]
    [InlineData(9_500, 9_500)]
    [InlineData(9_677, 9_500)]
    [InlineData(10_000, 9_500)]
    public void A_published_probability_is_clamped_to_five_and_ninety_five_percent(int raw, int expected) =>
        Assert.Equal(expected, NaturalProbability.ClampBps(raw));

    // ---------------------------------------------------------------- earthquake thresholds

    [Fact]
    public void Earthquake_thresholds_are_the_rounded_medians_of_the_history()
    {
        // Twelve months of 6.x and twelve of 7.x makes the magnitude median 6.5, which rounds up to 7.
        var magnitudes = Enumerable.Repeat(6.4m, 12).Concat(Enumerable.Repeat(7.2m, 12)).ToArray();
        // Twelve months of 7 and twelve of 8 makes the count median 7.5, which rounds up to 8.
        var counts = Enumerable.Repeat(7, 12).Concat(Enumerable.Repeat(8, 12)).ToArray();

        var thresholds = NaturalEarthquakeThresholds.FromHistory(magnitudes, counts);

        Assert.NotNull(thresholds);
        Assert.Equal(7, thresholds.CalculatedMagnitude);
        Assert.Equal(8, thresholds.CalculatedCount);
        // Twelve of the twenty-four months reached magnitude 7 and twelve reached eight events.
        Assert.Equal(5_000, thresholds.MagnitudeRawProbabilityBps);
        Assert.Equal(5_000, thresholds.MagnitudeBaseProbabilityBps);
        Assert.Equal(5_000, thresholds.CountRawProbabilityBps);
        Assert.Equal(5_000, thresholds.CountBaseProbabilityBps);
    }

    [Fact]
    public void A_quake_free_month_contributes_a_zero_and_lowers_the_median()
    {
        var magnitudes = Enumerable.Repeat(0m, 13).Concat(Enumerable.Repeat(6m, 11)).ToArray();
        var counts = Enumerable.Repeat(0, 13).Concat(Enumerable.Repeat(9, 11)).ToArray();

        // The median of a history where most months are empty rounds to zero, which is not a tradeable question.
        Assert.Null(NaturalEarthquakeThresholds.FromHistory(magnitudes, counts));
    }

    [Fact]
    public void A_history_where_only_one_question_is_degenerate_is_still_refused()
    {
        var magnitudes = Enumerable.Repeat(5m, 24).ToArray();
        var counts = Enumerable.Repeat(0, 24).ToArray();

        Assert.Null(NaturalEarthquakeThresholds.FromHistory(magnitudes, counts));
    }

    [Fact]
    public void An_extreme_history_is_published_at_the_clamped_probability_and_keeps_its_raw_value()
    {
        // Every month reached the median magnitude, so the raw probability is certainty and the published one is 95%.
        var thresholds = NaturalEarthquakeThresholds.FromHistory(
            Enumerable.Repeat(6m, 24).ToArray(), Enumerable.Repeat(10, 24).ToArray());

        Assert.NotNull(thresholds);
        Assert.Equal(10_000, thresholds.MagnitudeRawProbabilityBps);
        Assert.Equal(9_500, thresholds.MagnitudeBaseProbabilityBps);
    }

    [Fact]
    public void Misaligned_history_series_are_refused() =>
        Assert.Throws<DomainException>(() => NaturalEarthquakeThresholds.FromHistory([5m, 6m], [1]));

    // ---------------------------------------------------------------- earthquake windows

    [Fact]
    public void The_traded_month_uses_the_utc_calendar_and_resolves_after_the_month_ends()
    {
        var now = new DateTimeOffset(2026, 4, 1, 0, 3, 0, TimeSpan.Zero);

        var period = NaturalEarthquakePlanner.Describe(now, TimeSpan.FromHours(12), 24);

        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), period.PeriodStart);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), period.PeriodEnd);
        // The requirement resolves on the first of the next month after 12:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero), period.ExpectedResolutionAt);
        Assert.Equal("202604", period.MonthToken);
    }

    [Fact]
    public void The_history_window_is_the_twenty_four_months_that_precede_the_traded_month()
    {
        var period = NaturalEarthquakePlanner.Describe(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero),
            TimeSpan.FromHours(12), 24);

        // 1 April 2024 through 31 March 2026, expressed as the half-open window [2024-04-01, 2026-04-01).
        Assert.Equal(new DateTimeOffset(2024, 4, 1, 0, 0, 0, TimeSpan.Zero), period.HistoryStart);
        Assert.Equal(period.PeriodStart, period.HistoryEnd);
        Assert.Equal(24, period.HistoryMonths);

        var months = NaturalEarthquakePlanner.HistoryMonthStarts(period);
        Assert.Equal(24, months.Count);
        Assert.Equal(period.HistoryStart, months[0]);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), months[^1]);
        Assert.DoesNotContain(period.PeriodStart, months);
    }

    [Fact]
    public void A_month_may_only_open_inside_its_creation_grace()
    {
        var monthStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
        var grace = TimeSpan.FromHours(6);

        Assert.NotNull(NaturalEarthquakePlanner.TryPlanCurrent(monthStart, grace, TimeSpan.FromHours(12), 24));
        Assert.NotNull(NaturalEarthquakePlanner.TryPlanCurrent(monthStart + grace - TimeSpan.FromSeconds(1), grace,
            TimeSpan.FromHours(12), 24));
        // Exactly at the deadline the month is already partly unobserved, so it must not open.
        Assert.Null(NaturalEarthquakePlanner.TryPlanCurrent(monthStart + grace, grace, TimeSpan.FromHours(12), 24));
        Assert.Null(NaturalEarthquakePlanner.TryPlanCurrent(monthStart + grace + TimeSpan.FromHours(1), grace,
            TimeSpan.FromHours(12), 24));
    }

    [Fact]
    public void A_traded_month_at_a_year_boundary_still_spans_exactly_one_calendar_month()
    {
        var period = NaturalEarthquakePlanner.Describe(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero),
            TimeSpan.FromHours(12), 24);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), period.PeriodStart);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), period.PeriodEnd);
        Assert.Equal(new DateTimeOffset(2024, 12, 1, 0, 0, 0, TimeSpan.Zero), period.HistoryStart);
    }

    // ---------------------------------------------------------------- earthquake resolution

    [Theory]
    [InlineData(7.0, 7, true)]
    [InlineData(7.1, 7, true)]
    [InlineData(6.9, 7, false)]
    [InlineData(0.0, 7, false)]
    public void The_magnitude_question_is_answered_by_the_observed_maximum(decimal observed, int threshold, bool yes) =>
        Assert.Equal(yes, NaturalEarthquakeResolver.MagnitudeYes(observed, threshold));

    [Theory]
    [InlineData(8, 8, true)]
    [InlineData(9, 8, true)]
    [InlineData(7, 8, false)]
    [InlineData(0, 8, false)]
    public void The_count_question_is_answered_by_the_observed_count(int observed, int threshold, bool yes) =>
        Assert.Equal(yes, NaturalEarthquakeResolver.CountYes(observed, threshold));

    // ---------------------------------------------------------------- weather windows

    [Fact]
    public void A_city_opens_tomorrow_only_once_its_local_creation_time_has_passed()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var noon = new TimeOnly(12, 0);
        // 4 August 2026, 11:59 and 12:00 Asia/Tokyo.
        var beforeNoon = new DateTimeOffset(2026, 8, 4, 11, 59, 0, TimeSpan.FromHours(9)).ToUniversalTime();
        var atNoon = new DateTimeOffset(2026, 8, 4, 12, 0, 0, TimeSpan.FromHours(9)).ToUniversalTime();

        Assert.Null(NaturalWeatherPlanner.TryPlanNextDay(zone, beforeNoon, noon, TimeSpan.FromMinutes(5),
            TimeSpan.FromHours(6), TimeSpan.FromMinutes(15)));
        var window = NaturalWeatherPlanner.TryPlanNextDay(zone, atNoon, noon, TimeSpan.FromMinutes(5),
            TimeSpan.FromHours(6), TimeSpan.FromMinutes(15));

        Assert.NotNull(window);
        Assert.Equal(new DateOnly(2026, 8, 5), window.TargetDate);
        Assert.Equal(atNoon, window.OpensAt);
        // Betting stops five minutes before the local target day begins.
        Assert.Equal(new DateTimeOffset(2026, 8, 4, 23, 55, 0, TimeSpan.FromHours(9)).ToUniversalTime(), window.TradingClosesAt);
        // Observation runs through the whole local day.
        Assert.Equal(new DateTimeOffset(2026, 8, 6, 0, 0, 0, TimeSpan.FromHours(9)).ToUniversalTime(), window.ClosesAt);
        // Settlement waits six hours after the local day, which is 06:00 local on 6 August.
        Assert.Equal(new DateTimeOffset(2026, 8, 6, 6, 0, 0, TimeSpan.FromHours(9)).ToUniversalTime(), window.ExpectedResolutionAt);
    }

    [Fact]
    public void A_market_is_never_created_for_a_local_day_that_has_already_started()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var targetDate = new DateOnly(2026, 8, 5);
        var dayStart = new DateTimeOffset(2026, 8, 5, 0, 0, 0, TimeSpan.FromHours(9)).ToUniversalTime();

        Assert.NotNull(NaturalWeatherPlanner.Describe(zone, targetDate, dayStart.AddMinutes(-6),
            TimeSpan.FromMinutes(5), TimeSpan.FromHours(6)));
        // At the betting boundary and beyond there is no tradeable window left.
        Assert.Null(NaturalWeatherPlanner.Describe(zone, targetDate, dayStart.AddMinutes(-5),
            TimeSpan.FromMinutes(5), TimeSpan.FromHours(6)));
        Assert.Null(NaturalWeatherPlanner.Describe(zone, targetDate, dayStart,
            TimeSpan.FromMinutes(5), TimeSpan.FromHours(6)));
        Assert.Null(NaturalWeatherPlanner.Describe(zone, targetDate, dayStart.AddHours(3),
            TimeSpan.FromMinutes(5), TimeSpan.FromHours(6)));
    }

    [Fact]
    public void A_window_with_less_trading_time_than_the_minimum_lead_is_not_planned()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var noon = new TimeOnly(12, 0);
        // 23:51 local leaves four minutes of trading before the 23:55 betting boundary.
        var lateEvening = new DateTimeOffset(2026, 8, 4, 23, 51, 0, TimeSpan.FromHours(9)).ToUniversalTime();

        Assert.Null(NaturalWeatherPlanner.TryPlanNextDay(zone, lateEvening, noon, TimeSpan.FromMinutes(5),
            TimeSpan.FromHours(6), TimeSpan.FromMinutes(15)));
        Assert.NotNull(NaturalWeatherPlanner.TryPlanNextDay(zone, lateEvening, noon, TimeSpan.FromMinutes(5),
            TimeSpan.FromHours(6), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void A_local_day_that_loses_an_hour_is_shorter_than_twenty_four_hours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var springForward = new DateOnly(2026, 3, 8);

        var start = NaturalTimeZone.LocalDayStartUtc(zone, springForward);
        var end = NaturalTimeZone.LocalDayStartUtc(zone, springForward.AddDays(1));

        Assert.Equal(TimeSpan.FromHours(23), end - start);
    }

    [Fact]
    public void A_local_day_that_gains_an_hour_is_longer_than_twenty_four_hours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var fallBack = new DateOnly(2026, 11, 1);

        var start = NaturalTimeZone.LocalDayStartUtc(zone, fallBack);
        var end = NaturalTimeZone.LocalDayStartUtc(zone, fallBack.AddDays(1));

        Assert.Equal(TimeSpan.FromHours(25), end - start);
    }

    /// <summary>
    /// Some zones move their clock at midnight, so the first instant of a local date may not be 00:00 at all. The day
    /// then starts at the first instant that does exist, never at a guessed one.
    /// </summary>
    [Fact]
    public void A_local_day_whose_midnight_does_not_exist_starts_at_the_first_instant_that_does()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
        var transition = new DateOnly(2026, 9, 6);
        var midnight = transition.ToDateTime(TimeOnly.MinValue);
        Assert.True(zone.IsInvalidTime(midnight),
            "the fixture date must be a midnight spring-forward gap in this host's time zone data");

        var start = NaturalTimeZone.LocalDayStartUtc(zone, transition);

        // The clock jumps from 00:00 to 01:00, so the day begins at 01:00 local.
        Assert.Equal(new TimeSpan(1, 0, 0), TimeZoneInfo.ConvertTime(start, zone).TimeOfDay);
        Assert.Equal(transition, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime));
    }

    [Fact]
    public void An_unavailable_time_zone_is_rejected_rather_than_guessed() =>
        Assert.Throws<DomainException>(() => NaturalTimeZone.Resolve("Mars/Olympus_Mons"));

    [Fact]
    public void Settlement_is_due_a_fixed_delay_after_the_local_day()
    {
        var dayEnd = new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.Zero);

        Assert.Equal(dayEnd.AddHours(6), NaturalWeatherPlanner.SettlementDueAt(dayEnd, TimeSpan.FromHours(6)));
        Assert.Equal(dayEnd.AddHours(6), NaturalWeatherPlanner.SettlementDueAt(dayEnd, TimeSpan.Zero));
    }

    // ---------------------------------------------------------------- ensemble probability

    [Fact]
    public void Ensemble_probabilities_count_the_members_that_satisfy_each_threshold()
    {
        // Six of ten members reach 34 °C; three of ten fall to 24 °C.
        var members = new List<NaturalEnsembleMember>();
        for (var index = 0; index < 6; index++) members.Add(new NaturalEnsembleMember($"member{index:00}", 35m, 26m));
        for (var index = 6; index < 7; index++) members.Add(new NaturalEnsembleMember($"member{index:00}", 33.9m, 23m));
        for (var index = 7; index < 9; index++) members.Add(new NaturalEnsembleMember($"member{index:00}", 30m, 24m));
        members.Add(new NaturalEnsembleMember("member09", 28m, 25m));

        var probabilities = NaturalWeatherProbabilities.FromEnsemble(members, 34, 24);

        Assert.Equal(10, probabilities.ValidMembers);
        Assert.Equal(6_000, probabilities.MaximumRawBps);
        Assert.Equal(6_000, probabilities.MaximumBaseBps);
        Assert.Equal(3_000, probabilities.MinimumRawBps);
        Assert.Equal(3_000, probabilities.MinimumBaseBps);
    }

    [Fact]
    public void A_member_missing_either_extreme_is_not_counted()
    {
        var members = new[]
        {
            new NaturalEnsembleMember("member00", 35m, 20m),
            new NaturalEnsembleMember("member01", null, 20m),
            new NaturalEnsembleMember("member02", 35m, null),
            new NaturalEnsembleMember("member03", null, null)
        };

        var probabilities = NaturalWeatherProbabilities.FromEnsemble(members, 34, 24);

        Assert.Equal(1, probabilities.ValidMembers);
        Assert.Equal(10_000, probabilities.MaximumRawBps);
        Assert.Equal(9_500, probabilities.MaximumBaseBps);
    }

    [Fact]
    public void An_implausible_or_inconsistent_member_is_not_counted()
    {
        var members = new[]
        {
            new NaturalEnsembleMember("member00", 35m, 20m),
            new NaturalEnsembleMember("member01", 120m, 20m),
            new NaturalEnsembleMember("member02", 35m, -120m),
            new NaturalEnsembleMember("member03", 20m, 35m)
        };

        var probabilities = NaturalWeatherProbabilities.FromEnsemble(members, 34, 24);

        Assert.Equal(1, probabilities.ValidMembers);
        Assert.Equal(10_000, probabilities.MaximumRawBps);
    }

    [Fact]
    public void An_ensemble_without_a_single_valid_member_produces_no_probability() =>
        Assert.Throws<DomainException>(() => NaturalWeatherProbabilities.FromEnsemble(
            [new NaturalEnsembleMember("member00", null, null)], 34, 24));

    [Fact]
    public void The_declared_fallback_is_an_even_split_and_reports_no_members()
    {
        var fallback = NaturalWeatherProbabilities.Fallback();

        Assert.Equal(0, fallback.ValidMembers);
        Assert.Equal(5_000, fallback.MaximumBaseBps);
        Assert.Equal(5_000, fallback.MinimumBaseBps);
        Assert.Equal(5_000, fallback.MaximumRawBps);
        Assert.Equal(5_000, fallback.MinimumRawBps);
    }

    // ---------------------------------------------------------------- weather resolution

    /// <summary>The actual reading is never rounded; only the published threshold ever was.</summary>
    [Theory]
    [InlineData(34.0, 34, true)]
    [InlineData(34.4, 34, true)]
    [InlineData(33.9, 34, false)]
    [InlineData(33.5, 34, false)]
    public void The_maximum_question_compares_the_unrounded_reading(decimal actual, int threshold, bool yes) =>
        Assert.Equal(yes, NaturalWeatherResolver.MaximumYes(actual, threshold));

    [Theory]
    [InlineData(24.0, 24, true)]
    [InlineData(23.5, 24, true)]
    [InlineData(24.1, 24, false)]
    [InlineData(-2.9, -3, false)]
    [InlineData(-3.0, -3, true)]
    public void The_minimum_question_compares_the_unrounded_reading(decimal actual, int threshold, bool yes) =>
        Assert.Equal(yes, NaturalWeatherResolver.MinimumYes(actual, threshold));

    // ---------------------------------------------------------------- identity

    [Fact]
    public void Earthquake_identity_is_stable_and_distinct_per_question()
    {
        var periodStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal("natural-earthquake:v1:usgs:jp:202604:magnitude",
            NaturalEarthquakePlanner.AutomationKey("usgs", "JP", periodStart, NaturalEarthquakeMarketKind.MaximumMagnitude));
        Assert.Equal("natural-earthquake:v1:usgs:jp:202604:count",
            NaturalEarthquakePlanner.AutomationKey("usgs", "JP", periodStart, NaturalEarthquakeMarketKind.EarthquakeCount));
        Assert.Equal("jp-202604", NaturalEarthquakePlanner.OccurrenceKey("JP", periodStart));
        Assert.Equal("natural-eq-usgs-jp-202604", NaturalEarthquakePlanner.EventSlug("usgs", "JP", periodStart));
        Assert.Equal("natural-eq-usgs-jp-202604-magnitude",
            NaturalEarthquakePlanner.MarketSlug("usgs", "JP", periodStart, NaturalEarthquakeMarketKind.MaximumMagnitude));
        Assert.Equal("natural-earthquake:usgs:JP", NaturalEarthquakePlanner.SeriesKey("usgs", "JP"));
    }

    [Fact]
    public void Weather_identity_is_stable_and_distinct_per_question()
    {
        var targetDate = new DateOnly(2026, 8, 5);

        Assert.Equal("natural-weather:v1:openmeteo:washington-dc:2026-08-05:max",
            NaturalWeatherPlanner.AutomationKey("openmeteo", "washington-dc", targetDate,
                NaturalWeatherMarketKind.MaximumTemperature));
        Assert.Equal("natural-weather:v1:openmeteo:washington-dc:2026-08-05:min",
            NaturalWeatherPlanner.AutomationKey("openmeteo", "washington-dc", targetDate,
                NaturalWeatherMarketKind.MinimumTemperature));
        Assert.Equal("washington-dc-20260805", NaturalWeatherPlanner.OccurrenceKey("washington-dc", targetDate));
        Assert.Equal("natural-wx-openmeteo-washington-dc-20260805",
            NaturalWeatherPlanner.EventSlug("openmeteo", "washington-dc", targetDate));
        Assert.Equal("natural-weather:openmeteo:tokyo", NaturalWeatherPlanner.SeriesKey("openmeteo", "tokyo"));
    }

    /// <summary>
    /// The occurrence key is stored in the market's 32-character source column, so the longest seeded city must fit.
    /// </summary>
    [Fact]
    public void The_longest_seeded_occurrence_key_fits_the_market_source_column()
    {
        Assert.True(NaturalWeatherPlanner.OccurrenceKey("washington-dc", new DateOnly(2026, 12, 31)).Length <= 32);
        Assert.True(NaturalEarthquakePlanner.OccurrenceKey("NZ", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)).Length <= 32);
    }

    // ---------------------------------------------------------------- copy

    /// <summary>The English question the requirement specifies is stored verbatim, so it is asserted byte for byte.</summary>
    [Fact]
    public void The_english_earthquake_questions_match_the_requirement()
    {
        var periodStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal("Will an earthquake of magnitude 7 or higher occur in Japan in April 2026?",
            NaturalMarketCopy.EarthquakeEnglishQuestion(NaturalEarthquakeMarketKind.MaximumMagnitude, "Japan", periodStart, 7));
        Assert.Equal("Will 8 or more earthquakes occur in Japan in April 2026?",
            NaturalMarketCopy.EarthquakeEnglishQuestion(NaturalEarthquakeMarketKind.EarthquakeCount, "Japan", periodStart, 8));
    }

    [Fact]
    public void The_english_weather_questions_and_event_title_match_the_requirement()
    {
        var targetDate = new DateOnly(2026, 8, 5);

        Assert.Equal("Will the maximum temperature in Tokyo reach 34°C or higher on August 5, 2026?",
            NaturalMarketCopy.WeatherEnglishQuestion(NaturalWeatherMarketKind.MaximumTemperature, "Tokyo", targetDate, 34));
        Assert.Equal("Will the minimum temperature in Tokyo fall to 24°C or lower on August 5, 2026?",
            NaturalMarketCopy.WeatherEnglishQuestion(NaturalWeatherMarketKind.MinimumTemperature, "Tokyo", targetDate, 24));
        Assert.Equal("Tokyo Temperature — August 5, 2026", NaturalMarketCopy.WeatherEnglishEventTitle("Tokyo", targetDate));
    }

    [Fact]
    public void A_negative_threshold_is_rendered_with_its_sign()
    {
        var targetDate = new DateOnly(2027, 1, 12);

        Assert.Equal("Will the minimum temperature in Berlin fall to -3°C or lower on January 12, 2027?",
            NaturalMarketCopy.WeatherEnglishQuestion(NaturalWeatherMarketKind.MinimumTemperature, "Berlin", targetDate, -3));
    }

    /// <summary>
    /// The stored locative phrase carries its own preposition, so the Russian copy must not add one. Otherwise the
    /// Philippines would read «в на Филиппинах».
    /// </summary>
    [Fact]
    public void Russian_copy_uses_the_stored_locative_phrase_without_adding_a_preposition()
    {
        var periodStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

        var japan = NaturalMarketCopy.EarthquakeMarketTitle(NaturalEarthquakeMarketKind.MaximumMagnitude, "в Японии",
            periodStart, 7);
        var philippines = NaturalMarketCopy.EarthquakeMarketTitle(NaturalEarthquakeMarketKind.EarthquakeCount,
            "на Филиппинах", periodStart, 8);

        Assert.Equal("Произойдёт ли в Японии землетрясение магнитудой 7 или выше в апреле 2026?", japan);
        Assert.Equal("Произойдёт ли на Филиппинах 8 или больше землетрясений в апреле 2026?", philippines);
        Assert.DoesNotContain("в на", philippines, StringComparison.Ordinal);
    }

    [Fact]
    public void Russian_weather_copy_uses_the_stored_locative_phrase()
    {
        var targetDate = new DateOnly(2026, 8, 5);

        Assert.Equal("Температура в Токио — 5 августа 2026", NaturalMarketCopy.WeatherEventTitle("в Токио", targetDate));
        Assert.Equal("Достигнет ли максимальная температура в Вашингтоне 34 °C или выше 5 августа 2026?",
            NaturalMarketCopy.WeatherMarketTitle(NaturalWeatherMarketKind.MaximumTemperature, "в Вашингтоне", targetDate, 34));
        Assert.Equal("Опустится ли минимальная температура в Берлине до -3 °C или ниже 5 августа 2026?",
            NaturalMarketCopy.WeatherMarketTitle(NaturalWeatherMarketKind.MinimumTemperature, "в Берлине", targetDate, -3));
    }

    [Fact]
    public void Authored_titles_never_exceed_the_market_title_column()
    {
        var periodStart = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var longLocative = "в " + new string('я', 118);

        Assert.True(NaturalMarketCopy.EarthquakeMarketTitle(NaturalEarthquakeMarketKind.EarthquakeCount, longLocative,
            periodStart, 12_345).Length <= 200);
        Assert.True(NaturalMarketCopy.WeatherMarketTitle(NaturalWeatherMarketKind.MinimumTemperature, longLocative,
            new DateOnly(2026, 12, 31), -40).Length <= 200);
        Assert.True(NaturalMarketCopy.EarthquakeEventTitle(longLocative, periodStart).Length <= 200);
        Assert.True(NaturalMarketCopy.WeatherEventTitle(longLocative, new DateOnly(2026, 12, 31)).Length <= 200);
    }

    /// <summary>
    /// The published rules have to state the threshold source and both probabilities, otherwise a participant cannot
    /// tell an observed probability from a fallback.
    /// </summary>
    [Fact]
    public void Earthquake_rules_state_the_threshold_source_and_both_probabilities()
    {
        var periodStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
        var rules = NaturalMarketCopy.EarthquakeMarketRules(NaturalEarthquakeMarketKind.MaximumMagnitude, "Japan",
            "в Японии", periodStart, periodStart.AddMonths(1), periodStart.AddMonths(1).AddHours(12), 7, 3.0m, 24,
            periodStart.AddMonths(-24), periodStart, 4_167, 4_167, NaturalThresholdSource.History, "natural-earth-10m-v1",
            "USGS Earthquake Catalog (earthquake.usgs.gov)");

        Assert.Contains("41.67%", rules, StringComparison.Ordinal);
        Assert.Contains("по данным источника", rules, StringComparison.Ordinal);
        Assert.Contains("natural-earth-10m-v1", rules, StringComparison.Ordinal);
        Assert.Contains("place", rules, StringComparison.Ordinal);
        Assert.Contains("Will an earthquake of magnitude 7 or higher occur in Japan in April 2026?", rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Earthquake_rules_say_when_a_threshold_did_not_come_from_history()
    {
        var periodStart = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

        string Rules(NaturalThresholdSource source) => NaturalMarketCopy.EarthquakeMarketRules(
            NaturalEarthquakeMarketKind.EarthquakeCount, "Japan", "в Японии", periodStart, periodStart.AddMonths(1),
            periodStart.AddMonths(1).AddHours(12), 5, 3.0m, 24, periodStart.AddMonths(-24), periodStart, 5_000, 5_000,
            source, "natural-earth-10m-v1", "USGS Earthquake Catalog (earthquake.usgs.gov)");

        Assert.Contains("последний успешный расчёт", Rules(NaturalThresholdSource.LastKnownGood), StringComparison.Ordinal);
        Assert.Contains("резервное значение", Rules(NaturalThresholdSource.Default), StringComparison.Ordinal);
    }

    [Fact]
    public void Weather_rules_state_that_the_actual_reading_is_not_rounded()
    {
        var targetDate = new DateOnly(2026, 8, 5);
        var rules = NaturalMarketCopy.WeatherMarketRules(NaturalWeatherMarketKind.MaximumTemperature, "Tokyo", "в Токио",
            targetDate, "Asia/Tokyo", new DateTimeOffset(2026, 8, 4, 14, 55, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 5, 21, 0, 0, TimeSpan.Zero), 34, 33.6m, 35.6895m, 139.69171m, 44m, "land",
            "gfs_seamless", 6_000, 6_000, NaturalProbabilitySource.Ensemble, 31, null,
            "Open-Meteo (forecast, ensemble и historical-forecast API)");

        Assert.Contains("не округляется", rules, StringComparison.Ordinal);
        Assert.Contains("33,9", rules, StringComparison.Ordinal);
        Assert.Contains("gfs_seamless", rules, StringComparison.Ordinal);
        Assert.Contains("31 валидных членов", rules, StringComparison.Ordinal);
        Assert.Contains("Will the maximum temperature in Tokyo reach 34°C or higher on August 5, 2026?", rules,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Weather_rules_say_a_fallback_probability_is_not_an_ensemble_estimate()
    {
        var rules = NaturalMarketCopy.WeatherMarketRules(NaturalWeatherMarketKind.MinimumTemperature, "Berlin", "в Берлине",
            new DateOnly(2027, 1, 12), "Europe/Berlin", new DateTimeOffset(2027, 1, 11, 22, 55, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 13, 5, 0, 0, TimeSpan.Zero), -3, -3.4m, 52.52437m, 13.41053m,
            74m, "land", "gfs_seamless", 5_000, 5_000, NaturalProbabilitySource.Fallback, 0,
            "only 2 valid ensemble member(s) were returned, below the required 10",
            "Open-Meteo (forecast, ensemble и historical-forecast API)");

        Assert.Contains("Это не ансамблевая оценка", rules, StringComparison.Ordinal);
        Assert.Contains("only 2 valid ensemble member(s)", rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Russian_and_english_month_names_are_rendered_from_the_utc_calendar()
    {
        var januaryFirstUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal("January 2026", NaturalMarketCopy.EnglishMonthYear(januaryFirstUtc));
        Assert.Equal("январе 2026", NaturalMarketCopy.RussianMonthYearPrepositional(januaryFirstUtc));
        Assert.Equal("январь 2026", NaturalMarketCopy.RussianMonthYearNominative(januaryFirstUtc));
        Assert.Equal("1 января 2026", NaturalMarketCopy.RussianFullDate(new DateOnly(2026, 1, 1)));
        Assert.Equal("January 1, 2026", NaturalMarketCopy.EnglishFullDate(new DateOnly(2026, 1, 1)));
    }
}
