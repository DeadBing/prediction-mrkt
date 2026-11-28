using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Reads the USGS FDSN event catalogue.
/// <para>
/// Windows are half-open <c>[start, end)</c>: the provider's <c>endtime</c> is inclusive, so the request stops one
/// millisecond early and every reading is re-checked against the window. A quake exactly on a month boundary can
/// therefore never be counted in two months.
/// </para>
/// </summary>
public sealed class UsgsEarthquakeProvider(HttpClient primaryClient, HttpClient verificationClient)
    : INaturalEarthquakeProvider
{
    /// <summary>The provider refuses more than this per query, so a fuller window must be split rather than truncated.</summary>
    internal const int ResultLimit = 20_000;

    public string Name => "usgs";

    public Task<NaturalEarthquakeFetchResult> FetchWindowAsync(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
        decimal minimumMagnitude, CancellationToken cancellationToken = default) =>
        FetchSingleAsync(primaryClient, "primary", startInclusive, endExclusive, minimumMagnitude, cancellationToken);

    public async Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(DateTimeOffset startInclusive,
        DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default)
    {
        var primaryTask = FetchSingleAsync(primaryClient, "primary", startInclusive, endExclusive, minimumMagnitude, cancellationToken);
        var verificationTask = FetchSingleAsync(verificationClient, "verification", startInclusive, endExclusive, minimumMagnitude, cancellationToken);
        await Task.WhenAll(primaryTask, verificationTask);
        var primary = await primaryTask;
        var verification = await verificationTask;
        if (!primary.IsAvailable || !verification.IsAvailable)
        {
            var errors = new[] { primary.RetryableError, verification.RetryableError }
                .Where(error => !string.IsNullOrWhiteSpace(error));
            return NaturalEarthquakeFetchResult.Retryable(
                $"Earthquake catalogue confirmations are unavailable: {string.Join(" ", errors)}");
        }

        var disagreement = DescribeDisagreement(primary.Readings!, verification.Readings!);
        return disagreement is null
            ? NaturalEarthquakeFetchResult.Available(primary.Readings!, primary.SourceUrl, verification.SourceUrl,
                primary.UnreadableRows + verification.UnreadableRows)
            : NaturalEarthquakeFetchResult.Retryable($"Earthquake catalogue confirmations disagree: {disagreement}");
    }

    /// <summary>
    /// Returns null when both confirmations describe exactly the same catalogue, otherwise the first difference.
    /// <para>
    /// A count is an aggregate, so a disagreeing event must not simply be dropped the way a single disagreeing
    /// calendar row can be: removing one quake would silently answer the count question with a lower number. The whole
    /// window is therefore retried instead.
    /// </para>
    /// <para>
    /// Only the deciding facts are compared. The catalogue's <c>updated</c> timestamp moves whenever felt reports
    /// arrive, without changing origin time, magnitude or location, and treating that as a disagreement would retry
    /// forever.
    /// </para>
    /// </summary>
    internal static string? DescribeDisagreement(
        IReadOnlyList<NaturalEarthquakeReading> primary,
        IReadOnlyList<NaturalEarthquakeReading> verification)
    {
        var verificationById = verification.ToDictionary(reading => reading.ExternalId, StringComparer.Ordinal);
        foreach (var reading in primary)
        {
            if (!verificationById.TryGetValue(reading.ExternalId, out var other))
                return $"event {reading.ExternalId} is missing from the verification reading";
            if (reading.OccurredAt != other.OccurredAt || reading.Magnitude != other.Magnitude ||
                reading.Latitude != other.Latitude || reading.Longitude != other.Longitude)
                return $"event {reading.ExternalId} differs between readings";
        }

        var primaryIds = primary.Select(reading => reading.ExternalId).ToHashSet(StringComparer.Ordinal);
        var extra = verification.FirstOrDefault(reading => !primaryIds.Contains(reading.ExternalId));
        return extra is null ? null : $"event {extra.ExternalId} is missing from the primary reading";
    }

    private static async Task<NaturalEarthquakeFetchResult> FetchSingleAsync(
        HttpClient client,
        string confirmationName,
        DateTimeOffset startInclusive,
        DateTimeOffset endExclusive,
        decimal minimumMagnitude,
        CancellationToken cancellationToken)
    {
        if (startInclusive >= endExclusive)
            return NaturalEarthquakeFetchResult.Retryable("Earthquake window start must precede its end.");
        var relativeUrl = BuildRelativeUrl(startInclusive, endExclusive, minimumMagnitude);
        var sourceUrl = client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return NaturalEarthquakeFetchResult.Retryable(
                    $"Earthquake catalogue {confirmationName} returned retryable HTTP {(int)response.StatusCode}.");
            // The catalogue answers 400 when a window exceeds its result limit. The caller must split the window, so
            // this is retryable rather than an empty window.
            if (response.StatusCode == HttpStatusCode.BadRequest)
                return NaturalEarthquakeFetchResult.Retryable(
                    $"Earthquake catalogue {confirmationName} rejected the window {startInclusive:O}..{endExclusive:O}; it may exceed the result limit.");
            if (!response.IsSuccessStatusCode)
                return NaturalEarthquakeFetchResult.Retryable(
                    $"Earthquake catalogue {confirmationName} returned HTTP {(int)response.StatusCode}.");
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = Parse(json, startInclusive, endExclusive, minimumMagnitude);
            return parsed.RetryableError is null
                ? NaturalEarthquakeFetchResult.Available(parsed.Readings!, sourceUrl, unreadableRows: parsed.UnreadableRows)
                : NaturalEarthquakeFetchResult.Retryable($"Earthquake catalogue {confirmationName}: {parsed.RetryableError}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NaturalEarthquakeFetchResult.Retryable($"Earthquake catalogue {confirmationName} request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return NaturalEarthquakeFetchResult.Retryable($"Earthquake catalogue {confirmationName} request failed: {exception.Message}");
        }
        catch (JsonException exception)
        {
            return NaturalEarthquakeFetchResult.Retryable($"Earthquake catalogue {confirmationName} returned malformed JSON: {exception.Message}");
        }
    }

    internal static string BuildRelativeUrl(DateTimeOffset startInclusive, DateTimeOffset endExclusive, decimal minimumMagnitude)
    {
        var start = startInclusive.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        var end = endExclusive.ToUniversalTime().AddMilliseconds(-1).ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        var magnitude = minimumMagnitude.ToString("0.############################", CultureInfo.InvariantCulture);
        return $"fdsnws/event/1/query?format=geojson&starttime={start}&endtime={end}&minmagnitude={magnitude}" +
               $"&orderby=time-asc&limit={ResultLimit.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Parses one GeoJSON page. A feature that cannot be read unambiguously is reported as unreadable and never
    /// counted; a payload whose envelope is wrong makes the whole window retryable.
    /// </summary>
    internal static NaturalEarthquakeFetchResult Parse(string json, DateTimeOffset startInclusive,
        DateTimeOffset endExclusive, decimal minimumMagnitude)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("features", out var features) ||
            features.ValueKind != JsonValueKind.Array)
            return NaturalEarthquakeFetchResult.Retryable("unexpected catalogue payload shape.");
        if (root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("status", out var status) && status.TryGetInt32(out var statusCode) && statusCode != 200)
            return NaturalEarthquakeFetchResult.Retryable($"catalogue reported status {statusCode.ToString(CultureInfo.InvariantCulture)}.");
        if (features.GetArrayLength() >= ResultLimit)
            return NaturalEarthquakeFetchResult.Retryable(
                "catalogue returned the maximum number of events, so the window is truncated and must be split.");

        var readings = new List<NaturalEarthquakeReading>(features.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unreadable = 0;
        foreach (var feature in features.EnumerateArray())
        {
            if (feature.ValueKind != JsonValueKind.Object) { unreadable++; continue; }
            var externalId = ReadString(feature, "id");
            if (!feature.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object ||
                !feature.TryGetProperty("geometry", out var geometry) || geometry.ValueKind != JsonValueKind.Object ||
                externalId is null)
            {
                unreadable++;
                continue;
            }

            // Explosions, quarry blasts and other non-tectonic entries share the catalogue but are not earthquakes.
            var eventType = ReadString(properties, "type");
            if (eventType is null)
            {
                unreadable++;
                continue;
            }
            if (!string.Equals(eventType, "earthquake", StringComparison.OrdinalIgnoreCase)) continue;

            if (!TryReadDecimal(properties, "mag", out var magnitude) || magnitude is < -2m or > 12m ||
                !TryReadEpochMilliseconds(properties, "time", out var occurredAt) ||
                !TryReadCoordinates(geometry, out var longitude, out var latitude, out var depth))
            {
                unreadable++;
                continue;
            }

            // A page may legitimately contain a boundary event the request rounded in; the half-open window is
            // authoritative. That event was read and belongs to the neighbouring window, so it is neither counted nor
            // reported as unreadable: unreadable rows block resolution and must mean a row that may have counted.
            if (occurredAt < startInclusive || occurredAt >= endExclusive) continue;
            if (magnitude < minimumMagnitude) continue;
            if (!seen.Add(externalId)) continue;

            TryReadEpochMilliseconds(properties, "updated", out var updatedAt);
            readings.Add(new NaturalEarthquakeReading(externalId, occurredAt, magnitude, latitude, longitude, depth,
                ReadString(properties, "place"), updatedAt == default ? null : updatedAt));
        }

        return NaturalEarthquakeFetchResult.Available(readings, null, null, unreadable);
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim() is { Length: > 0 } text ? text : null
            : null;

    private static bool TryReadDecimal(JsonElement element, string name, out decimal value)
    {
        value = 0m;
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
               property.TryGetDecimal(out value);
    }

    private static bool TryReadEpochMilliseconds(JsonElement element, string name, out DateTimeOffset value)
    {
        value = default;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt64(out var milliseconds)) return false;
        if (milliseconds is < -62_135_596_800_000L or > 253_402_300_799_999L) return false;
        value = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToUniversalTime();
        return true;
    }

    private static bool TryReadCoordinates(JsonElement geometry, out decimal longitude, out decimal latitude, out decimal? depth)
    {
        longitude = 0m;
        latitude = 0m;
        depth = null;
        if (!geometry.TryGetProperty("coordinates", out var coordinates) || coordinates.ValueKind != JsonValueKind.Array ||
            coordinates.GetArrayLength() < 2) return false;
        var values = coordinates.EnumerateArray().ToArray();
        if (values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetDecimal(out longitude)) return false;
        if (values[1].ValueKind != JsonValueKind.Number || !values[1].TryGetDecimal(out latitude)) return false;
        if (longitude is < -180m or > 180m || latitude is < -90m or > 90m) return false;
        if (values.Length > 2 && values[2].ValueKind == JsonValueKind.Number && values[2].TryGetDecimal(out var parsedDepth))
            depth = parsedDepth;
        return true;
    }
}

