using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class EconomicCalendarPlannerTests
{
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("-0.3%", -0.3)]
    [InlineData("0.0%", 0)]
    [InlineData("2.6%", 2.6)]
    [InlineData("+1.5%", 1.5)]
    [InlineData("209K", 209_000)]
    [InlineData("-20.6B", -20_600_000_000)]
    [InlineData("2.50T", 2_500_000_000_000)]
    [InlineData("116.4", 116.4)]
    [InlineData("1,234", 1_234)]
    [InlineData("4.35%", 4.35)]
    [InlineData("768B", 768_000_000_000)]
    public void Parses_the_value_shapes_the_calendar_actually_publishes(string raw, decimal expected)
    {
        Assert.True(EconomicValueParser.TryParse(raw, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("1,234", 1_234)]
    [InlineData("12,345.6", 12_345.6)]
    [InlineData("-1,234,567", -1_234_567)]
    public void Reads_a_thousands_separator_only_when_it_groups_the_integer_part(string raw, decimal expected)
    {
        Assert.True(EconomicValueParser.TryParse(raw, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("1,2%")]
    [InlineData("1,,234")]
    [InlineData(",123")]
    [InlineData("1,23")]
    [InlineData("1,2345")]
    [InlineData("1234,")]
    [InlineData("1.234,5")]
    [InlineData("12,34,567")]
    public void A_comma_that_is_not_a_thousands_separator_is_rejected_rather_than_deleted(string raw)
    {
        // Deleting every comma would turn a decimal comma or a malformed reading into a different number, and that
        // number could decide a payout.
        Assert.False(EconomicValueParser.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("n/a")]
    [InlineData("N/A")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("<0.1%")]
    [InlineData(">5")]
    [InlineData("1.2.3")]
    [InlineData("2.5 - 3.0")]
    [InlineData("about 2")]
    [InlineData("--3")]
    [InlineData("%")]
    [InlineData("K")]
    public void Rejects_anything_it_cannot_read_unambiguously(string? raw)
    {
        Assert.False(EconomicValueParser.TryParse(raw, out _));
    }

    [Fact]
    public void Percent_values_are_not_rescaled_so_they_stay_comparable_with_each_other()
    {
        Assert.True(EconomicValueParser.TryParse("0.2%", out var forecast));
        Assert.True(EconomicValueParser.TryParse("-0.3%", out var previous));
        Assert.True(forecast > previous);
    }

    [Theory]
    [InlineData("USD", EconomicReleaseCountry.US)]
    [InlineData("EUR", EconomicReleaseCountry.EU)]
    [InlineData("JPY", EconomicReleaseCountry.JP)]
    [InlineData("GBP", EconomicReleaseCountry.GB)]
    [InlineData("CNY", EconomicReleaseCountry.CN)]
    [InlineData("CAD", EconomicReleaseCountry.CA)]
    [InlineData("AUD", EconomicReleaseCountry.AU)]
    [InlineData("CHF", EconomicReleaseCountry.CH)]
    public void Maps_only_the_eight_allowed_currencies(string currency, EconomicReleaseCountry expected)
    {
        Assert.True(EconomicCalendarFilter.TryMapCurrency(currency, out var country));
        Assert.Equal(expected, country);
    }

    [Theory]
    [InlineData("NZD")]
    [InlineData("SEK")]
    [InlineData("BRL")]
    [InlineData("")]
    [InlineData(null)]
    public void Ignores_every_other_currency(string? currency)
    {
        Assert.False(EconomicCalendarFilter.TryMapCurrency(currency, out _));
    }

    [Theory]
    [InlineData("high", true)]
    [InlineData("High", true)]
    [InlineData("HIGH", true)]
    [InlineData("medium", false)]
    [InlineData("low", false)]
    [InlineData("n/a", false)]
    [InlineData(null, false)]
    public void Uses_only_high_impact_entries(string? impact, bool expected)
    {
        Assert.Equal(expected, EconomicCalendarFilter.IsHighImpact(impact));
    }

    [Theory]
    [InlineData("CPI y/y", true)]
    [InlineData("Core PPI m/m", true)]
    [InlineData("30-y Bond Auction", true)]
    [InlineData("Индекс цен", false)]
    [InlineData("n/a", false)]
    [InlineData("", false)]
    [InlineData("2026", false)]
    public void Accepts_only_latin_english_event_names(string name, bool expected)
    {
        Assert.Equal(expected, EconomicCalendarFilter.IsEnglishEventName(name));
    }

    [Theory]
    [InlineData("Cash Rate", EconomicReleaseEventType.RateDecision)]
    [InlineData("Official Bank Rate", EconomicReleaseEventType.RateDecision)]
    [InlineData("Main Refinancing Rate", EconomicReleaseEventType.RateDecision)]
    [InlineData("BOC Rate Decision", EconomicReleaseEventType.RateDecision)]
    [InlineData("CPI y/y", EconomicReleaseEventType.InflationCpiYoY)]
    [InlineData("Core CPI y/y", EconomicReleaseEventType.InflationCpiYoY)]
    [InlineData("CPI m/m", EconomicReleaseEventType.Other)]
    [InlineData("Unemployment Rate", EconomicReleaseEventType.UnemploymentRate)]
    [InlineData("PPI m/m", EconomicReleaseEventType.Other)]
    [InlineData("Non-Farm Employment Change", EconomicReleaseEventType.Other)]
    public void Classifies_the_event_type_from_the_name(string name, EconomicReleaseEventType expected)
    {
        Assert.Equal(expected, EconomicReleaseClassifier.Classify(name));
    }

    [Theory]
    [InlineData(EconomicReleaseEventType.RateDecision, 2.5, 2.5, 500, 500, 9_000)]
    [InlineData(EconomicReleaseEventType.RateDecision, 2.7, 2.5, 8_500, 500, 1_000)]
    [InlineData(EconomicReleaseEventType.RateDecision, 2.3, 2.5, 500, 8_500, 1_000)]
    [InlineData(EconomicReleaseEventType.InflationCpiYoY, 2.5, 2.5, 2_750, 2_750, 4_500)]
    [InlineData(EconomicReleaseEventType.InflationCpiYoY, 2.7, 2.5, 6_000, 2_000, 2_000)]
    [InlineData(EconomicReleaseEventType.InflationCpiYoY, 2.3, 2.5, 2_000, 6_000, 2_000)]
    [InlineData(EconomicReleaseEventType.UnemploymentRate, 4.1, 4.1, 2_750, 2_750, 4_500)]
    [InlineData(EconomicReleaseEventType.UnemploymentRate, 4.3, 4.1, 6_000, 2_000, 2_000)]
    [InlineData(EconomicReleaseEventType.Other, 1.0, 1.0, 2_500, 2_500, 5_000)]
    [InlineData(EconomicReleaseEventType.Other, 1.2, 1.0, 6_000, 2_000, 2_000)]
    [InlineData(EconomicReleaseEventType.Other, 0.8, 1.0, 2_000, 6_000, 2_000)]
    public void Assigns_the_documented_probability_table(
        EconomicReleaseEventType eventType, decimal forecast, decimal previous,
        int increaseBps, int decreaseBps, int unchangedBps)
    {
        var probabilities = EconomicReleaseProbabilities.Resolve(eventType, forecast, previous);

        Assert.Equal(increaseBps, probabilities.IncreaseBps);
        Assert.Equal(decreaseBps, probabilities.DecreaseBps);
        Assert.Equal(unchangedBps, probabilities.UnchangedBps);
    }

    [Fact]
    public void Every_probability_vector_sums_to_one_and_fits_a_binary_market()
    {
        foreach (var eventType in Enum.GetValues<EconomicReleaseEventType>())
        foreach (var (forecast, previous) in new[] { (1m, 1m), (2m, 1m), (1m, 2m) })
        {
            var probabilities = EconomicReleaseProbabilities.Resolve(eventType, forecast, previous);
            Assert.Equal(MarketConstants.ProbabilityBasisPoints,
                probabilities.IncreaseBps + probabilities.DecreaseBps + probabilities.UnchangedBps);
            foreach (var variant in EconomicReleasePlanner.Variants)
            {
                var yes = probabilities.ForVariant(variant);
                Assert.InRange(yes, 1, MarketConstants.ProbabilityBasisPoints - 1);
                Assert.InRange(MarketConstants.ProbabilityBasisPoints - yes, 1, MarketConstants.ProbabilityBasisPoints - 1);
            }
        }
    }

    [Theory]
    [InlineData(2.6, 2.4, EconomicReleaseVariant.Increase)]
    [InlineData(2.2, 2.4, EconomicReleaseVariant.Decrease)]
    [InlineData(2.4, 2.4, EconomicReleaseVariant.Unchanged)]
    public void Base_scenario_follows_the_forecast_against_the_previous_value(
        decimal forecast, decimal previous, EconomicReleaseVariant expected)
    {
        Assert.Equal(expected, EconomicReleaseProbabilities.BaseScenario(forecast, previous));
    }

    [Theory]
    [InlineData(-0.5, -0.4, EconomicReleaseDirection.Down)]
    [InlineData(-0.3, -0.4, EconomicReleaseDirection.Up)]
    [InlineData(-0.4, -0.4, EconomicReleaseDirection.Unchanged)]
    [InlineData(209_000, 200_000, EconomicReleaseDirection.Up)]
    public void Decides_the_direction_from_actual_against_previous(decimal actual, decimal previous, EconomicReleaseDirection expected)
    {
        Assert.Equal(expected, EconomicReleaseResolver.Decide(actual, previous, 0.000000001m));
    }

    [Fact]
    public void Epsilon_absorbs_a_difference_smaller_than_the_configured_tolerance()
    {
        Assert.Equal(EconomicReleaseDirection.Unchanged, EconomicReleaseResolver.Decide(2.44m, 2.4m, 0.05m));
        Assert.Equal(EconomicReleaseDirection.Up, EconomicReleaseResolver.Decide(2.46m, 2.4m, 0.05m));
        Assert.Equal(EconomicReleaseDirection.Down, EconomicReleaseResolver.Decide(2.34m, 2.4m, 0.05m));
    }

    [Fact]
    public void A_difference_exactly_at_epsilon_is_a_real_move()
    {
        Assert.Equal(EconomicReleaseDirection.Up, EconomicReleaseResolver.Decide(2.45m, 2.4m, 0.05m));
    }

    [Theory]
    [InlineData(EconomicReleaseDirection.Up, EconomicReleaseVariant.Increase)]
    [InlineData(EconomicReleaseDirection.Down, EconomicReleaseVariant.Decrease)]
    [InlineData(EconomicReleaseDirection.Unchanged, EconomicReleaseVariant.Unchanged)]
    public void Exactly_one_variant_wins_for_every_direction(EconomicReleaseDirection direction, EconomicReleaseVariant expected)
    {
        var winner = EconomicReleaseResolver.WinningVariant(direction);

        Assert.Equal(expected, winner);
        Assert.Single(EconomicReleasePlanner.Variants, variant => variant == winner);
    }

    [Fact]
    public void Plans_the_window_so_betting_stops_five_minutes_before_publication()
    {
        var now = Publish.AddHours(-2);

        var window = EconomicReleasePlanner.TryPlan(Publish, now, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15));

        Assert.NotNull(window);
        Assert.Equal(now, window.OpensAt);
        Assert.Equal(Publish.AddMinutes(-5), window.ClosesAt);
        Assert.Equal(Publish, window.ExpectedResolutionAt);
        Assert.True(window.ExpectedResolutionAt > window.ClosesAt);
    }

    [Fact]
    public void Refuses_to_plan_a_market_that_would_close_within_the_minimum_lead()
    {
        var cutoff = TimeSpan.FromMinutes(5);
        var lead = TimeSpan.FromMinutes(15);
        var closesAt = Publish - cutoff;

        Assert.NotNull(EconomicReleasePlanner.TryPlan(Publish, closesAt - lead - TimeSpan.FromSeconds(1), cutoff, lead));
        Assert.Null(EconomicReleasePlanner.TryPlan(Publish, closesAt - lead, cutoff, lead));
        Assert.Null(EconomicReleasePlanner.TryPlan(Publish, closesAt - lead + TimeSpan.FromSeconds(1), cutoff, lead));
        Assert.Null(EconomicReleasePlanner.TryPlan(Publish, Publish, cutoff, lead));
    }

    [Fact]
    public void Stall_boundary_is_ten_minutes_after_publication_by_default()
    {
        Assert.Equal(Publish.AddMinutes(10), EconomicReleasePlanner.StallsAt(Publish, EconomicReleasePlanner.DefaultStallAfter));
    }

    [Fact]
    public void Identity_keys_are_versioned_and_slug_safe()
    {
        Assert.Equal("economic-release:v1:forexfactory:148387", EconomicReleasePlanner.AutomationKey("forexfactory", "148387"));
        Assert.Equal("econ-forexfactory-148387", EconomicReleasePlanner.EventSlug("ForexFactory", "148387"));
        Assert.Equal("econ-forexfactory-148387-increase",
            EconomicReleasePlanner.MarketSlug("forexfactory", "148387", EconomicReleaseVariant.Increase));
        Assert.Equal("econ-mock-mock20260813-01-unchanged",
            EconomicReleasePlanner.MarketSlug("mock", "mock20260813_01", EconomicReleaseVariant.Unchanged));
    }

    [Fact]
    public void The_series_key_relates_repeated_releases_of_the_same_indicator()
    {
        // The provider's release id is unique per occurrence, so only the series key can relate them.
        var august = EconomicReleasePlanner.SeriesKey("forexfactory", EconomicReleaseCountry.US, "CPI y/y");
        var september = EconomicReleasePlanner.SeriesKey("ForexFactory", EconomicReleaseCountry.US, "CPI y/y");

        Assert.Equal("econ:forexfactory:US:cpi-y-y", august);
        Assert.Equal(august, september);
        Assert.NotEqual(august, EconomicReleasePlanner.SeriesKey("forexfactory", EconomicReleaseCountry.EU, "CPI y/y"));
        Assert.NotEqual(august, EconomicReleasePlanner.SeriesKey("forexfactory", EconomicReleaseCountry.US, "CPI m/m"));
        Assert.Equal("econ:forexfactory:US:non-farm-employment-change",
            EconomicReleasePlanner.SeriesKey("forexfactory", EconomicReleaseCountry.US, "Non-Farm Employment Change"));
    }

    [Fact]
    public void An_maximum_length_indicator_produces_a_bounded_stable_collision_resistant_series_key()
    {
        var provider = new string('p', 40);
        var firstName = new string('A', 200);
        var secondName = new string('A', 199) + "B";

        var first = EconomicReleasePlanner.SeriesKey(provider, EconomicReleaseCountry.US, firstName);
        var repeated = EconomicReleasePlanner.SeriesKey(provider, EconomicReleaseCountry.US, firstName);
        var second = EconomicReleasePlanner.SeriesKey(provider, EconomicReleaseCountry.US, secondName);

        Assert.Equal(200, first.Length);
        Assert.Equal(first, repeated);
        Assert.EndsWith("-sha256-3983c9cc1ef2c12b", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);

        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "bounded-series-key", "Bounded series key", null, Publish);
        predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive, first, Publish);
        Assert.Equal(first, predictionEvent.SeriesKey);
    }

    [Fact]
    public void Every_variant_slug_is_distinct_so_one_release_cannot_collide_with_itself()
    {
        var slugs = EconomicReleasePlanner.Variants
            .Select(variant => EconomicReleasePlanner.MarketSlug("forexfactory", "148387", variant)).ToArray();

        Assert.Equal(3, slugs.Length);
        Assert.Equal(3, slugs.Distinct(StringComparer.Ordinal).Count());
        Assert.All(slugs, slug => Assert.True(slug.Length <= 100));
    }

    [Fact]
    public void Weekly_refresh_epoch_is_the_most_recent_monday_at_five_utc()
    {
        var monday = new DateTimeOffset(2026, 8, 10, 5, 0, 0, TimeSpan.Zero);

        Assert.Equal(monday, EconomicCalendarSyncSchedule.CurrentEpoch(monday));
        Assert.Equal(monday, EconomicCalendarSyncSchedule.CurrentEpoch(monday.AddSeconds(1)));
        Assert.Equal(monday, EconomicCalendarSyncSchedule.CurrentEpoch(monday.AddDays(6)));
        Assert.Equal(monday.AddDays(-7), EconomicCalendarSyncSchedule.CurrentEpoch(monday.AddSeconds(-1)));
        Assert.Equal(monday.AddDays(7), EconomicCalendarSyncSchedule.NextEpoch(monday));
    }

    [Fact]
    public void Horizon_covers_the_configured_number_of_provider_days_starting_today()
    {
        var dates = EconomicCalendarSyncSchedule.HorizonDates(Publish, 28);

        Assert.Equal(28, dates.Count);
        Assert.Equal(EconomicCalendarClock.ToProviderDate(Publish), dates[0]);
        Assert.Equal(dates[0].AddDays(27), dates[^1]);
    }

    [Fact]
    public void Provider_wall_clock_is_new_york_not_utc()
    {
        Assert.True(EconomicCalendarClock.TryToUtc(new DateTime(2026, 8, 13, 8, 30, 0), out var summer));
        Assert.Equal(new DateTimeOffset(2026, 8, 13, 12, 30, 0, TimeSpan.Zero), summer);

        Assert.True(EconomicCalendarClock.TryToUtc(new DateTime(2026, 1, 15, 8, 30, 0), out var winter));
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 13, 30, 0, TimeSpan.Zero), winter);
    }

    [Fact]
    public void A_reading_inside_a_daylight_saving_transition_is_rejected_instead_of_guessed()
    {
        // 2026-03-08 02:30 does not exist in New York; 2026-11-01 01:30 happens twice.
        Assert.False(EconomicCalendarClock.TryToUtc(new DateTime(2026, 3, 8, 2, 30, 0), out _));
        Assert.False(EconomicCalendarClock.TryToUtc(new DateTime(2026, 11, 1, 1, 30, 0), out _));
    }

    [Fact]
    public void Provider_date_follows_the_new_york_calendar_day()
    {
        // 02:00 UTC on 14 Aug is still 13 Aug in New York, which is the page the release appears on.
        Assert.Equal(new DateOnly(2026, 8, 13),
            EconomicCalendarClock.ToProviderDate(new DateTimeOffset(2026, 8, 14, 2, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 8, 13),
            EconomicCalendarClock.ToProviderDate(new DateTimeOffset(2026, 8, 13, 12, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void English_question_matches_the_requirement_template()
    {
        Assert.Equal("Will US PPI m/m, released on 13 Aug 2026, be higher than -0.3%?",
            EconomicReleaseCopy.EnglishQuestion(EconomicReleaseCountry.US, "PPI m/m", Publish, "-0.3%", -0.3m, -0.4m));
        Assert.Equal("Will US CPI y/y, released on 13 Aug 2026, be lower than 2.8%?",
            EconomicReleaseCopy.EnglishQuestion(EconomicReleaseCountry.US, "CPI y/y", Publish, "2.8%", 2.8m, 3.0m));
    }

    [Fact]
    public void Equal_forecast_and_previous_use_the_higher_than_wording()
    {
        Assert.Contains("be higher than",
            EconomicReleaseCopy.EnglishQuestion(EconomicReleaseCountry.EU, "CPI y/y", Publish, "2.0%", 2.0m, 2.0m),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Market_copy_is_russian_keeps_the_english_indicator_and_never_promises_a_forecast_comparison()
    {
        var title = EconomicReleaseCopy.MarketTitle(EconomicReleaseVariant.Increase, EconomicReleaseCountry.US,
            "PPI m/m", Publish, "-0.4%");
        var rules = EconomicReleaseCopy.MarketRules(EconomicReleaseVariant.Increase, EconomicReleaseCountry.US,
            "PPI m/m", Publish, Publish.AddMinutes(-5), "-0.3%", -0.3m, "-0.4%", -0.4m, 0.05m);

        Assert.Contains("US PPI m/m", title, StringComparison.Ordinal);
        Assert.Contains("вырастет", title, StringComparison.Ordinal);
        Assert.Contains("-0.4%", title, StringComparison.Ordinal);
        Assert.True(title.Length <= 200);

        Assert.Contains("в расчёте не участвует", rules, StringComparison.Ordinal);
        Assert.Contains("зафиксировано при создании рынка", rules, StringComparison.Ordinal);
        Assert.Contains("Will US PPI m/m, released on 13 Aug 2026, be higher than -0.3%?", rules, StringComparison.Ordinal);
        Assert.Contains("0.05", rules, StringComparison.Ordinal);
        Assert.True(rules.Length <= 10_000);
    }

    [Fact]
    public void Copy_stays_within_the_persisted_limits_for_the_longest_allowed_event_name()
    {
        var longName = new string('A', 200);

        var eventTitle = EconomicReleaseCopy.EventTitle(EconomicReleaseCountry.US, longName, Publish);
        var marketTitle = EconomicReleaseCopy.MarketTitle(EconomicReleaseVariant.Unchanged, EconomicReleaseCountry.US,
            longName, Publish, "-0.4%");

        Assert.True(eventTitle.Length <= 200);
        Assert.True(marketTitle.Length <= 200);
    }

    [Fact]
    public void The_authored_title_keeps_the_exact_shape_the_admin_localisation_parses()
    {
        // apps/admin/src/lib/catalog-localization.ts reconstructs the English title from this shape.
        // Changing the wording here requires updating that parser in the same change.
        Assert.Equal("US PPI m/m, 13 авг 2026: показатель вырастет относительно -0.4%?",
            EconomicReleaseCopy.MarketTitle(EconomicReleaseVariant.Increase, EconomicReleaseCountry.US, "PPI m/m", Publish, "-0.4%"));
        Assert.Equal("US PPI m/m, 13 авг 2026: показатель снизится относительно -0.4%?",
            EconomicReleaseCopy.MarketTitle(EconomicReleaseVariant.Decrease, EconomicReleaseCountry.US, "PPI m/m", Publish, "-0.4%"));
        Assert.Equal("US PPI m/m, 13 авг 2026: показатель не изменится относительно -0.4%?",
            EconomicReleaseCopy.MarketTitle(EconomicReleaseVariant.Unchanged, EconomicReleaseCountry.US, "PPI m/m", Publish, "-0.4%"));
        Assert.Equal("US PPI m/m — публикация 13 авг 2026",
            EconomicReleaseCopy.EventTitle(EconomicReleaseCountry.US, "PPI m/m", Publish));
    }

    [Fact]
    public void Each_variant_gets_its_own_unmistakable_wording()
    {
        var titles = EconomicReleasePlanner.Variants
            .Select(variant => EconomicReleaseCopy.MarketTitle(variant, EconomicReleaseCountry.US, "PPI m/m", Publish, "-0.4%"))
            .ToArray();

        Assert.Equal(3, titles.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("вырастет", titles[0], StringComparison.Ordinal);
        Assert.Contains("снизится", titles[1], StringComparison.Ordinal);
        Assert.Contains("не изменится", titles[2], StringComparison.Ordinal);
    }
}
