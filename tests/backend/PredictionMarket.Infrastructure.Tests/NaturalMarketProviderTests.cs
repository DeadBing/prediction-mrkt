using System.Globalization;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class NaturalMarketProviderTests
{
    private static readonly DateTimeOffset WindowStart = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- USGS request shape

    /// <summary>
    /// The catalogue's <c>endtime</c> is inclusive, so the request stops one millisecond before the exclusive window
    /// end. Without this an event exactly on a month boundary would be counted in two months.
    /// </summary>
    [Fact]
    public void The_request_window_stops_one_millisecond_before_the_exclusive_end()
    {
        var url = UsgsEarthquakeProvider.BuildRelativeUrl(WindowStart, WindowEnd, 3.0m);

        Assert.Contains("starttime=2026-04-01T00:00:00.000", url, StringComparison.Ordinal);
        Assert.Contains("endtime=2026-04-30T23:59:59.999", url, StringComparison.Ordinal);
        Assert.Contains("minmagnitude=3", url, StringComparison.Ordinal);
        Assert.Contains("format=geojson", url, StringComparison.Ordinal);
        Assert.Contains($"limit={UsgsEarthquakeProvider.ResultLimit.ToString(CultureInfo.InvariantCulture)}", url,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_fractional_magnitude_filter_is_formatted_invariantly() =>
        Assert.Contains("minmagnitude=4.5", UsgsEarthquakeProvider.BuildRelativeUrl(WindowStart, WindowEnd, 4.5m),
            StringComparison.Ordinal);

    // ---------------------------------------------------------------- USGS parsing

    [Fact]
    public void A_catalogue_page_is_read_into_readings_with_utc_origin_times()
    {
        var json = Catalogue(
            Feature("us7000abcd", 5.4m, WindowStart.AddDays(2), 139.5m, 35.5m, 12.3m, "near Tokyo"),
            Feature("us7000efgh", 6.1m, WindowStart.AddDays(9), -70.6m, -33.4m, 40m, "Chile"));

        var result = UsgsEarthquakeProvider.Parse(json, WindowStart, WindowEnd, 3.0m);

        Assert.True(result.IsAvailable);
        Assert.Equal(0, result.UnreadableRows);
        Assert.Collection(result.Readings!,
            first =>
            {
                Assert.Equal("us7000abcd", first.ExternalId);
                Assert.Equal(5.4m, first.Magnitude);
                Assert.Equal(WindowStart.AddDays(2), first.OccurredAt);
                Assert.Equal(TimeSpan.Zero, first.OccurredAt.Offset);
                Assert.Equal(35.5m, first.Latitude);
                Assert.Equal(139.5m, first.Longitude);
                Assert.Equal(12.3m, first.DepthKm);
                Assert.Equal("near Tokyo", first.Place);
            },
            second => Assert.Equal("us7000efgh", second.ExternalId));
    }

    /// <summary>Explosions and quarry blasts share the catalogue but are not earthquakes, so they are filtered out.</summary>
    [Fact]
    public void Non_earthquake_catalogue_entries_are_filtered_rather_than_reported_as_unreadable()
    {
        var json = Catalogue(
            Feature("us1", 5.4m, WindowStart.AddDays(2), 139.5m, 35.5m, 10m, "near Tokyo"),
            Feature("us2", 4.2m, WindowStart.AddDays(3), 139.5m, 35.5m, 10m, "quarry", type: "quarry blast"),
            Feature("us3", 4.9m, WindowStart.AddDays(4), 139.5m, 35.5m, 10m, "test", type: "explosion"));

        var result = UsgsEarthquakeProvider.Parse(json, WindowStart, WindowEnd, 3.0m);

        Assert.Single(result.Readings!);
        Assert.Equal(0, result.UnreadableRows);
    }

    [Fact]
    public void A_reading_below_the_magnitude_filter_is_dropped_without_being_called_unreadable()
    {
        var json = Catalogue(
            Feature("us1", 2.9m, WindowStart.AddDays(2), 139.5m, 35.5m, 10m, "small"),
            Feature("us2", 3.0m, WindowStart.AddDays(3), 139.5m, 35.5m, 10m, "at the filter"));

        var result = UsgsEarthquakeProvider.Parse(json, WindowStart, WindowEnd, 3.0m);

        Assert.Single(result.Readings!);
        Assert.Equal("us2", result.Readings![0].ExternalId);
        Assert.Equal(0, result.UnreadableRows);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":null}")]
    [InlineData("{\"type\":2}")]
    [InlineData("{\"type\":\"  \"}")]
    public void An_ambiguous_event_type_prevents_treating_the_snapshot_as_complete(string properties)
    {
        var feature = """{"id":"revised-quake","properties":""" + properties
            + ""","geometry":{"type":"Point","coordinates":[139,35]}}""";
        var result = UsgsEarthquakeProvider.Parse(Catalogue(feature), WindowStart, WindowEnd, 3m);
        Assert.Equal(1, result.UnreadableRows);
        Assert.Empty(result.Readings!);
    }

    /// <summary>
    /// A page may contain a boundary event the inclusive request rounded in. The half-open window is authoritative, so
    /// such a row is not counted. It was read and belongs to the neighbouring window, so it is not reported as
    /// unreadable either: an unreadable row blocks resolution because it may have counted.
    /// </summary>
    [Fact]
    public void A_reading_outside_the_half_open_window_is_ignored_without_being_called_unreadable()
    {
        var json = Catalogue(
            Feature("before", 5m, WindowStart.AddMilliseconds(-1), 139.5m, 35.5m, 10m, "before"),
            Feature("start", 5m, WindowStart, 139.5m, 35.5m, 10m, "at start"),
            Feature("end", 5m, WindowEnd, 139.5m, 35.5m, 10m, "at end"));

        var result = UsgsEarthquakeProvider.Parse(json, WindowStart, WindowEnd, 3.0m);

        Assert.Single(result.Readings!);
        Assert.Equal("start", result.Readings![0].ExternalId);
        Assert.Equal(0, result.UnreadableRows);
    }

    [Fact]
    public void A_feature_missing_a_deciding_fact_is_reported_as_unreadable()
    {
        const string json = """
            {"type":"FeatureCollection","metadata":{"status":200},"features":[
              {"type":"Feature","id":"no-mag","properties":{"type":"earthquake","time":1775001600000},"geometry":{"type":"Point","coordinates":[139.5,35.5,10]}},
              {"type":"Feature","id":"no-time","properties":{"type":"earthquake","mag":5.0},"geometry":{"type":"Point","coordinates":[139.5,35.5,10]}},
              {"type":"Feature","properties":{"type":"earthquake","mag":5.0,"time":1775001600000},"geometry":{"type":"Point","coordinates":[139.5,35.5,10]}},
              {"type":"Feature","id":"no-geometry","properties":{"type":"earthquake","mag":5.0,"time":1775001600000}}
            ]}
            """;

        var result = UsgsEarthquakeProvider.Parse(json, new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), 3.0m);

        Assert.True(result.IsAvailable);
        Assert.Empty(result.Readings!);
        Assert.Equal(4, result.UnreadableRows);
    }

    [Fact]
    public void A_duplicate_provider_event_id_is_read_once()
    {
        var json = Catalogue(
            Feature("us1", 5m, WindowStart.AddDays(2), 139.5m, 35.5m, 10m, "first"),
            Feature("us1", 5.2m, WindowStart.AddDays(2), 139.5m, 35.5m, 10m, "duplicate"));

        var result = UsgsEarthquakeProvider.Parse(json, WindowStart, WindowEnd, 3.0m);

        Assert.Single(result.Readings!);
        Assert.Equal(5m, result.Readings![0].Magnitude);
    }

    [Fact]
    public void A_payload_whose_envelope_is_wrong_is_retryable()
    {
        Assert.False(UsgsEarthquakeProvider.Parse("{}", WindowStart, WindowEnd, 3.0m).IsAvailable);
        Assert.False(UsgsEarthquakeProvider.Parse("""{"features":{}}""", WindowStart, WindowEnd, 3.0m).IsAvailable);
        Assert.False(UsgsEarthquakeProvider
            .Parse("""{"metadata":{"status":503},"features":[]}""", WindowStart, WindowEnd, 3.0m).IsAvailable);
    }

    /// <summary>
    /// A page at the provider's result limit is truncated, not empty. Reporting it as an empty window would answer a
    /// count question with a number the catalogue never supported.
    /// </summary>
    [Fact]
    public void A_page_at_the_result_limit_is_retryable_rather_than_a_short_window()
    {
        var features = Enumerable.Range(0, UsgsEarthquakeProvider.ResultLimit)
            .Select(index => Feature($"us{index.ToString(CultureInfo.InvariantCulture)}", 5m, WindowStart.AddSeconds(index),
                139.5m, 35.5m, 10m, "bulk"));

        var result = UsgsEarthquakeProvider.Parse(Catalogue(features.ToArray()), WindowStart, WindowEnd, 3.0m);

        Assert.False(result.IsAvailable);
        Assert.Contains("must be split", result.RetryableError, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_window_is_a_valid_reading_of_zero_events()
    {
        var result = UsgsEarthquakeProvider.Parse("""{"metadata":{"status":200},"features":[]}""", WindowStart, WindowEnd, 3.0m);

        Assert.True(result.IsAvailable);
        Assert.Empty(result.Readings!);
    }

    // ---------------------------------------------------------------- USGS confirmation

    [Fact]
    public void Two_identical_confirmations_agree()
    {
        var readings = new[] { Reading("us1", 5.4m), Reading("us2", 6.1m) };

        Assert.Null(UsgsEarthquakeProvider.DescribeDisagreement(readings, [.. readings]));
    }

    /// <summary>
    /// A count is an aggregate, so a disagreeing event must not be dropped the way a single disagreeing calendar row
    /// can be: removing one quake would silently answer the count question with a lower number.
    /// </summary>
    [Fact]
    public void A_missing_event_in_either_confirmation_makes_the_whole_window_disagree()
    {
        var primary = new[] { Reading("us1", 5.4m), Reading("us2", 6.1m) };

        Assert.Contains("us2", UsgsEarthquakeProvider.DescribeDisagreement(primary, [primary[0]]), StringComparison.Ordinal);
        Assert.Contains("us2", UsgsEarthquakeProvider.DescribeDisagreement([primary[0]], primary), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("magnitude")]
    [InlineData("time")]
    [InlineData("latitude")]
    [InlineData("longitude")]
    public void A_difference_in_any_deciding_fact_makes_the_window_disagree(string field)
    {
        var primary = Reading("us1", 5.4m);
        var verification = field switch
        {
            "magnitude" => primary with { Magnitude = 5.5m },
            "time" => primary with { OccurredAt = primary.OccurredAt.AddSeconds(1) },
            "latitude" => primary with { Latitude = 35.6m },
            _ => primary with { Longitude = 139.6m }
        };

        Assert.NotNull(UsgsEarthquakeProvider.DescribeDisagreement([primary], [verification]));
    }

    /// <summary>
    /// The catalogue's <c>updated</c> stamp moves whenever felt reports arrive, without changing origin time, magnitude
    /// or location. Treating that as a disagreement would retry forever.
    /// </summary>
    [Fact]
    public void A_moved_update_stamp_or_place_alone_does_not_make_the_window_disagree()
    {
        var primary = Reading("us1", 5.4m);
        var verification = primary with
        {
            SourceUpdatedAt = primary.SourceUpdatedAt?.AddMinutes(5), Place = "12 km SSW of somewhere", DepthKm = 11m
        };

        Assert.Null(UsgsEarthquakeProvider.DescribeDisagreement([primary], [verification]));
    }

    // ---------------------------------------------------------------- Open-Meteo request shape

    /// <summary>
    /// Creation and settlement must describe the same question, so every request carries the identical observation
    /// point, unit, time zone, cell selection and calendar day.
    /// </summary>
    [Fact]
    public void Every_temperature_request_pins_the_same_observation_point()
    {
        var location = new NaturalWeatherLocation(35.6895m, 139.69171m, 44m, "Asia/Tokyo", "land");

        var query = OpenMeteoWeatherProvider.DailyQuery(location, new DateOnly(2026, 8, 5));

        Assert.Contains("latitude=35.6895", query, StringComparison.Ordinal);
        Assert.Contains("longitude=139.69171", query, StringComparison.Ordinal);
        Assert.Contains("elevation=44", query, StringComparison.Ordinal);
        Assert.Contains("daily=temperature_2m_max,temperature_2m_min", query, StringComparison.Ordinal);
        Assert.Contains("timezone=Asia%2FTokyo", query, StringComparison.Ordinal);
        Assert.Contains("temperature_unit=celsius", query, StringComparison.Ordinal);
        Assert.Contains("cell_selection=land", query, StringComparison.Ordinal);
        Assert.Contains("start_date=2026-08-05&end_date=2026-08-05", query, StringComparison.Ordinal);
    }

    [Fact]
    public void A_negative_coordinate_is_formatted_invariantly()
    {
        var query = OpenMeteoWeatherProvider.DailyQuery(
            new NaturalWeatherLocation(38.89511m, -77.03637m, 7m, "America/New_York", "land"), new DateOnly(2027, 1, 12));

        Assert.Contains("longitude=-77.03637", query, StringComparison.Ordinal);
        Assert.Contains("timezone=America%2FNew_York", query, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Open-Meteo daily parsing

    [Fact]
    public void A_daily_payload_is_read_into_a_forecast()
    {
        const string json = """
            {"latitude":35.7,"longitude":139.6875,"elevation":44.0,"timezone":"Asia/Tokyo",
             "daily_units":{"temperature_2m_max":"°C","temperature_2m_min":"°C"},
             "daily":{"time":["2026-08-05"],"temperature_2m_max":[33.6],"temperature_2m_min":[24.4]}}
            """;

        var (forecast, error) = OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo");

        Assert.Null(error);
        Assert.NotNull(forecast);
        Assert.Equal(33.6m, forecast.MaximumCelsius);
        Assert.Equal(24.4m, forecast.MinimumCelsius);
        Assert.Equal(35.7m, forecast.ResolvedLatitude);
        Assert.Equal(44m, forecast.ResolvedElevation);
    }

    [Fact]
    public void Missing_elevation_is_not_a_sea_level_observation()
    {
        var json = """{"latitude":35,"longitude":139,"timezone":"Asia/Tokyo","daily_units":{"temperature_2m_max":"°C","temperature_2m_min":"°C"},"daily":{"time":["2026-08-05"],"temperature_2m_max":[30],"temperature_2m_min":[20]}}""";
        var result = OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo");
        Assert.Null(result.Forecast);
        Assert.Contains("elevation", result.Error);
    }

    [Fact]
    public void An_impossible_magnitude_marks_a_USGS_snapshot_as_unreadable()
    {
        var result = UsgsEarthquakeProvider.Parse(Catalogue(Feature("us-invalid", 12.001m, WindowStart,
            139m, 35m, 10m, "Japan")), WindowStart, WindowEnd, 3m);
        Assert.Equal(1, result.UnreadableRows);
        Assert.Empty(result.Readings!);
    }

    [Theory]
    [InlineData(32, 0)]
    [InlineData(4096, 400)]
    public async Task Provider_response_limits_apply_after_headers(int maximumBytes, int bodyDelayMs)
    {
        using var client = new HttpClient(new DelayedCatalogueHandler(bodyDelayMs))
        {
            BaseAddress = new Uri("https://catalogue.test/"),
            MaxResponseContentBufferSize = maximumBytes,
            Timeout = TimeSpan.FromMilliseconds(100)
        };
        var provider = new UsgsEarthquakeProvider(client, client);
        var reading = await provider.FetchWindowAsync(WindowStart, WindowEnd, 3m);
        Assert.False(reading.IsAvailable);
        Assert.NotNull(reading.RetryableError);
    }

    private sealed class DelayedCatalogueHandler(int delay) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new CatalogueContent(delay) });
    }

    private sealed class CatalogueContent(int delay) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken token)
        {
            await Task.Delay(delay, token);
            await stream.WriteAsync("""{"type":"FeatureCollection","metadata":{"status":200},"features":[]}"""u8.ToArray(), token);
        }
    }

    [Theory]
    [InlineData("Asia/Tokyo", "°F", "°F")]
    [InlineData("Asia/Tokyo", "°C", "°F")]
    [InlineData("UTC", "°C", "°C")]
    public void Units_and_timezone_must_match_both_daily_extremes(string timezone, string maxUnit, string minUnit)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { timezone, latitude = 35, longitude = 139, elevation = 44,
            daily_units = new { temperature_2m_max = maxUnit, temperature_2m_min = minUnit },
            daily = new { time = new[] { "2026-08-05" }, temperature_2m_max = new[] { 60 }, temperature_2m_min = new[] { 40 } } });
        Assert.Null(OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo").Forecast);
    }

    /// <summary>A payload for another day cannot become a threshold; the requirement refuses to create the market.</summary>
    [Fact]
    public void A_daily_payload_for_another_date_is_refused()
    {
        const string json = """
            {"latitude":35.7,"longitude":139.6875,"elevation":44.0,"timezone":"Asia/Tokyo",
             "daily_units":{"temperature_2m_max":"°C","temperature_2m_min":"°C"},
             "daily":{"time":["2026-08-06"],"temperature_2m_max":[33.6],"temperature_2m_min":[24.4]}}
            """;

        var (forecast, error) = OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo");

        Assert.Null(forecast);
        Assert.Contains("2026-08-06", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"latitude":35.7,"longitude":139.7,"daily":{"time":["2026-08-05"],"temperature_2m_max":[null],"temperature_2m_min":[24.4]}}""")]
    [InlineData("""{"latitude":35.7,"longitude":139.7,"daily":{"time":["2026-08-05"],"temperature_2m_min":[24.4]}}""")]
    [InlineData("""{"latitude":35.7,"longitude":139.7,"daily":{"time":[],"temperature_2m_max":[33.6],"temperature_2m_min":[24.4]}}""")]
    [InlineData("""{"latitude":35.7,"longitude":139.7,"daily":{"time":["2026-08-05"],"temperature_2m_max":[20.0],"temperature_2m_min":[25.0]}}""")]
    [InlineData("""{"latitude":35.7,"longitude":139.7,"daily":{"time":["2026-08-05"],"temperature_2m_max":[120.0],"temperature_2m_min":[24.4]}}""")]
    [InlineData("""{"error":true,"reason":"No data available"}""")]
    [InlineData("""{"latitude":35.7,"longitude":139.7}""")]
    public void An_unusable_daily_payload_never_becomes_a_forecast(string json)
    {
        var (forecast, error) = OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo");

        Assert.Null(forecast);
        Assert.NotNull(error);
    }

    [Fact]
    public void A_daily_payload_without_resolved_coordinates_is_refused()
    {
        const string json = """{"daily":{"time":["2026-08-05"],"temperature_2m_max":[33.6],"temperature_2m_min":[24.4]}}""";

        var (forecast, error) = OpenMeteoWeatherProvider.ParseDaily(json, new DateOnly(2026, 8, 5), "Asia/Tokyo");

        Assert.Null(forecast);
        Assert.Contains("resolved coordinates", error, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Open-Meteo ensemble parsing

    /// <summary>The unsuffixed series is the control member, so an ensemble of N perturbations has N+1 members.</summary>
    [Fact]
    public void The_unsuffixed_series_is_read_as_the_control_member()
    {
        const string json = """
            {"daily":{"time":["2026-08-05"],
             "temperature_2m_max":[33.6],"temperature_2m_max_member01":[34.2],"temperature_2m_max_member02":[32.8],
             "temperature_2m_min":[24.4],"temperature_2m_min_member01":[25.0],"temperature_2m_min_member02":[23.9]}}
            """;

        var (members, error) = OpenMeteoWeatherProvider.ParseEnsemble(json, new DateOnly(2026, 8, 5));

        Assert.Null(error);
        Assert.Equal(3, members!.Count);
        Assert.Equal(["member00", "member01", "member02"], members.Select(member => member.Name));
        Assert.All(members, member => Assert.True(member.IsValid));
        Assert.Equal(33.6m, members[0].MaximumCelsius);
    }

    [Fact]
    public void A_member_missing_one_extreme_is_returned_as_invalid()
    {
        const string json = """
            {"daily":{"time":["2026-08-05"],
             "temperature_2m_max":[33.6],"temperature_2m_max_member01":[34.2],
             "temperature_2m_min":[24.4],"temperature_2m_min_member01":[null]}}
            """;

        var (members, error) = OpenMeteoWeatherProvider.ParseEnsemble(json, new DateOnly(2026, 8, 5));

        Assert.Null(error);
        Assert.Equal(2, members!.Count);
        Assert.True(members.Single(member => member.Name == "member00").IsValid);
        Assert.False(members.Single(member => member.Name == "member01").IsValid);
    }

    /// <summary>
    /// A member whose minimum exceeds its maximum is internally inconsistent, so it is not trusted for either question
    /// rather than half-used.
    /// </summary>
    [Fact]
    public void An_internally_inconsistent_member_is_invalid_for_both_questions()
    {
        const string json = """
            {"daily":{"time":["2026-08-05"],
             "temperature_2m_max":[20.0],"temperature_2m_min":[25.0]}}
            """;

        var (members, error) = OpenMeteoWeatherProvider.ParseEnsemble(json, new DateOnly(2026, 8, 5));

        Assert.Null(error);
        Assert.False(members!.Single().IsValid);
    }

    [Fact]
    public void An_ensemble_payload_for_another_date_or_without_members_is_refused()
    {
        Assert.NotNull(OpenMeteoWeatherProvider.ParseEnsemble("""
            {"daily":{"time":["2026-08-06"],"temperature_2m_max":[33.6],"temperature_2m_min":[24.4]}}
            """, new DateOnly(2026, 8, 5)).Error);
        Assert.NotNull(OpenMeteoWeatherProvider.ParseEnsemble("""
            {"daily":{"time":["2026-08-05"]}}
            """, new DateOnly(2026, 8, 5)).Error);
        Assert.NotNull(OpenMeteoWeatherProvider.ParseEnsemble("""{"error":true,"reason":"model unavailable"}""",
            new DateOnly(2026, 8, 5)).Error);
    }

    [Fact]
    public void An_implausible_member_reading_is_treated_as_missing()
    {
        const string json = """
            {"daily":{"time":["2026-08-05"],"temperature_2m_max":[400.0],"temperature_2m_min":[24.4]}}
            """;

        var (members, _) = OpenMeteoWeatherProvider.ParseEnsemble(json, new DateOnly(2026, 8, 5));

        Assert.False(members!.Single().IsValid);
    }

    // ---------------------------------------------------------------- boundary locator

    [Fact]
    public void The_embedded_boundary_dataset_declares_its_version_and_supported_countries()
    {
        var locator = NaturalCountryLocator.Shared;

        Assert.Equal("natural-earth-10m-v1", locator.GeoVersion);
        Assert.Equal(16, locator.SupportedCountryCodes.Count);
        Assert.All(new[] { "JP", "ID", "CL", "MX", "TR", "PH", "US", "PE", "CN", "IR", "GR", "IT", "NZ", "EC", "IN", "NP" },
            code => Assert.True(locator.Supports(code)));
        Assert.False(locator.Supports("DE"));
        Assert.False(locator.Supports(""));
    }

    [Theory]
    [InlineData(35.6895, 139.69171, "JP")]
    [InlineData(43.5, 142.0, "JP")]
    [InlineData(-6.21462, 106.84513, "ID")]
    [InlineData(-0.30, 100.37, "ID")]
    [InlineData(-33.4489, -70.6693, "CL")]
    [InlineData(19.42847, -99.12766, "MX")]
    [InlineData(39.91987, 32.85427, "TR")]
    [InlineData(41.01, 28.98, "TR")]
    [InlineData(14.6042, 120.9822, "PH")]
    [InlineData(10.32, 123.89, "PH")]
    [InlineData(38.89511, -77.03637, "US")]
    [InlineData(61.2181, -149.9003, "US")]
    [InlineData(21.3069, -157.8583, "US")]
    [InlineData(-12.0464, -77.0428, "PE")]
    [InlineData(30.5728, 104.0668, "CN")]
    [InlineData(35.69439, 51.42151, "IR")]
    [InlineData(37.9838, 23.7275, "GR")]
    [InlineData(35.2, 25.0, "GR")]
    [InlineData(41.9028, 12.4964, "IT")]
    [InlineData(37.5, 14.0, "IT")]
    [InlineData(-41.2865, 174.7762, "NZ")]
    [InlineData(-0.1807, -78.4678, "EC")]
    [InlineData(28.6139, 77.209, "IN")]
    [InlineData(27.7172, 85.324, "NP")]
    public void An_inland_epicentre_is_attributed_to_its_country(double latitude, double longitude, string expected) =>
        Assert.Equal(expected, NaturalCountryLocator.Shared.Locate((decimal)latitude, (decimal)longitude));

    /// <summary>
    /// Only land inside a national boundary counts. An offshore epicentre is deliberately not attributed, even where
    /// the catalogue labels it with a country name, because the boundary set is the published rule.
    /// </summary>
    [Theory]
    [InlineData(38.0, 143.0)]
    [InlineData(0.0, -140.0)]
    [InlineData(-56.177, -28.1811)]
    [InlineData(-30.0, -75.0)]
    public void An_offshore_epicentre_is_not_attributed_to_any_country(double latitude, double longitude) =>
        Assert.Null(NaturalCountryLocator.Shared.Locate((decimal)latitude, (decimal)longitude));

    [Theory]
    [InlineData(52.52, 13.405)]
    [InlineData(25.033, 121.5654)]
    [InlineData(13.4443, 144.7937)]
    [InlineData(18.4655, -66.1057)]
    public void A_point_outside_the_supported_countries_is_not_attributed(double latitude, double longitude) =>
        Assert.Null(NaturalCountryLocator.Shared.Locate((decimal)latitude, (decimal)longitude));

    [Theory]
    [InlineData(91, 0)]
    [InlineData(-91, 0)]
    [InlineData(0, 181)]
    [InlineData(0, -181)]
    public void A_coordinate_off_the_earth_is_not_attributed(int latitude, int longitude) =>
        Assert.Null(NaturalCountryLocator.Shared.Locate(latitude, longitude));

    /// <summary>
    /// Attribution has to be identical for the history that produced a threshold and for the reading that settles it,
    /// so the locator is deterministic and free of hidden state.
    /// </summary>
    [Fact]
    public void Repeated_attribution_of_the_same_point_is_identical()
    {
        var locator = NaturalCountryLocator.Shared;

        Assert.Equal(Enumerable.Repeat("JP", 50), Enumerable.Range(0, 50).Select(_ => locator.Locate(35.6895m, 139.69171m)));
    }

    // ---------------------------------------------------------------- mock providers

    [Fact]
    public async Task The_mock_catalogue_only_reports_quakes_that_have_already_happened()
    {
        var clock = new FixedClock(WindowStart.AddDays(10));
        var provider = new MockNaturalEarthquakeProvider(clock);

        var result = await provider.FetchWindowAsync(WindowStart, WindowEnd, 3.0m);

        Assert.True(result.IsAvailable);
        Assert.NotEmpty(result.Readings!);
        Assert.All(result.Readings!, reading =>
        {
            Assert.InRange(reading.OccurredAt, WindowStart, clock.GetUtcNow());
            Assert.True(reading.Magnitude >= 3.0m);
        });
    }

    /// <summary>Mock epicentres must fall inside the real boundary dataset, otherwise no mock market can ever resolve.</summary>
    [Fact]
    public async Task Every_mock_epicentre_is_attributed_to_a_supported_country()
    {
        var provider = new MockNaturalEarthquakeProvider(new FixedClock(WindowEnd));

        var result = await provider.FetchWindowAsync(WindowStart, WindowEnd, 3.0m);

        Assert.NotEmpty(result.Readings!);
        Assert.All(result.Readings!, reading =>
            Assert.NotNull(NaturalCountryLocator.Shared.Locate(reading.Latitude, reading.Longitude)));
    }

    [Fact]
    public async Task The_mock_catalogue_is_deterministic()
    {
        var first = await new MockNaturalEarthquakeProvider(new FixedClock(WindowEnd))
            .FetchWindowAsync(WindowStart, WindowEnd, 3.0m);
        var second = await new MockNaturalEarthquakeProvider(new FixedClock(WindowEnd))
            .FetchConfirmedWindowAsync(WindowStart, WindowEnd, 3.0m);

        Assert.Equal(first.Readings!.Select(reading => reading.ExternalId), second.Readings!.Select(reading => reading.ExternalId));
    }

    [Fact]
    public async Task The_mock_weather_provider_reports_a_consistent_forecast_ensemble_and_settlement()
    {
        var provider = new MockNaturalWeatherProvider();
        var location = new NaturalWeatherLocation(35.6895m, 139.69171m, 44m, "Asia/Tokyo", "land");
        var targetDate = new DateOnly(2026, 8, 5);

        var forecast = await provider.FetchForecastAsync(location, targetDate);
        var ensemble = await provider.FetchEnsembleAsync(location, targetDate, "gfs_seamless");
        var settlement = await provider.FetchSettlementAsync(location, targetDate);

        Assert.True(forecast.IsAvailable);
        Assert.Equal(targetDate, forecast.Forecast!.TargetDate);
        Assert.True(forecast.Forecast.MinimumCelsius <= forecast.Forecast.MaximumCelsius);
        Assert.True(ensemble.IsAvailable);
        Assert.True(ensemble.Members!.Count(member => member.IsValid) >= 10);
        Assert.True(settlement.IsAvailable);
        Assert.Equal(targetDate, settlement.Forecast!.TargetDate);
        Assert.NotNull(settlement.VerificationSourceUrl);
    }

    // ---------------------------------------------------------------- fixtures

    private static NaturalEarthquakeReading Reading(string externalId, decimal magnitude) =>
        new(externalId, WindowStart.AddDays(2), magnitude, 35.5m, 139.5m, 10m, "near Tokyo", WindowStart.AddDays(3));

    private static string Catalogue(params string[] features) =>
        "{\"type\":\"FeatureCollection\",\"metadata\":{\"status\":200},\"features\":[" +
        string.Join(",", features) + "]}";

    private static string Feature(
        string id,
        decimal magnitude,
        DateTimeOffset occurredAt,
        decimal longitude,
        decimal latitude,
        decimal depth,
        string place,
        string type = "earthquake")
    {
        static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        static string Epoch(DateTimeOffset value) =>
            value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        return "{\"type\":\"Feature\",\"id\":\"" + id + "\",\"properties\":{" +
               "\"mag\":" + Number(magnitude) + "," +
               "\"place\":\"" + place + "\"," +
               "\"time\":" + Epoch(occurredAt) + "," +
               "\"updated\":" + Epoch(occurredAt.AddHours(1)) + "," +
               "\"type\":\"" + type + "\"}," +
               "\"geometry\":{\"type\":\"Point\",\"coordinates\":[" +
               Number(longitude) + "," + Number(latitude) + "," + Number(depth) + "]}}";
    }
}