/// <summary>
/// Reads Open-Meteo. Three endpoints are used and they must agree on the observation point: the deterministic forecast
/// creates the threshold, the ensemble creates the probability, and the historical forecast settles.
/// </summary>
public sealed class OpenMeteoWeatherProvider(
    HttpClient forecastClient,
    HttpClient ensembleClient,
    HttpClient settlementPrimaryClient,
    HttpClient settlementVerificationClient) : INaturalWeatherProvider
{
    private const int MaximumEnsembleMembers = 100;

    public string Name => "openmeteo";

    public Task<NaturalTemperatureFetchResult> FetchForecastAsync(NaturalWeatherLocation location, DateOnly targetDate,
        CancellationToken cancellationToken = default) =>
        FetchDailyAsync(forecastClient, "forecast", "v1/forecast", location, targetDate, cancellationToken);

    public async Task<NaturalEnsembleFetchResult> FetchEnsembleAsync(NaturalWeatherLocation location, DateOnly targetDate,
        string ensembleModel, CancellationToken cancellationToken = default)
    {
        var model = ensembleModel?.Trim().ToLowerInvariant() ?? string.Empty;
        if (model.Length == 0 || model.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            return NaturalEnsembleFetchResult.Retryable("Ensemble model name is not usable.");
        var relativeUrl = $"v1/ensemble?{DailyQuery(location, targetDate)}&models={model}";
        var sourceUrl = Absolute(ensembleClient, relativeUrl);
        try
        {
            var payload = await ReadAsync(ensembleClient, "ensemble", relativeUrl, cancellationToken);
            if (payload.Error is not null) return NaturalEnsembleFetchResult.Retryable(payload.Error);
            var members = ParseEnsemble(payload.Json!, targetDate);
            if (members.Error is not null)
                return NaturalEnsembleFetchResult.Retryable($"Ensemble reading is not usable: {members.Error}");
            using var document = JsonDocument.Parse(payload.Json!);
            var root = document.RootElement;
            var daily = root.GetProperty("daily");
            var celsius = root.TryGetProperty("daily_units", out var units) && units.ValueKind == JsonValueKind.Object &&
                daily.EnumerateObject().Where(x => x.Name.StartsWith("temperature_2m_", StringComparison.Ordinal))
                    .All(field => ReadString(units, field.Name) == "°C");
            if (!celsius || ReadString(root, "timezone") != location.TimeZoneId)
                return NaturalEnsembleFetchResult.Retryable("Ensemble units or time zone disagree with the requested local day.");
            var resolved = celsius && root.TryGetProperty("latitude", out var lat) && lat.ValueKind == JsonValueKind.Number && lat.TryGetDecimal(out var latitude) &&
                root.TryGetProperty("longitude", out var lon) && lon.ValueKind == JsonValueKind.Number && lon.TryGetDecimal(out var longitude) &&
                root.TryGetProperty("elevation", out var height) && height.ValueKind == JsonValueKind.Number && height.TryGetDecimal(out var elevation) &&
                root.TryGetProperty("timezone", out var zone) && zone.ValueKind == JsonValueKind.String
                ? new NaturalWeatherLocation(latitude, longitude, elevation, zone.GetString()!, location.CellSelection) : null;
            return NaturalEnsembleFetchResult.Available(members.Members!, sourceUrl) with { ResolvedLocation = resolved };
        }
        catch (JsonException exception)
        {
            return NaturalEnsembleFetchResult.Retryable($"Ensemble returned malformed JSON: {exception.Message}");
        }
    }

    public async Task<NaturalTemperatureFetchResult> FetchSettlementAsync(NaturalWeatherLocation location,
        DateOnly targetDate, CancellationToken cancellationToken = default)
    {
        var primaryTask = FetchDailyAsync(settlementPrimaryClient, "settlement primary", "v1/forecast", location, targetDate, cancellationToken);
        var verificationTask = FetchDailyAsync(settlementVerificationClient, "settlement verification", "v1/forecast", location, targetDate, cancellationToken);
        await Task.WhenAll(primaryTask, verificationTask);
        var primary = await primaryTask;
        var verification = await verificationTask;
        if (!primary.IsAvailable || !verification.IsAvailable)
        {
            var errors = new[] { primary.RetryableError, verification.RetryableError }
                .Where(error => !string.IsNullOrWhiteSpace(error));
            return NaturalTemperatureFetchResult.Retryable(
                $"Temperature settlement confirmations are unavailable: {string.Join(" ", errors)}");
        }

        // Both confirmations must report the same day and the same extremes; a value observed mid-revision must not
        // decide a payout.
        if (primary.Forecast != verification.Forecast)
            return NaturalTemperatureFetchResult.Retryable(
                "Temperature settlement confirmations disagree on the target day readings.");
        return NaturalTemperatureFetchResult.Available(primary.Forecast!, primary.SourceUrl, verification.SourceUrl);
    }

    private async Task<NaturalTemperatureFetchResult> FetchDailyAsync(HttpClient client, string label, string path,
        NaturalWeatherLocation location, DateOnly targetDate, CancellationToken cancellationToken)
    {
        var relativeUrl = $"{path}?{DailyQuery(location, targetDate)}";
        var sourceUrl = Absolute(client, relativeUrl);
        try
        {
            var payload = await ReadAsync(client, label, relativeUrl, cancellationToken);
            if (payload.Error is not null) return NaturalTemperatureFetchResult.Retryable(payload.Error);
            var parsed = ParseDaily(payload.Json!, targetDate, location.TimeZoneId);
            return parsed.Error is null
                ? NaturalTemperatureFetchResult.Available(parsed.Forecast!, sourceUrl)
                : NaturalTemperatureFetchResult.Retryable($"Temperature {label} reading is not usable: {parsed.Error}");
        }
        catch (JsonException exception)
        {
            return NaturalTemperatureFetchResult.Retryable($"Temperature {label} returned malformed JSON: {exception.Message}");
        }
    }

    /// <summary>
    /// The identical parameter set for every endpoint. Coordinates, elevation, unit, time zone, cell selection and the
    /// calendar day must match exactly, otherwise creation and settlement would describe different questions.
    /// </summary>
    internal static string DailyQuery(NaturalWeatherLocation location, DateOnly targetDate)
    {
        var date = targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"latitude={Number(location.Latitude)}&longitude={Number(location.Longitude)}" +
               $"&elevation={Number(location.Elevation)}&daily=temperature_2m_max,temperature_2m_min" +
               $"&timezone={Uri.EscapeDataString(location.TimeZoneId)}" +
               $"&temperature_unit={NaturalWeatherPlanner.TemperatureUnit}" +
               $"&cell_selection={Uri.EscapeDataString(location.CellSelection)}" +
               $"&start_date={date}&end_date={date}";
    }

    internal static (NaturalTemperatureForecast? Forecast, string? Error) ParseDaily(string json, DateOnly targetDate, string timeZoneId)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return (null, "unexpected payload shape");
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.True)
            return (null, ReadString(root, "reason") ?? "provider reported an error");
        if (!root.TryGetProperty("daily", out var daily) || daily.ValueKind != JsonValueKind.Object)
            return (null, "the payload has no daily block");
        if (!TryReadSingleDate(daily, targetDate, out var dateError)) return (null, dateError);
        if (!TryReadSingleNumber(daily, "temperature_2m_max", out var maximum))
            return (null, "the daily maximum temperature is missing or not a number");
        if (!TryReadSingleNumber(daily, "temperature_2m_min", out var minimum))
            return (null, "the daily minimum temperature is missing or not a number");
        if (minimum > maximum) return (null, "the daily minimum exceeds the daily maximum");
        if (maximum is < -95m or > 65m || minimum is < -95m or > 65m)
            return (null, "a daily temperature is outside the plausible range");
        if (!TryReadDecimal(root, "latitude", out var latitude) || !TryReadDecimal(root, "longitude", out var longitude))
            return (null, "the payload has no resolved coordinates");
        if (!TryReadDecimal(root, "elevation", out var elevation))
            return (null, "the payload has no resolved elevation");
        if (ReadString(root, "timezone") != timeZoneId || !root.TryGetProperty("daily_units", out var units) ||
            units.ValueKind != JsonValueKind.Object || ReadString(units, "temperature_2m_max") != "°C" ||
            ReadString(units, "temperature_2m_min") != "°C")
            return (null, "the provider must confirm the requested time zone and both Celsius units");
        return (new NaturalTemperatureForecast(targetDate, maximum, minimum, latitude, longitude, elevation), null);
    }

    /// <summary>
    /// Reads every ensemble member of the target day. The unsuffixed series is the control member, and a member
    /// missing either extreme is returned as invalid so the caller can enforce the minimum member count itself.
    /// </summary>
    internal static (IReadOnlyList<NaturalEnsembleMember>? Members, string? Error) ParseEnsemble(string json, DateOnly targetDate)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return (null, "unexpected payload shape");
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.True)
            return (null, ReadString(root, "reason") ?? "provider reported an error");
        if (!root.TryGetProperty("daily", out var daily) || daily.ValueKind != JsonValueKind.Object)
            return (null, "the payload has no daily block");
        if (!TryReadSingleDate(daily, targetDate, out var dateError)) return (null, dateError);

        var maximums = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        var minimums = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        foreach (var property in daily.EnumerateObject())
        {
            if (property.Name == "time") continue;
            if (TryMemberName(property.Name, "temperature_2m_max", out var maximumMember))
                maximums[maximumMember] = ReadFirstOptionalNumber(property.Value);
            else if (TryMemberName(property.Name, "temperature_2m_min", out var minimumMember))
                minimums[minimumMember] = ReadFirstOptionalNumber(property.Value);
        }

        if (maximums.Count == 0 || minimums.Count == 0) return (null, "the payload contains no ensemble members");
        if (maximums.Count > MaximumEnsembleMembers || minimums.Count > MaximumEnsembleMembers)
            return (null, "the payload contains an implausible number of ensemble members");

        var members = maximums.Keys.Union(minimums.Keys, StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => new NaturalEnsembleMember(name,
                maximums.TryGetValue(name, out var maximum) ? Plausible(maximum) : null,
                minimums.TryGetValue(name, out var minimum) ? Plausible(minimum) : null))
            // A member whose minimum exceeds its maximum is internally inconsistent and cannot be trusted for either
            // question, so it is reported as invalid rather than half-used.
            .Select(member => member.MaximumCelsius.HasValue && member.MinimumCelsius.HasValue &&
                              member.MinimumCelsius.Value > member.MaximumCelsius.Value
                ? new NaturalEnsembleMember(member.Name, null, null)
                : member)
            .ToArray();
        return (members, null);
    }

    private static decimal? Plausible(decimal? value) => value is >= -95m and <= 65m ? value : null;

    private static bool TryMemberName(string propertyName, string variable, out string memberName)
    {
        memberName = string.Empty;
        if (!propertyName.StartsWith(variable, StringComparison.Ordinal)) return false;
        var suffix = propertyName[variable.Length..];
        if (suffix.Length == 0) { memberName = "member00"; return true; }
        if (!suffix.StartsWith("_member", StringComparison.Ordinal)) return false;
        memberName = suffix[1..];
        return memberName.Length > 0;
    }

    private static bool TryReadSingleDate(JsonElement daily, DateOnly targetDate, out string? error)
    {
        error = null;
        if (!daily.TryGetProperty("time", out var time) || time.ValueKind != JsonValueKind.Array ||
            time.GetArrayLength() == 0)
        {
            error = "the payload has no daily time series";
            return false;
        }

        var first = time[0];
        if (first.ValueKind != JsonValueKind.String ||
            !DateOnly.TryParseExact(first.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var reported))
        {
            error = "the first daily date could not be read";
            return false;
        }

        if (reported != targetDate)
        {
            error = $"the payload reports {reported:yyyy-MM-dd} instead of the target date {targetDate:yyyy-MM-dd}";
            return false;
        }

        return true;
    }

    private static bool TryReadSingleNumber(JsonElement daily, string name, out decimal value)
    {
        value = 0m;
        if (!daily.TryGetProperty(name, out var series) || series.ValueKind != JsonValueKind.Array ||
            series.GetArrayLength() == 0) return false;
        var first = series[0];
        return first.ValueKind == JsonValueKind.Number && first.TryGetDecimal(out value);
    }

    private static decimal? ReadFirstOptionalNumber(JsonElement series)
    {
        if (series.ValueKind != JsonValueKind.Array || series.GetArrayLength() == 0) return null;
        var first = series[0];
        return first.ValueKind == JsonValueKind.Number && first.TryGetDecimal(out var value) ? value : null;
    }

    private static bool TryReadDecimal(JsonElement element, string name, out decimal value)
    {
        value = 0m;
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
               property.TryGetDecimal(out value);
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim() is { Length: > 0 } text ? text : null
            : null;

    private static string Number(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Absolute(HttpClient client, string relativeUrl) =>
        client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();

    private static async Task<(string? Json, string? Error)> ReadAsync(HttpClient client, string label, string relativeUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return (null, $"Temperature {label} returned retryable HTTP {(int)response.StatusCode}.");
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return (null, $"Temperature {label} returned HTTP {(int)response.StatusCode}.");
            return (body, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, $"Temperature {label} request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return (null, $"Temperature {label} request failed: {exception.Message}");
        }
    }
}

/// <summary>
/// Deterministic earthquake catalogue for development and tests. Valid only when the configured mode and the stored
/// occurrence provider are both <c>mock</c>, so it can never be mistaken for real evidence.
/// </summary>
public sealed class MockNaturalEarthquakeProvider(TimeProvider clock) : INaturalEarthquakeProvider
{
    /// <summary>One inland point per supported country, so the real boundary locator classifies the mock quakes.</summary>
    private static readonly (string Country, decimal Latitude, decimal Longitude)[] Epicentres =
    [
        ("JP", 35.6895m, 139.6917m), ("ID", -6.2088m, 106.8456m), ("CL", -33.4489m, -70.6693m),
        ("MX", 19.4326m, -99.1332m), ("TR", 39.9334m, 32.8597m), ("PH", 14.5995m, 120.9842m),
        ("US", 37.7749m, -122.4194m), ("PE", -12.0464m, -77.0428m), ("CN", 30.5728m, 104.0668m),
        ("IR", 35.6892m, 51.3890m), ("GR", 37.9838m, 23.7275m), ("IT", 41.9028m, 12.4964m),
        ("NZ", -41.2865m, 174.7762m), ("EC", -0.1807m, -78.4678m), ("IN", 28.6139m, 77.2090m),
        ("NP", 27.7172m, 85.3240m)
    ];

    public string Name => "mock";

    public Task<NaturalEarthquakeFetchResult> FetchWindowAsync(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
        decimal minimumMagnitude, CancellationToken cancellationToken = default) =>
        Task.FromResult(Build(startInclusive, endExclusive, minimumMagnitude));

    public Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(DateTimeOffset startInclusive,
        DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default) =>
        Task.FromResult(Build(startInclusive, endExclusive, minimumMagnitude));

    private NaturalEarthquakeFetchResult Build(DateTimeOffset startInclusive, DateTimeOffset endExclusive, decimal minimumMagnitude)
    {
        if (startInclusive >= endExclusive)
            return NaturalEarthquakeFetchResult.Retryable("Mock earthquake window start must precede its end.");
        var now = clock.GetUtcNow().ToUniversalTime();
        var readings = new List<NaturalEarthquakeReading>();
        for (var day = startInclusive.ToUniversalTime().Date; day < endExclusive.ToUniversalTime().Date.AddDays(1); day = day.AddDays(1))
        {
            var date = DateOnly.FromDateTime(day);
            foreach (var (country, latitude, longitude) in Epicentres)
            {
                var seed = Hash($"natural-earthquake:{country}:{date:yyyy-MM-dd}");
                var count = seed[0] % 3;
                for (var index = 0; index < count; index++)
                {
                    var occurredAt = new DateTimeOffset(day, TimeSpan.Zero)
                        .AddHours(seed[1 + index] % 24).AddMinutes(seed[4 + index] % 60);
                    // A live catalogue cannot contain a future quake, and neither may the mock.
                    if (occurredAt < startInclusive || occurredAt >= endExclusive || occurredAt > now) continue;
                    var magnitude = 3.0m + (seed[7 + index] % 45) / 10m;
                    if (magnitude < minimumMagnitude) continue;
                    readings.Add(new NaturalEarthquakeReading(
                        $"mock{country.ToLowerInvariant()}{date:yyyyMMdd}{index.ToString(CultureInfo.InvariantCulture)}",
                        occurredAt, magnitude, latitude, longitude, 10m, $"mock {country}", occurredAt));
                }
            }
        }

        return NaturalEarthquakeFetchResult.Available(
            readings.OrderBy(reading => reading.OccurredAt).ThenBy(reading => reading.ExternalId, StringComparer.Ordinal).ToArray(),
            $"mock://earthquakes/{startInclusive:yyyyMMddTHHmmss}-{endExclusive:yyyyMMddTHHmmss}",
            $"mock://earthquakes/{startInclusive:yyyyMMddTHHmmss}-{endExclusive:yyyyMMddTHHmmss}#verification");
    }

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}

/// <summary>Deterministic temperature provider for development and tests.</summary>
public sealed class MockNaturalWeatherProvider : INaturalWeatherProvider
{
    private const int MockEnsembleMembers = 20;

    public string Name => "mock";

    public Task<NaturalTemperatureFetchResult> FetchForecastAsync(NaturalWeatherLocation location, DateOnly targetDate,
        CancellationToken cancellationToken = default)
    {
        var (maximum, minimum) = Forecast(location, targetDate);
        return Task.FromResult(NaturalTemperatureFetchResult.Available(
            new NaturalTemperatureForecast(targetDate, maximum, minimum, location.Latitude, location.Longitude, location.Elevation),
            $"mock://weather/forecast/{targetDate:yyyy-MM-dd}"));
    }

    public Task<NaturalEnsembleFetchResult> FetchEnsembleAsync(NaturalWeatherLocation location, DateOnly targetDate,
        string ensembleModel, CancellationToken cancellationToken = default)
    {
        var (maximum, minimum) = Forecast(location, targetDate);
        var seed = Hash($"weather-ensemble:{location.Latitude}:{location.Longitude}:{targetDate:yyyy-MM-dd}");
        var members = Enumerable.Range(0, MockEnsembleMembers)
            .Select(index =>
            {
                var spread = (seed[index % seed.Length] % 41 - 20) / 10m;
                return new NaturalEnsembleMember(
                    $"member{index.ToString("00", CultureInfo.InvariantCulture)}", maximum + spread, minimum + spread);
            })
            .ToArray();
        return Task.FromResult(NaturalEnsembleFetchResult.Available(members,
            $"mock://weather/ensemble/{ensembleModel}/{targetDate:yyyy-MM-dd}"));
    }

    public Task<NaturalTemperatureFetchResult> FetchSettlementAsync(NaturalWeatherLocation location, DateOnly targetDate,
        CancellationToken cancellationToken = default)
    {
        var (maximum, minimum) = Forecast(location, targetDate);
        // A deterministic offset around the forecast so both Yes and No occur across days.
        var seed = Hash($"weather-settlement:{location.Latitude}:{location.Longitude}:{targetDate:yyyy-MM-dd}");
        var drift = (seed[0] % 31 - 15) / 10m;
        return Task.FromResult(NaturalTemperatureFetchResult.Available(
            new NaturalTemperatureForecast(targetDate, maximum + drift, minimum + drift, location.Latitude,
                location.Longitude, location.Elevation),
            $"mock://weather/settlement/{targetDate:yyyy-MM-dd}",
            $"mock://weather/settlement/{targetDate:yyyy-MM-dd}#verification"));
    }

    private static (decimal Maximum, decimal Minimum) Forecast(NaturalWeatherLocation location, DateOnly targetDate)
    {
        var seed = Hash($"weather-forecast:{location.Latitude}:{location.Longitude}:{targetDate:yyyy-MM-dd}");
        var maximum = 5m + seed[0] % 300 / 10m;
        var minimum = maximum - (2m + seed[1] % 80 / 10m);
        return (maximum, minimum);
    }

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
