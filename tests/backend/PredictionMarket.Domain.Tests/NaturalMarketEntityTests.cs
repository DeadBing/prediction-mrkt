using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class NaturalMarketEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 1, 0, 5, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodStart = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- configuration rows

    [Fact]
    public void A_country_code_must_be_a_two_letter_alpha_two_code()
    {
        Assert.Equal("JP", Country("jp").Code);
        Assert.Throws<DomainException>(() => Country("JPN"));
        Assert.Throws<DomainException>(() => Country("J"));
        Assert.Throws<DomainException>(() => Country("J1"));
        Assert.Throws<DomainException>(() => Country(" "));
    }

    [Fact]
    public void A_country_requires_a_locative_phrase_because_it_cannot_be_derived_from_the_name() =>
        Assert.Throws<DomainException>(() => NaturalEarthquakeCountry.Create("JP", "Japan", "Япония", "  ", true, 1, Now));

    /// <summary>
    /// Deactivating a country only stops the next month from opening. Occurrences that already exist keep running to
    /// settlement, so participant exposure is never stranded by a configuration change.
    /// </summary>
    [Fact]
    public void Deactivating_a_country_is_an_idempotent_row_change()
    {
        var country = Country("JP");
        var createdAt = country.UpdatedAt;

        country.SetActive(true, Now.AddHours(1));
        Assert.Equal(createdAt, country.UpdatedAt);

        country.SetActive(false, Now.AddHours(2));
        Assert.False(country.IsActive);
        Assert.Equal(Now.AddHours(2), country.UpdatedAt);
    }

    [Fact]
    public void A_city_code_is_a_lowercase_slug()
    {
        Assert.Equal("washington-dc", City("Washington-DC").Code);
        Assert.Throws<DomainException>(() => City("washington dc"));
        Assert.Throws<DomainException>(() => City("washington_dc"));
    }

    [Fact]
    public void A_city_refuses_coordinates_and_elevation_outside_the_earth()
    {
        Assert.Throws<DomainException>(() => City("tokyo", latitude: 91m));
        Assert.Throws<DomainException>(() => City("tokyo", longitude: -181m));
        Assert.Throws<DomainException>(() => City("tokyo", elevation: 9_500m));
        Assert.Throws<DomainException>(() => City("tokyo", locationId: 0));
    }

    // ---------------------------------------------------------------- observations

    [Fact]
    public void An_observation_keeps_its_provider_identity_and_boundary_version()
    {
        var observation = Observation("us7000abcd", 5.4m);

        Assert.Equal("usgs", observation.Provider);
        Assert.Equal("us7000abcd", observation.ExternalId);
        Assert.Equal("JP", observation.CountryCode);
        Assert.Equal("natural-earth-10m-v1", observation.GeoVersion);
        Assert.Equal(observation.FirstSeenAt, observation.UpdatedAt);
    }

    /// <summary>
    /// Seismic networks revise magnitude, location and origin time for days after an event, so the newest reading wins
    /// and the change stays visible.
    /// </summary>
    [Fact]
    public void A_revision_replaces_the_deciding_facts_and_moves_the_update_stamp()
    {
        var observation = Observation("us7000abcd", 5.4m);
        var later = Now.AddDays(2);

        observation.ApplyRevision("JP", PeriodStart.AddDays(3), 6.1m, 36m, 140m, 12m, "revised", later, "natural-earth-10m-v1", later);

        Assert.Equal(6.1m, observation.Magnitude);
        Assert.Equal(PeriodStart.AddDays(3), observation.OccurredAt);
        Assert.Equal(later, observation.UpdatedAt);
        Assert.Equal(Now, observation.FirstSeenAt);
    }

    [Fact]
    public void An_observation_refuses_an_implausible_magnitude_or_a_local_time()
    {
        Assert.Throws<DomainException>(() => Observation("us1", 13m));
        Assert.Throws<DomainException>(() => NaturalEarthquakeObservation.Create("usgs", "us1", "JP",
            new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.FromHours(9)), 5m, 35m, 139m, 10m, null, null,
            "natural-earth-10m-v1", Now));
        Assert.Throws<DomainException>(() => Observation("bad id with spaces", 5m));
    }

    [Fact]
    public void A_long_place_is_truncated_so_the_quake_is_still_stored()
    {
        var place = new string('x', NaturalMarketLimits.MaximumPlaceLength + 40);
        var observation = NaturalEarthquakeObservation.Create("usgs", "us7000abcd", "JP", PeriodStart.AddDays(1),
            5.4m, 35m, 139m, 10m, place, null, "natural-earth-10m-v1", Now);

        Assert.Equal(NaturalMarketLimits.MaximumPlaceLength, observation.Place!.Length);
    }

    [Fact]
    public void A_revision_refuses_coordinates_outside_the_earth()
    {
        var observation = Observation("us7000abcd", 5.4m);

        Assert.Throws<DomainException>(() => observation.ApplyRevision("JP", PeriodStart.AddDays(3), 6.1m, 91m, 140m,
            12m, "revised", Now.AddDays(2), "natural-earth-10m-v1", Now.AddDays(2)));
        Assert.Throws<DomainException>(() => observation.ApplyRevision("JP", PeriodStart.AddDays(3), 6.1m, 36m, 181m,
            12m, "revised", Now.AddDays(2), "natural-earth-10m-v1", Now.AddDays(2)));
    }

    // ---------------------------------------------------------------- ingestion ledger

    /// <summary>
    /// The month currently being traded keeps receiving quakes, so a successful read records progress without ever
    /// declaring the window final. Only a window that has already ended can be complete.
    /// </summary>
    [Fact]
    public void An_open_window_records_progress_but_never_completes()
    {
        var ingestion = NaturalEarthquakeIngestion.Create("usgs", PeriodStart, PeriodEnd, 3.0m, "natural-earth-10m-v1", Now);

        ingestion.RecordSuccess(120, PeriodStart.AddDays(10));

        Assert.Equal(120, ingestion.EventsStored);
        Assert.Equal(PeriodStart.AddDays(10), ingestion.LastSuccessAt);
        Assert.False(ingestion.IsComplete);
    }

    [Fact]
    public void A_window_read_after_it_ended_is_complete_and_stays_complete()
    {
        var ingestion = NaturalEarthquakeIngestion.Create("usgs", PeriodStart, PeriodEnd, 3.0m, "natural-earth-10m-v1", Now);

        ingestion.RecordSuccess(200, PeriodEnd.AddHours(1));
        var completedAt = ingestion.CompletedAt;
        ingestion.RecordSuccess(201, PeriodEnd.AddDays(5));

        Assert.True(ingestion.IsComplete);
        Assert.Equal(completedAt, ingestion.CompletedAt);
    }

    [Fact]
    public void A_failed_window_counts_its_attempts_and_must_retry_in_the_future()
    {
        var ingestion = NaturalEarthquakeIngestion.Create("usgs", PeriodStart, PeriodEnd, 3.0m, "natural-earth-10m-v1", Now);

        ingestion.RecordFailure("timeout", Now.AddMinutes(5), Now);
        Assert.Equal(1, ingestion.Attempts);
        Assert.Equal(Now.AddMinutes(5), ingestion.NextAttemptAt);
        Assert.Equal("timeout", ingestion.LastError);

        Assert.Throws<DomainException>(() => ingestion.RecordFailure("again", Now, Now));

        ingestion.RecordSuccess(3, PeriodEnd.AddHours(1));
        Assert.Equal(0, ingestion.Attempts);
        Assert.Null(ingestion.NextAttemptAt);
        Assert.Null(ingestion.LastError);
    }

    [Fact]
    public void An_ingestion_window_must_start_before_it_ends() =>
        Assert.Throws<DomainException>(() => NaturalEarthquakeIngestion.Create("usgs", PeriodEnd, PeriodStart, 3.0m,
            "natural-earth-10m-v1", Now));

    // ---------------------------------------------------------------- earthquake occurrence

    [Fact]
    public void An_occurrence_freezes_both_thresholds_and_both_probabilities()
    {
        var occurrence = Occurrence();

        Assert.Equal(7, occurrence.CalculatedMagnitude);
        Assert.Equal(8, occurrence.CalculatedCount);
        Assert.Equal(4_167, occurrence.MagnitudeRawProbabilityBps);
        Assert.Equal(4_167, occurrence.MagnitudeBaseProbabilityBps);
        Assert.Equal(NaturalOccurrenceStatus.MarketsCreated, occurrence.Status);
        Assert.False(occurrence.HasMarkets);
    }

    /// <summary>A clamped probability keeps the raw ratio it came from, so the clamp is always visible.</summary>
    [Fact]
    public void A_clamped_probability_keeps_its_raw_value()
    {
        var occurrence = Occurrence(magnitudeRawBps: 10_000, magnitudeBaseBps: 9_500);

        Assert.Equal(10_000, occurrence.MagnitudeRawProbabilityBps);
        Assert.Equal(9_500, occurrence.MagnitudeBaseProbabilityBps);
    }

    [Fact]
    public void An_occurrence_refuses_a_published_probability_at_certainty()
    {
        Assert.Throws<DomainException>(() => Occurrence(magnitudeBaseBps: 0));
        Assert.Throws<DomainException>(() => Occurrence(magnitudeBaseBps: 10_000));
    }

    [Fact]
    public void An_occurrence_refuses_history_that_overlaps_the_traded_period() =>
        Assert.Throws<DomainException>(() => Occurrence(historyEnd: PeriodStart.AddDays(1)));

    [Fact]
    public void An_occurrence_accepts_its_market_group_exactly_once()
    {
        var occurrence = Occurrence();
        var eventId = Guid.NewGuid();

        occurrence.AttachMarketGroup(eventId, Now);

        Assert.True(occurrence.HasMarkets);
        Assert.Equal(eventId, occurrence.PredictionEventId);
        Assert.Equal(Now, occurrence.MarketsCreatedAt);
        Assert.Throws<DomainException>(() => occurrence.AttachMarketGroup(Guid.NewGuid(), Now));
    }

    /// <summary>
    /// The first confirmation of a met condition is kept forever: a later provider revision must not rewrite when the
    /// answer became determined.
    /// </summary>
    [Fact]
    public void The_first_met_condition_wins_and_is_never_rewritten()
    {
        var occurrence = Occurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);
        var firstTrigger = PeriodStart.AddDays(3);

        occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude, firstTrigger, "us7000abcd", Now);
        occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude, PeriodStart.AddDays(9), "us7000zzzz", Now);

        Assert.Equal(firstTrigger, occurrence.MagnitudeConditionMetAt);
        Assert.Equal("us7000abcd", occurrence.MagnitudeTriggerEventId);
        Assert.Null(occurrence.CountConditionMetAt);
    }

    [Fact]
    public void A_met_condition_must_fall_inside_the_traded_period()
    {
        var occurrence = Occurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        Assert.Throws<DomainException>(() => occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.EarthquakeCount,
            PeriodStart.AddDays(-1), null, Now));
        Assert.Throws<DomainException>(() => occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.EarthquakeCount,
            PeriodEnd, null, Now));
    }

    [Fact]
    public void An_occurrence_without_markets_cannot_record_a_condition_or_an_observation()
    {
        var occurrence = Occurrence();

        Assert.Throws<DomainException>(() => occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude,
            PeriodStart.AddDays(1), null, Now));
        Assert.Throws<DomainException>(() => occurrence.RecordFinalObservation(7.2m, 9, null, null, Now));
    }

    [Fact]
    public void An_occurrence_cannot_resolve_without_a_confirmed_full_period_observation()
    {
        var occurrence = Occurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        Assert.Throws<DomainException>(() => occurrence.MarkResolved(true, true, "{}", Now));
    }

    [Fact]
    public void Resolving_an_occurrence_is_terminal_and_clears_its_retry()
    {
        var occurrence = Occurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);
        occurrence.ScheduleRetry("provider unavailable", PeriodEnd.AddHours(13), PeriodEnd.AddHours(12));
        occurrence.RecordFinalObservation(7.2m, 9, "https://example.test/primary", "https://example.test/verification",
            PeriodEnd.AddHours(13));

        occurrence.MarkResolved(true, true, "{\"family\":\"natural-earthquake\"}", PeriodEnd.AddHours(13));
        var resolvedAt = occurrence.ResolvedAt;
        occurrence.MarkResolved(false, false, "{\"family\":\"tampered\"}", PeriodEnd.AddHours(20));

        Assert.Equal(NaturalOccurrenceStatus.Resolved, occurrence.Status);
        Assert.True(occurrence.MagnitudeResult);
        Assert.True(occurrence.CountResult);
        Assert.Equal(resolvedAt, occurrence.ResolvedAt);
        Assert.Equal("{\"family\":\"natural-earthquake\"}", occurrence.EvidenceJson);
        Assert.Null(occurrence.NextAttemptAt);
        Assert.Null(occurrence.LastError);
    }

    [Fact]
    public void A_resolved_occurrence_ignores_a_later_retry_or_stall()
    {
        var occurrence = Occurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);
        occurrence.RecordFinalObservation(7.2m, 9, null, null, PeriodEnd.AddHours(13));
        occurrence.MarkResolved(true, true, "{}", PeriodEnd.AddHours(13));

        occurrence.ScheduleRetry("late failure", PeriodEnd.AddDays(2), PeriodEnd.AddDays(1));
        occurrence.MarkStalled(PeriodEnd.AddDays(1));

        Assert.Equal(NaturalOccurrenceStatus.Resolved, occurrence.Status);
        Assert.Equal(0, occurrence.Attempts);
    }

    // ---------------------------------------------------------------- weather occurrence

    [Fact]
    public void A_weather_occurrence_freezes_the_thresholds_and_the_observation_point()
    {
        var occurrence = WeatherOccurrence();

        Assert.Equal(34, occurrence.MaximumThresholdCelsius);
        Assert.Equal(24, occurrence.MinimumThresholdCelsius);
        Assert.Equal("celsius", occurrence.TemperatureUnit);
        Assert.Equal("land", occurrence.CellSelection);
        Assert.Equal("gfs_seamless", occurrence.EnsembleModel);
        Assert.Equal(NaturalProbabilitySource.Ensemble, occurrence.ProbabilitySource);
        Assert.Equal(NaturalFallbackReason.None, occurrence.FallbackReason);
        Assert.Null(occurrence.FallbackDetail);
    }

    /// <summary>A fallback probability always carries its reason, and only a fallback ever may.</summary>
    [Fact]
    public void A_fallback_probability_and_its_reason_are_inseparable()
    {
        Assert.Throws<DomainException>(() => WeatherOccurrence(source: NaturalProbabilitySource.Fallback,
            reason: NaturalFallbackReason.None));
        Assert.Throws<DomainException>(() => WeatherOccurrence(source: NaturalProbabilitySource.Ensemble,
            reason: NaturalFallbackReason.EnsembleUnavailable));

        var fallback = WeatherOccurrence(source: NaturalProbabilitySource.Fallback,
            reason: NaturalFallbackReason.EnsembleInsufficientMembers, detail: "only 2 valid member(s)");
        Assert.Equal(NaturalFallbackReason.EnsembleInsufficientMembers, fallback.FallbackReason);
        Assert.Equal("only 2 valid member(s)", fallback.FallbackDetail);
    }

    [Fact]
    public void A_weather_occurrence_refuses_a_unit_it_cannot_settle_in() =>
        Assert.Throws<DomainException>(() => WeatherOccurrence(unit: "fahrenheit"));

    [Fact]
    public void A_weather_occurrence_refuses_a_forecast_whose_minimum_exceeds_its_maximum() =>
        Assert.Throws<DomainException>(() => WeatherOccurrence(forecastMaximum: 20m, forecastMinimum: 25m));

    /// <summary>
    /// The settlement reading is stored exactly as the provider reported it, because rounding 33.9 against a 34
    /// threshold would turn a loss into a win.
    /// </summary>
    [Fact]
    public void The_actual_reading_is_stored_unrounded()
    {
        var occurrence = WeatherOccurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        occurrence.RecordActual(33.9m, 24.1m, "https://example.test/primary", "https://example.test/verification", Now);

        Assert.Equal(33.9m, occurrence.ActualMaximumCelsius);
        Assert.Equal(24.1m, occurrence.ActualMinimumCelsius);
        Assert.Equal(Now, occurrence.ActualObservedAt);
    }

    [Fact]
    public void The_first_actual_observation_timestamp_is_kept()
    {
        var occurrence = WeatherOccurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        occurrence.RecordActual(33.9m, 24.1m, null, null, Now);
        occurrence.RecordActual(34.2m, 23.8m, null, null, Now.AddHours(1));

        Assert.Equal(Now, occurrence.ActualObservedAt);
        Assert.Equal(34.2m, occurrence.ActualMaximumCelsius);
    }

    [Fact]
    public void A_weather_occurrence_cannot_resolve_without_a_confirmed_reading()
    {
        var occurrence = WeatherOccurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        Assert.Throws<DomainException>(() => occurrence.MarkResolved(false, false, "{}", Now));
    }

    [Fact]
    public void A_weather_occurrence_refuses_an_implausible_actual_reading()
    {
        var occurrence = WeatherOccurrence();
        occurrence.AttachMarketGroup(Guid.NewGuid(), Now);

        Assert.Throws<DomainException>(() => occurrence.RecordActual(120m, 20m, null, null, Now));
        Assert.Throws<DomainException>(() => occurrence.RecordActual(20m, -120m, null, null, Now));
    }

    // ---------------------------------------------------------------- market links

    [Fact]
    public void A_market_link_records_its_resolution_exactly_once()
    {
        var link = NaturalEarthquakeMarket.Create(Guid.NewGuid(), Guid.NewGuid(),
            NaturalEarthquakeMarketKind.MaximumMagnitude, Now);
        var resolutionId = Guid.NewGuid();

        link.MarkResolved(resolutionId, true, Now);
        link.MarkResolved(Guid.NewGuid(), false, Now.AddHours(1));

        Assert.Equal(resolutionId, link.ResolutionId);
        Assert.True(link.Result);
        Assert.Equal(Now, link.ResolvedAt);
    }

    [Fact]
    public void A_weather_market_link_records_its_resolution_exactly_once()
    {
        var link = NaturalWeatherMarket.Create(Guid.NewGuid(), Guid.NewGuid(),
            NaturalWeatherMarketKind.MinimumTemperature, Now);
        var resolutionId = Guid.NewGuid();

        link.MarkResolved(resolutionId, false, Now);
        link.MarkResolved(Guid.NewGuid(), true, Now.AddHours(1));

        Assert.Equal(resolutionId, link.ResolutionId);
        Assert.False(link.Result);
    }

    // ---------------------------------------------------------------- market source configuration

    [Fact]
    public void An_earthquake_market_requires_a_resolution_boundary_at_or_after_its_close()
    {
        var market = EarthquakeMarket();

        Assert.Throws<DomainException>(() => market.ConfigureNaturalEarthquake("usgs", "jp-202604", PeriodEnd.AddHours(-1)));
        market.ConfigureNaturalEarthquake("usgs", "jp-202604", PeriodEnd.AddHours(12));
        Assert.Equal("usgs", market.SourceProvider);
        Assert.Equal("jp-202604", market.SourceSymbol);
        Assert.Equal("month", market.SourceInterval);
        Assert.Equal(PeriodEnd.AddHours(12), market.ExpectedResolutionAt);
        // A natural market never carries a strike price: a temperature threshold may legitimately be negative.
        Assert.Null(market.StrikePrice);
    }

    [Fact]
    public void An_unsupported_natural_provider_is_refused()
    {
        Assert.Throws<DomainException>(() => EarthquakeMarket().ConfigureNaturalEarthquake("binance", "jp-202604",
            PeriodEnd.AddHours(12)));
        Assert.Throws<DomainException>(() => WeatherMarket().ConfigureNaturalWeather("usgs", "tokyo-20260805",
            PeriodEnd.AddHours(12)));
    }

    [Fact]
    public void A_natural_source_can_only_be_configured_for_its_own_template()
    {
        Assert.Throws<DomainException>(() => EarthquakeMarket().ConfigureNaturalWeather("openmeteo", "tokyo-20260805",
            PeriodEnd.AddHours(12)));
        Assert.Throws<DomainException>(() => WeatherMarket().ConfigureNaturalEarthquake("usgs", "jp-202604",
            PeriodEnd.AddHours(12)));
    }

    [Fact]
    public void An_occurrence_key_with_unsupported_characters_is_refused() =>
        Assert.Throws<DomainException>(() => EarthquakeMarket().ConfigureNaturalEarthquake("usgs", "jp 202604",
            PeriodEnd.AddHours(12)));

    /// <summary>
    /// A natural market only becomes publishable once its source and resolution boundary exist, so a partially built
    /// market can never open.
    /// </summary>
    [Fact]
    public void A_natural_market_cannot_open_without_a_source_definition()
    {
        var market = EarthquakeMarket();
        market.AddOutcome("yes", "Да", 4_167, 0);
        market.AddOutcome("no", "Нет", 10_000 - 4_167, 1);

        Assert.Throws<DomainException>(() => market.Open(Now));

        market.ConfigureNaturalEarthquake("usgs", "jp-202604", PeriodEnd.AddHours(12));
        market.Open(Now);
        Assert.Equal(MarketStatus.Open, market.Status);
    }

    /// <summary>
    /// Order acceptance stops at the betting boundary while the market keeps observing its window, which is what makes
    /// a weather market tradeable for hours before a full day of observation.
    /// </summary>
    [Fact]
    public void A_weather_market_stops_accepting_orders_at_the_betting_boundary()
    {
        var opensAt = new DateTimeOffset(2026, 8, 4, 3, 0, 0, TimeSpan.Zero);
        var tradingClosesAt = new DateTimeOffset(2026, 8, 4, 14, 55, 0, TimeSpan.Zero);
        var closesAt = new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "natural-wx-openmeteo-tokyo-20260805-max", "Заголовок", "Правила",
            MarketTemplate.NaturalWeather, opensAt, closesAt, opensAt, tradingClosesAt);
        market.AddOutcome("yes", "Да", 6_000, 0);
        market.AddOutcome("no", "Нет", 4_000, 1);
        market.ConfigureNaturalWeather("openmeteo", "tokyo-20260805", closesAt.AddHours(6));
        market.Open(opensAt);

        Assert.True(market.AcceptsOrdersAt(tradingClosesAt.AddMinutes(-1)));
        Assert.False(market.AcceptsOrdersAt(tradingClosesAt));
        Assert.False(market.AcceptsOrdersAt(closesAt.AddHours(-1)));
    }

    // ---------------------------------------------------------------- fixtures

    private static NaturalEarthquakeCountry Country(string code) =>
        NaturalEarthquakeCountry.Create(code, "Japan", "Япония", "в Японии", true, 1, Now);

    private static NaturalWeatherCity City(
        string code,
        decimal latitude = 35.6895m,
        decimal longitude = 139.69171m,
        decimal elevation = 44m,
        long? locationId = 1850147L) =>
        NaturalWeatherCity.Create(code, "Tokyo", "Токио", "в Токио", "Japan", "Япония", "JP", locationId, latitude,
            longitude, elevation, "Asia/Tokyo", true, 1, Now);

    private static NaturalEarthquakeObservation Observation(string externalId, decimal magnitude) =>
        NaturalEarthquakeObservation.Create("usgs", externalId, "JP", PeriodStart.AddDays(2), magnitude, 35.5m, 139.5m,
            10m, "near Tokyo", Now, "natural-earth-10m-v1", Now);

    private static NaturalEarthquakeOccurrence Occurrence(
        int magnitudeRawBps = 4_167,
        int magnitudeBaseBps = 4_167,
        DateTimeOffset? historyEnd = null) =>
        NaturalEarthquakeOccurrence.Create("usgs", "JP", PeriodStart, PeriodEnd, 7, 8, magnitudeRawBps, magnitudeBaseBps,
            5_000, 5_000, NaturalThresholdSource.History, NaturalThresholdSource.History, PeriodStart.AddMonths(-24),
            historyEnd ?? PeriodStart, 24, 3.0m, "natural-earth-10m-v1", "[7.2,6.1]", "[9,7]", Now);

    private static NaturalWeatherOccurrence WeatherOccurrence(
        NaturalProbabilitySource source = NaturalProbabilitySource.Ensemble,
        NaturalFallbackReason reason = NaturalFallbackReason.None,
        string? detail = null,
        string unit = "celsius",
        decimal forecastMaximum = 33.6m,
        decimal forecastMinimum = 24.4m) =>
        NaturalWeatherOccurrence.Create("openmeteo", "tokyo", new DateOnly(2026, 8, 5), "Asia/Tokyo",
            new DateTimeOffset(2026, 8, 4, 15, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.Zero),
            35.6895m, 139.69171m, 44m, unit, "land", "gfs_seamless", forecastMaximum, forecastMinimum, 34, 24, 6_000,
            6_000, 3_000, 3_000, source, reason, detail, 31, "https://example.test/forecast", "https://example.test/ensemble",
            Now);

    private static Market EarthquakeMarket() => Market.Create(Guid.NewGuid(), "natural-eq-usgs-jp-202604-magnitude",
        "Заголовок", "Правила", MarketTemplate.NaturalEarthquake, PeriodStart, PeriodEnd, Now);

    private static Market WeatherMarket() => Market.Create(Guid.NewGuid(), "natural-wx-openmeteo-tokyo-20260805-max",
        "Заголовок", "Правила", MarketTemplate.NaturalWeather, PeriodStart, PeriodEnd, Now);
}
