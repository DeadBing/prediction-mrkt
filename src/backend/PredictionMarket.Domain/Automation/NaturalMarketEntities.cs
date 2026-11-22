using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>Shared field limits for the natural-market automation tables.</summary>
public static class NaturalMarketLimits
{
    public const int MaximumProviderLength = 40;
    public const int MaximumCountryCodeLength = 2;
    public const int MaximumCityCodeLength = 32;
    public const int MaximumNameLength = 120;
    public const int MaximumTimeZoneLength = 60;
    public const int MaximumExternalIdLength = 64;
    public const int MaximumPlaceLength = 200;
    public const int MaximumGeoVersionLength = 40;
    public const int MaximumErrorLength = 2_000;
    public const int MaximumNoteLength = 300;
    public const int MaximumEvidenceLength = 40_000;
    public const int MaximumSeriesLength = 4_000;
    public const int MaximumUrlLength = 2_048;

    /// <summary>Coldest and hottest readings the platform accepts as a usable temperature, in degrees Celsius.</summary>
    public const decimal MinimumTemperatureCelsius = -95m;
    public const decimal MaximumTemperatureCelsius = 65m;

    internal static string Text(string? value, int maximumLength, string error)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > maximumLength) throw new DomainException(error);
        return text;
    }

    internal static string? Optional(string? value, int maximumLength, string error)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > maximumLength) throw new DomainException(error);
        return text;
    }

    internal static string Trim(string value, int maximumLength)
    {
        var text = value.Trim();
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }

    internal static string NormalizeProvider(string? value) =>
        Text(value, MaximumProviderLength, "Natural-market provider is invalid.").ToLowerInvariant();

    internal static string NormalizeCountryCode(string? value)
    {
        var code = Text(value, MaximumCountryCodeLength, "Country code must be a two-letter ISO 3166-1 alpha-2 code.")
            .ToUpperInvariant();
        if (code.Length != MaximumCountryCodeLength || code.Any(character => !char.IsAsciiLetterUpper(character)))
            throw new DomainException("Country code must be a two-letter ISO 3166-1 alpha-2 code.");
        return code;
    }

    internal static string NormalizeCityCode(string? value)
    {
        var code = Text(value, MaximumCityCodeLength, "City code is invalid.").ToLowerInvariant();
        if (code.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new DomainException("City code may only contain lowercase letters, digits and hyphens.");
        return code;
    }

    internal static DateTimeOffset RequireUtc(DateTimeOffset value, string error)
    {
        if (value.Offset != TimeSpan.Zero) throw new DomainException(error);
        return value;
    }

    internal static int RequireProbabilityBps(int value, string error)
    {
        if (value is <= 0 or >= MarketConstants.ProbabilityBasisPoints) throw new DomainException(error);
        return value;
    }

    internal static decimal RequireTemperature(decimal value, string error)
    {
        if (value < MinimumTemperatureCelsius || value > MaximumTemperatureCelsius) throw new DomainException(error);
        return value;
    }
}

/// <summary>
/// One country the earthquake automation may open markets for. Stored rather than hard-coded so the list can grow
/// without a deployment, and so deactivating a country is an auditable row change.
/// </summary>
public sealed class NaturalEarthquakeCountry
{
    private NaturalEarthquakeCountry() { }

    private NaturalEarthquakeCountry(string code, string nameEn, string nameRu, string locativePhraseRu, bool isActive,
        int sortOrder, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Code = NaturalMarketLimits.NormalizeCountryCode(code);
        NameEn = NaturalMarketLimits.Text(nameEn, NaturalMarketLimits.MaximumNameLength, "Country name is invalid.");
        NameRu = NaturalMarketLimits.Text(nameRu, NaturalMarketLimits.MaximumNameLength, "Country name is invalid.");
        LocativePhraseRu = NaturalMarketLimits.Text(locativePhraseRu, NaturalMarketLimits.MaximumNameLength,
            "Country locative phrase is invalid.");
        IsActive = isActive;
        SortOrder = sortOrder;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string NameEn { get; private set; } = string.Empty;
    public string NameRu { get; private set; } = string.Empty;

    /// <summary>
    /// The complete Russian «в …»/«на …» phrase, such as <c>в Японии</c> or <c>на Филиппинах</c>. Russian needs a
    /// case form and sometimes a different preposition, and neither can be derived from the nominative name, so the
    /// phrase is stored rather than assembled.
    /// </summary>
    public string LocativePhraseRu { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public int SortOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static NaturalEarthquakeCountry Create(string code, string nameEn, string nameRu, string locativePhraseRu,
        bool isActive, int sortOrder, DateTimeOffset now) =>
        new(code, nameEn, nameRu, locativePhraseRu, isActive, sortOrder, now);

    /// <summary>
    /// Activation only decides whether the next month opens markets. Occurrences that already exist keep running to
    /// settlement, because deactivating a country must never strand participant exposure.
    /// </summary>
    public void SetActive(bool isActive, DateTimeOffset now)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        UpdatedAt = now;
    }
}

/// <summary>
/// One city the weather automation may open markets for. Coordinates, elevation and time zone are resolved once from
/// the geocoding source and then frozen: creation and settlement must read the identical grid cell, so re-geocoding
/// before a market would be a silent change of the traded question.
/// </summary>
public sealed class NaturalWeatherCity
{
    private NaturalWeatherCity() { }

    private NaturalWeatherCity(string code, string cityNameEn, string cityNameRu, string locativePhraseRu,
        string countryNameEn, string countryNameRu,
        string countryCode, long? openMeteoLocationId, decimal latitude, decimal longitude, decimal elevation,
        string timeZoneId, bool isActive, int sortOrder, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Code = NaturalMarketLimits.NormalizeCityCode(code);
        CityNameEn = NaturalMarketLimits.Text(cityNameEn, NaturalMarketLimits.MaximumNameLength, "City name is invalid.");
        CityNameRu = NaturalMarketLimits.Text(cityNameRu, NaturalMarketLimits.MaximumNameLength, "City name is invalid.");
        LocativePhraseRu = NaturalMarketLimits.Text(locativePhraseRu, NaturalMarketLimits.MaximumNameLength,
            "City locative phrase is invalid.");
        CountryNameEn = NaturalMarketLimits.Text(countryNameEn, NaturalMarketLimits.MaximumNameLength, "Country name is invalid.");
        CountryNameRu = NaturalMarketLimits.Text(countryNameRu, NaturalMarketLimits.MaximumNameLength, "Country name is invalid.");
        CountryCode = NaturalMarketLimits.NormalizeCountryCode(countryCode);
        if (openMeteoLocationId is <= 0) throw new DomainException("Geocoding location id must be positive.");
        OpenMeteoLocationId = openMeteoLocationId;
        if (latitude is < -90m or > 90m) throw new DomainException("Latitude must be between -90 and 90 degrees.");
        if (longitude is < -180m or > 180m) throw new DomainException("Longitude must be between -180 and 180 degrees.");
        if (elevation is < -500m or > 9_000m) throw new DomainException("Elevation must be between -500 and 9000 metres.");
        Latitude = latitude;
        Longitude = longitude;
        Elevation = elevation;
        TimeZoneId = NaturalMarketLimits.Text(timeZoneId, NaturalMarketLimits.MaximumTimeZoneLength, "Time zone is invalid.");
        IsActive = isActive;
        SortOrder = sortOrder;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string CityNameEn { get; private set; } = string.Empty;
    public string CityNameRu { get; private set; } = string.Empty;

    /// <summary>The complete Russian «в …» phrase, such as <c>в Токио</c> or <c>в Вашингтоне</c>.</summary>
    public string LocativePhraseRu { get; private set; } = string.Empty;
    public string CountryNameEn { get; private set; } = string.Empty;
    public string CountryNameRu { get; private set; } = string.Empty;
    public string CountryCode { get; private set; } = string.Empty;
    public long? OpenMeteoLocationId { get; private set; }
    public decimal Latitude { get; private set; }
    public decimal Longitude { get; private set; }
    public decimal Elevation { get; private set; }
    public string TimeZoneId { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public int SortOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static NaturalWeatherCity Create(string code, string cityNameEn, string cityNameRu, string locativePhraseRu,
        string countryNameEn, string countryNameRu, string countryCode, long? openMeteoLocationId, decimal latitude,
        decimal longitude, decimal elevation, string timeZoneId, bool isActive, int sortOrder, DateTimeOffset now) =>
        new(code, cityNameEn, cityNameRu, locativePhraseRu, countryNameEn, countryNameRu, countryCode,
            openMeteoLocationId, latitude, longitude, elevation, timeZoneId, isActive, sortOrder, now);

    /// <summary>
    /// Activation only decides whether the next local day opens markets. Occurrences that already exist keep running
    /// to settlement.
    /// </summary>
    public void SetActive(bool isActive, DateTimeOffset now)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        UpdatedAt = now;
    }
}

/// <summary>
/// One provider earthquake, already assigned to a country by the epicentre coordinates. The provider event id is the
/// deduplication key, so re-reading an overlapping window can never count the same quake twice.
/// </summary>
public sealed class NaturalEarthquakeObservation
{
    private NaturalEarthquakeObservation() { }

    private NaturalEarthquakeObservation(string provider, string externalId, string countryCode, DateTimeOffset occurredAt,
        decimal magnitude, decimal latitude, decimal longitude, decimal? depthKm, string? place,
        DateTimeOffset? sourceUpdatedAt, string geoVersion, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Provider = NaturalMarketLimits.NormalizeProvider(provider);
        ExternalId = NormalizeExternalId(externalId);
        CountryCode = NaturalMarketLimits.NormalizeCountryCode(countryCode);
        OccurredAt = NaturalMarketLimits.RequireUtc(occurredAt, "Earthquake time must be stored in UTC.");
        Magnitude = RequireMagnitude(magnitude);
        Latitude = RequireLatitude(latitude);
        Longitude = RequireLongitude(longitude);
        DepthKm = depthKm;
        Place = TruncatePlace(place);
        SourceUpdatedAt = sourceUpdatedAt?.ToUniversalTime();
        GeoVersion = NaturalMarketLimits.Text(geoVersion, NaturalMarketLimits.MaximumGeoVersionLength, "Geography version is invalid.");
        FirstSeenAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string ExternalId { get; private set; } = string.Empty;
    public string CountryCode { get; private set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; private set; }
    public decimal Magnitude { get; private set; }
    public decimal Latitude { get; private set; }
    public decimal Longitude { get; private set; }
    public decimal? DepthKm { get; private set; }
    public string? Place { get; private set; }
    public DateTimeOffset? SourceUpdatedAt { get; private set; }

    /// <summary>The country-boundary dataset that assigned this quake. A different version is a different question.</summary>
    public string GeoVersion { get; private set; } = string.Empty;
    public DateTimeOffset FirstSeenAt { get; private set; }
    public DateTimeOffset? WithdrawnAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static NaturalEarthquakeObservation Create(string provider, string externalId, string countryCode,
        DateTimeOffset occurredAt, decimal magnitude, decimal latitude, decimal longitude, decimal? depthKm, string? place,
        DateTimeOffset? sourceUpdatedAt, string geoVersion, DateTimeOffset now) =>
        new(provider, externalId, countryCode, occurredAt, magnitude, latitude, longitude, depthKm, place,
            sourceUpdatedAt, geoVersion, now);

    /// <summary>
    /// Applies a provider revision. Seismic networks routinely revise magnitude, location and origin time for days
    /// after an event, so the newest reading wins and the change is visible through <see cref="UpdatedAt"/>.
    /// </summary>
    public void ApplyRevision(string countryCode, DateTimeOffset occurredAt, decimal magnitude, decimal latitude,
        decimal longitude, decimal? depthKm, string? place, DateTimeOffset? sourceUpdatedAt, string geoVersion,
        DateTimeOffset now)
    {
        if (sourceUpdatedAt < SourceUpdatedAt) return;
        var normalizedCountry = NaturalMarketLimits.NormalizeCountryCode(countryCode);
        var normalizedVersion = NaturalMarketLimits.Text(geoVersion, NaturalMarketLimits.MaximumGeoVersionLength, "Geography version is invalid.");
        RequireMagnitude(magnitude);
        RequireLatitude(latitude);
        RequireLongitude(longitude);
        OccurredAt = NaturalMarketLimits.RequireUtc(occurredAt, "Earthquake time must be stored in UTC.");
        CountryCode = normalizedCountry;
        Magnitude = magnitude;
        Latitude = latitude;
        Longitude = longitude;
        DepthKm = depthKm;
        Place = TruncatePlace(place);
        SourceUpdatedAt = sourceUpdatedAt?.ToUniversalTime();
        GeoVersion = normalizedVersion;
        WithdrawnAt = null;
        UpdatedAt = now;
    }

    public void Withdraw(DateTimeOffset now)
    {
        if (WithdrawnAt.HasValue) return;
        WithdrawnAt = now;
        UpdatedAt = now;
    }

    private static string NormalizeExternalId(string value)
    {
        var externalId = NaturalMarketLimits.Text(value, NaturalMarketLimits.MaximumExternalIdLength,
            "Earthquake event id is invalid.");
        if (externalId.Any(character => !char.IsLetterOrDigit(character) && character is not ('-' or '_' or '.' or ':')))
            throw new DomainException("Earthquake event id contains unsupported characters.");
        return externalId;
    }

    private static decimal RequireMagnitude(decimal value) =>
        value is >= -2m and <= 12m ? value : throw new DomainException("Earthquake magnitude is out of range.");

    private static decimal RequireLatitude(decimal value) =>
        value is >= -90m and <= 90m ? value : throw new DomainException("Latitude must be between -90 and 90 degrees.");

    private static decimal RequireLongitude(decimal value) =>
        value is >= -180m and <= 180m ? value : throw new DomainException("Longitude must be between -180 and 180 degrees.");

    /// <summary>
    /// Place is display and audit only. A long USGS string must never drop a deciding magnitude or count.
    /// </summary>
    private static string? TruncatePlace(string? place)
    {
        var text = NaturalMarketLimits.Trim(place ?? string.Empty, NaturalMarketLimits.MaximumPlaceLength);
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// <summary>
/// Records that one provider time window has been read into <see cref="NaturalEarthquakeObservation"/>.
/// <para>
/// A window is only <c>Complete</c> once it has been read after the window ended. The current month is re-read every
/// cycle, so it keeps a success timestamp without ever being marked complete.
/// </para>
/// </summary>
public sealed class NaturalEarthquakeIngestion
{
    private NaturalEarthquakeIngestion() { }

    private NaturalEarthquakeIngestion(string provider, DateTimeOffset windowStart, DateTimeOffset windowEnd,
        decimal minimumMagnitude, string geoVersion, DateTimeOffset now)
    {
        if (windowStart >= windowEnd) throw new DomainException("Ingestion window start must precede its end.");
        Id = Guid.NewGuid();
        Provider = NaturalMarketLimits.NormalizeProvider(provider);
        WindowStart = NaturalMarketLimits.RequireUtc(windowStart, "Ingestion window must be stored in UTC.");
        WindowEnd = NaturalMarketLimits.RequireUtc(windowEnd, "Ingestion window must be stored in UTC.");
        if (minimumMagnitude is < -2m or > 12m) throw new DomainException("Ingestion magnitude filter is out of range.");
        MinimumMagnitude = minimumMagnitude;
        GeoVersion = NaturalMarketLimits.Text(geoVersion, NaturalMarketLimits.MaximumGeoVersionLength, "Geography version is invalid.");
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public DateTimeOffset WindowStart { get; private set; }
    public DateTimeOffset WindowEnd { get; private set; }
    public decimal MinimumMagnitude { get; private set; }
    public string GeoVersion { get; private set; } = string.Empty;
    public int EventsStored { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsComplete => CompletedAt.HasValue;

    public static NaturalEarthquakeIngestion Create(string provider, DateTimeOffset windowStart, DateTimeOffset windowEnd,
        decimal minimumMagnitude, string geoVersion, DateTimeOffset now) =>
        new(provider, windowStart, windowEnd, minimumMagnitude, geoVersion, now);

    public void RecordSuccess(int eventsStored, DateTimeOffset now, DateTimeOffset? readStartedAt = null)
    {
        if (eventsStored < 0) throw new DomainException("Stored event count must not be negative.");
        EventsStored = eventsStored;
        Attempts = 0;
        LastAttemptAt = now;
        NextAttemptAt = null;
        LastSuccessAt = now;
        LastError = null;
        // Only a window that has already ended can be final; the open window keeps receiving new quakes.
        if ((readStartedAt ?? now) >= WindowEnd) CompletedAt ??= now;
        UpdatedAt = now;
    }

    public void RecordFailure(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (nextAttemptAt <= now) throw new DomainException("Ingestion retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1);
        LastAttemptAt = now;
        NextAttemptAt = nextAttemptAt;
        LastError = NaturalMarketLimits.Trim(string.IsNullOrWhiteSpace(error) ? "Unknown earthquake ingestion error." : error,
            NaturalMarketLimits.MaximumErrorLength);
        UpdatedAt = now;
    }
}

/// <summary>
/// One country-month earthquake occurrence: the two thresholds, the probabilities they were published with, and the
/// 24-month history they were derived from. Every value here is frozen at creation, because participants trade on it.
/// </summary>
public sealed class NaturalEarthquakeOccurrence
{
    private NaturalEarthquakeOccurrence() { }

    private NaturalEarthquakeOccurrence(string provider, string countryCode, DateTimeOffset periodStart,
        DateTimeOffset periodEnd, int calculatedMagnitude, int calculatedCount, int magnitudeRawProbabilityBps,
        int magnitudeBaseProbabilityBps, int countRawProbabilityBps, int countBaseProbabilityBps,
        NaturalThresholdSource magnitudeSource, NaturalThresholdSource countSource, DateTimeOffset historyStart,
        DateTimeOffset historyEnd, int historyMonths, decimal minimumMagnitude, string geoVersion,
        string monthlyMaximumMagnitudesJson, string monthlyCountsJson, DateTimeOffset now)
    {
        if (periodStart >= periodEnd) throw new DomainException("Earthquake period start must precede its end.");
        if (historyStart >= historyEnd) throw new DomainException("Earthquake history start must precede its end.");
        if (historyEnd > periodStart) throw new DomainException("Earthquake history must end at or before the traded period.");
        if (calculatedMagnitude is < 1 or > 12) throw new DomainException("Calculated magnitude is out of range.");
        if (calculatedCount < 1) throw new DomainException("Calculated count must be positive.");
        if (historyMonths < 1) throw new DomainException("Earthquake history must cover at least one month.");
        Id = Guid.NewGuid();
        Provider = NaturalMarketLimits.NormalizeProvider(provider);
        CountryCode = NaturalMarketLimits.NormalizeCountryCode(countryCode);
        PeriodStart = NaturalMarketLimits.RequireUtc(periodStart, "Earthquake period must be stored in UTC.");
        PeriodEnd = NaturalMarketLimits.RequireUtc(periodEnd, "Earthquake period must be stored in UTC.");
        CalculatedMagnitude = calculatedMagnitude;
        CalculatedCount = calculatedCount;
        MagnitudeRawProbabilityBps = RequireRawProbabilityBps(magnitudeRawProbabilityBps);
        MagnitudeBaseProbabilityBps = NaturalMarketLimits.RequireProbabilityBps(magnitudeBaseProbabilityBps,
            "Magnitude base probability must be between 1 and 9,999 bps.");
        CountRawProbabilityBps = RequireRawProbabilityBps(countRawProbabilityBps);
        CountBaseProbabilityBps = NaturalMarketLimits.RequireProbabilityBps(countBaseProbabilityBps,
            "Count base probability must be between 1 and 9,999 bps.");
        MagnitudeThresholdSource = magnitudeSource;
        CountThresholdSource = countSource;
        HistoryStart = NaturalMarketLimits.RequireUtc(historyStart, "Earthquake history must be stored in UTC.");
        HistoryEnd = NaturalMarketLimits.RequireUtc(historyEnd, "Earthquake history must be stored in UTC.");
        HistoryMonths = historyMonths;
        MinimumMagnitude = minimumMagnitude;
        GeoVersion = NaturalMarketLimits.Text(geoVersion, NaturalMarketLimits.MaximumGeoVersionLength, "Geography version is invalid.");
        MonthlyMaximumMagnitudesJson = NaturalMarketLimits.Text(monthlyMaximumMagnitudesJson,
            NaturalMarketLimits.MaximumSeriesLength, "Monthly magnitude history is invalid.");
        MonthlyCountsJson = NaturalMarketLimits.Text(monthlyCountsJson, NaturalMarketLimits.MaximumSeriesLength,
            "Monthly count history is invalid.");
        Status = NaturalOccurrenceStatus.MarketsCreated;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string CountryCode { get; private set; } = string.Empty;

    /// <summary>Inclusive start of the traded calendar month, in UTC.</summary>
    public DateTimeOffset PeriodStart { get; private set; }

    /// <summary>Exclusive end of the traded calendar month, in UTC.</summary>
    public DateTimeOffset PeriodEnd { get; private set; }
    public int CalculatedMagnitude { get; private set; }
    public int CalculatedCount { get; private set; }
    public int MagnitudeRawProbabilityBps { get; private set; }
    public int MagnitudeBaseProbabilityBps { get; private set; }
    public int CountRawProbabilityBps { get; private set; }
    public int CountBaseProbabilityBps { get; private set; }
    public NaturalThresholdSource MagnitudeThresholdSource { get; private set; }
    public NaturalThresholdSource CountThresholdSource { get; private set; }
    public DateTimeOffset HistoryStart { get; private set; }
    public DateTimeOffset HistoryEnd { get; private set; }
    public int HistoryMonths { get; private set; }
    public decimal MinimumMagnitude { get; private set; }
    public string GeoVersion { get; private set; } = string.Empty;
    public string MonthlyMaximumMagnitudesJson { get; private set; } = string.Empty;
    public string MonthlyCountsJson { get; private set; } = string.Empty;
    public NaturalOccurrenceStatus Status { get; private set; }
    public Guid? PredictionEventId { get; private set; }

    /// <summary>
    /// When the magnitude condition was first satisfied by confirmed provider evidence. It locks in a Yes answer that
    /// can no longer change, but it is not a resolution: the complete period is re-read at the resolution boundary.
    /// </summary>
    public DateTimeOffset? MagnitudeConditionMetAt { get; private set; }
    public string? MagnitudeTriggerEventId { get; private set; }
    public DateTimeOffset? CountConditionMetAt { get; private set; }
    public decimal? ObservedMaximumMagnitude { get; private set; }
    public int? ObservedCount { get; private set; }
    public DateTimeOffset? ObservedAt { get; private set; }
    public bool? MagnitudeResult { get; private set; }
    public bool? CountResult { get; private set; }
    public string? EvidenceJson { get; private set; }
    public string? SourceUrl { get; private set; }
    public string? VerificationSourceUrl { get; private set; }
    public DateTimeOffset? MarketsCreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasMarkets => PredictionEventId.HasValue;

    public static NaturalEarthquakeOccurrence Create(string provider, string countryCode, DateTimeOffset periodStart,
        DateTimeOffset periodEnd, int calculatedMagnitude, int calculatedCount, int magnitudeRawProbabilityBps,
        int magnitudeBaseProbabilityBps, int countRawProbabilityBps, int countBaseProbabilityBps,
        NaturalThresholdSource magnitudeSource, NaturalThresholdSource countSource, DateTimeOffset historyStart,
        DateTimeOffset historyEnd, int historyMonths, decimal minimumMagnitude, string geoVersion,
        string monthlyMaximumMagnitudesJson, string monthlyCountsJson, DateTimeOffset now) =>
        new(provider, countryCode, periodStart, periodEnd, calculatedMagnitude, calculatedCount,
            magnitudeRawProbabilityBps, magnitudeBaseProbabilityBps, countRawProbabilityBps, countBaseProbabilityBps,
            magnitudeSource, countSource, historyStart, historyEnd, historyMonths, minimumMagnitude, geoVersion,
            monthlyMaximumMagnitudesJson, monthlyCountsJson, now);

    public void AttachMarketGroup(Guid predictionEventId, DateTimeOffset now)
    {
        if (HasMarkets) throw new DomainException("The earthquake occurrence already has a market group.");
        PredictionEventId = predictionEventId;
        MarketsCreatedAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// Records that a market's Yes condition became true during the period. Only the first confirmation is kept, so a
    /// later provider revision cannot rewrite when the answer was determined.
    /// </summary>
    public void RecordConditionMet(NaturalEarthquakeMarketKind kind, DateTimeOffset metAt, string? triggerEventId, DateTimeOffset now)
    {
        if (!HasMarkets) throw new DomainException("Only an occurrence with markets can record a met condition.");
        NaturalMarketLimits.RequireUtc(metAt, "Condition time must be stored in UTC.");
        if (metAt < PeriodStart || metAt >= PeriodEnd)
            throw new DomainException("A met condition must fall inside the traded period.");
        if (kind == NaturalEarthquakeMarketKind.MaximumMagnitude)
        {
            if (MagnitudeConditionMetAt.HasValue) return;
            MagnitudeConditionMetAt = metAt;
            MagnitudeTriggerEventId = NaturalMarketLimits.Optional(triggerEventId, NaturalMarketLimits.MaximumExternalIdLength,
                "Trigger event id is too long.");
        }
        else
        {
            if (CountConditionMetAt.HasValue) return;
            CountConditionMetAt = metAt;
        }

        UpdatedAt = now;
    }

    public void MarkAwaitingObservation(DateTimeOffset now)
    {
        if (Status is NaturalOccurrenceStatus.Resolved) return;
        if (Status is NaturalOccurrenceStatus.MarketsCreated) Status = NaturalOccurrenceStatus.AwaitingObservation;
        UpdatedAt = now;
    }

    public void MarkStalled(DateTimeOffset now)
    {
        if (Status is not (NaturalOccurrenceStatus.MarketsCreated or NaturalOccurrenceStatus.AwaitingObservation)) return;
        Status = NaturalOccurrenceStatus.Stalled;
        UpdatedAt = now;
    }

    /// <summary>Stores the confirmed full-period reading the two markets resolve on.</summary>
    public void RecordFinalObservation(decimal observedMaximumMagnitude, int observedCount, string? sourceUrl,
        string? verificationSourceUrl, DateTimeOffset now)
    {
        if (Status is NaturalOccurrenceStatus.Resolved) return;
        if (!HasMarkets) throw new DomainException("Only an occurrence with markets can record an observation.");
        if (observedMaximumMagnitude is < 0m or > 12m) throw new DomainException("Observed maximum magnitude is out of range.");
        if (observedCount < 0) throw new DomainException("Observed count must not be negative.");
        ObservedMaximumMagnitude = observedMaximumMagnitude;
        ObservedCount = observedCount;
        SourceUrl = NaturalMarketLimits.Optional(sourceUrl, NaturalMarketLimits.MaximumUrlLength, "Source URL is too long.");
        VerificationSourceUrl = NaturalMarketLimits.Optional(verificationSourceUrl, NaturalMarketLimits.MaximumUrlLength,
            "Verification URL is too long.");
        ObservedAt = now;
        UpdatedAt = now;
    }

    public void MarkResolved(bool magnitudeResult, bool countResult, string evidenceJson, DateTimeOffset now)
    {
        if (Status == NaturalOccurrenceStatus.Resolved) return;
        if (ObservedMaximumMagnitude is null || ObservedCount is null)
            throw new DomainException("An occurrence cannot resolve without a confirmed full-period observation.");
        if (string.IsNullOrWhiteSpace(evidenceJson))
            throw new DomainException("Earthquake evidence is invalid.");
        MagnitudeResult = magnitudeResult;
        CountResult = countResult;
        EvidenceJson = evidenceJson;
        Status = NaturalOccurrenceStatus.Resolved;
        ResolvedAt ??= now;
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    public void ScheduleRetry(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status == NaturalOccurrenceStatus.Resolved) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1);
        LastAttemptAt = now;
        NextAttemptAt = nextAttemptAt;
        LastError = NaturalMarketLimits.Trim(string.IsNullOrWhiteSpace(error) ? "Unknown earthquake automation error." : error,
            NaturalMarketLimits.MaximumErrorLength);
        UpdatedAt = now;
    }

    public void ClearRetry(DateTimeOffset now)
    {
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    /// <summary>
    /// The raw ratio may legitimately be 0 or 10,000 bps: the clamp is applied afterwards and both values are kept so
    /// the published probability can always be traced back to the history it came from.
    /// </summary>
    private static int RequireRawProbabilityBps(int value) => value is >= 0 and <= MarketConstants.ProbabilityBasisPoints
        ? value
        : throw new DomainException("Raw probability must be between 0 and 10,000 bps.");
}

/// <summary>Links one earthquake occurrence to the market carrying a single question.</summary>
public sealed class NaturalEarthquakeMarket
{
    private NaturalEarthquakeMarket() { }

    private NaturalEarthquakeMarket(Guid occurrenceId, Guid marketId, NaturalEarthquakeMarketKind kind, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        OccurrenceId = occurrenceId;
        MarketId = marketId;
        Kind = kind;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid OccurrenceId { get; private set; }
    public Guid MarketId { get; private set; }
    public NaturalEarthquakeMarketKind Kind { get; private set; }
    public Guid? ResolutionId { get; private set; }
    public bool? Result { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static NaturalEarthquakeMarket Create(Guid occurrenceId, Guid marketId, NaturalEarthquakeMarketKind kind,
        DateTimeOffset now) => new(occurrenceId, marketId, kind, now);

    public void MarkResolved(Guid resolutionId, bool result, DateTimeOffset now)
    {
        if (ResolutionId.HasValue) return;
        ResolutionId = resolutionId;
        Result = result;
        ResolvedAt = now;
    }
}

/// <summary>
/// One city-day temperature occurrence: the two thresholds, the ensemble probabilities they were published with, and
/// the exact provider request parameters, so settlement can read the identical grid cell and calendar day.
/// </summary>
public sealed class NaturalWeatherOccurrence
{
    private NaturalWeatherOccurrence() { }

    private NaturalWeatherOccurrence(string provider, string cityCode, DateOnly targetDate, string timeZoneId,
        DateTimeOffset localDayStart, DateTimeOffset localDayEnd, decimal latitude, decimal longitude, decimal elevation,
        string temperatureUnit, string cellSelection, string ensembleModel, decimal forecastMaximum,
        decimal forecastMinimum, int maximumThreshold, int minimumThreshold, int maximumRawProbabilityBps,
        int maximumBaseProbabilityBps, int minimumRawProbabilityBps, int minimumBaseProbabilityBps,
        NaturalProbabilitySource probabilitySource, NaturalFallbackReason fallbackReason, string? fallbackDetail,
        int ensembleMembers, string? forecastSourceUrl, string? ensembleSourceUrl, DateTimeOffset now)
    {
        if (localDayStart >= localDayEnd) throw new DomainException("Local day start must precede its end.");
        Id = Guid.NewGuid();
        Provider = NaturalMarketLimits.NormalizeProvider(provider);
        CityCode = NaturalMarketLimits.NormalizeCityCode(cityCode);
        TargetDate = targetDate;
        TimeZoneId = NaturalMarketLimits.Text(timeZoneId, NaturalMarketLimits.MaximumTimeZoneLength, "Time zone is invalid.");
        LocalDayStart = NaturalMarketLimits.RequireUtc(localDayStart, "Local day boundaries must be stored in UTC.");
        LocalDayEnd = NaturalMarketLimits.RequireUtc(localDayEnd, "Local day boundaries must be stored in UTC.");
        Latitude = latitude;
        Longitude = longitude;
        Elevation = elevation;
        TemperatureUnit = NaturalMarketLimits.Text(temperatureUnit, 20, "Temperature unit is invalid.").ToLowerInvariant();
        if (TemperatureUnit != "celsius") throw new DomainException("Only celsius temperature markets are supported.");
        CellSelection = NaturalMarketLimits.Text(cellSelection, 20, "Cell selection is invalid.").ToLowerInvariant();
        EnsembleModel = NaturalMarketLimits.Text(ensembleModel, 40, "Ensemble model is invalid.").ToLowerInvariant();
        ForecastMaximumCelsius = NaturalMarketLimits.RequireTemperature(forecastMaximum, "Forecast maximum is out of range.");
        ForecastMinimumCelsius = NaturalMarketLimits.RequireTemperature(forecastMinimum, "Forecast minimum is out of range.");
        if (ForecastMinimumCelsius > ForecastMaximumCelsius)
            throw new DomainException("Forecast minimum must not exceed the forecast maximum.");
        MaximumThresholdCelsius = RequireThreshold(maximumThreshold);
        MinimumThresholdCelsius = RequireThreshold(minimumThreshold);
        MaximumRawProbabilityBps = RequireRawProbabilityBps(maximumRawProbabilityBps);
        MaximumBaseProbabilityBps = NaturalMarketLimits.RequireProbabilityBps(maximumBaseProbabilityBps,
            "Maximum-temperature base probability must be between 1 and 9,999 bps.");
        MinimumRawProbabilityBps = RequireRawProbabilityBps(minimumRawProbabilityBps);
        MinimumBaseProbabilityBps = NaturalMarketLimits.RequireProbabilityBps(minimumBaseProbabilityBps,
            "Minimum-temperature base probability must be between 1 and 9,999 bps.");
        ProbabilitySource = probabilitySource;
        if (probabilitySource == NaturalProbabilitySource.Fallback == (fallbackReason == NaturalFallbackReason.None))
            throw new DomainException("A fallback probability requires a recorded reason, and only a fallback may carry one.");
        FallbackReason = fallbackReason;
        FallbackDetail = NaturalMarketLimits.Optional(fallbackDetail, NaturalMarketLimits.MaximumNoteLength,
            "Fallback detail is too long.");
        if (ensembleMembers < 0) throw new DomainException("Ensemble member count must not be negative.");
        EnsembleMembers = ensembleMembers;
        ForecastSourceUrl = NaturalMarketLimits.Optional(forecastSourceUrl, NaturalMarketLimits.MaximumUrlLength,
            "Forecast URL is too long.");
        EnsembleSourceUrl = NaturalMarketLimits.Optional(ensembleSourceUrl, NaturalMarketLimits.MaximumUrlLength,
            "Ensemble URL is too long.");
        Status = NaturalOccurrenceStatus.MarketsCreated;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string CityCode { get; private set; } = string.Empty;
    public DateOnly TargetDate { get; private set; }
    public string TimeZoneId { get; private set; } = string.Empty;

    /// <summary>Inclusive start of the local target day, expressed in UTC.</summary>
    public DateTimeOffset LocalDayStart { get; private set; }

    /// <summary>Exclusive end of the local target day, expressed in UTC.</summary>
    public DateTimeOffset LocalDayEnd { get; private set; }
    public decimal Latitude { get; private set; }
    public decimal Longitude { get; private set; }
    public decimal Elevation { get; private set; }
    public string TemperatureUnit { get; private set; } = string.Empty;
    public string CellSelection { get; private set; } = string.Empty;
    public string EnsembleModel { get; private set; } = string.Empty;
    public decimal ForecastMaximumCelsius { get; private set; }
    public decimal ForecastMinimumCelsius { get; private set; }
    public int MaximumThresholdCelsius { get; private set; }
    public int MinimumThresholdCelsius { get; private set; }
    public int MaximumRawProbabilityBps { get; private set; }
    public int MaximumBaseProbabilityBps { get; private set; }
    public int MinimumRawProbabilityBps { get; private set; }
    public int MinimumBaseProbabilityBps { get; private set; }
    public NaturalProbabilitySource ProbabilitySource { get; private set; }
    public NaturalFallbackReason FallbackReason { get; private set; }

    /// <summary>The provider diagnostic behind <see cref="FallbackReason"/>. Never localised, never a contract value.</summary>
    public string? FallbackDetail { get; private set; }
    public int EnsembleMembers { get; private set; }
    public string? ForecastSourceUrl { get; private set; }
    public string? EnsembleSourceUrl { get; private set; }
    public string? SettlementSourceUrl { get; private set; }
    public string? VerificationSourceUrl { get; private set; }
    public NaturalOccurrenceStatus Status { get; private set; }
    public Guid? PredictionEventId { get; private set; }

    /// <summary>The unrounded provider readings settlement compares against the thresholds.</summary>
    public decimal? ActualMaximumCelsius { get; private set; }
    public decimal? ActualMinimumCelsius { get; private set; }
    public DateTimeOffset? ActualObservedAt { get; private set; }
    public bool? MaximumResult { get; private set; }
    public bool? MinimumResult { get; private set; }
    public string? EvidenceJson { get; private set; }
    public DateTimeOffset? MarketsCreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasMarkets => PredictionEventId.HasValue;

    public static NaturalWeatherOccurrence Create(string provider, string cityCode, DateOnly targetDate, string timeZoneId,
        DateTimeOffset localDayStart, DateTimeOffset localDayEnd, decimal latitude, decimal longitude, decimal elevation,
        string temperatureUnit, string cellSelection, string ensembleModel, decimal forecastMaximum,
        decimal forecastMinimum, int maximumThreshold, int minimumThreshold, int maximumRawProbabilityBps,
        int maximumBaseProbabilityBps, int minimumRawProbabilityBps, int minimumBaseProbabilityBps,
        NaturalProbabilitySource probabilitySource, NaturalFallbackReason fallbackReason, string? fallbackDetail,
        int ensembleMembers, string? forecastSourceUrl, string? ensembleSourceUrl, DateTimeOffset now) =>
        new(provider, cityCode, targetDate, timeZoneId, localDayStart, localDayEnd, latitude, longitude, elevation,
            temperatureUnit, cellSelection, ensembleModel, forecastMaximum, forecastMinimum, maximumThreshold,
            minimumThreshold, maximumRawProbabilityBps, maximumBaseProbabilityBps, minimumRawProbabilityBps,
            minimumBaseProbabilityBps, probabilitySource, fallbackReason, fallbackDetail, ensembleMembers,
            forecastSourceUrl, ensembleSourceUrl, now);

    public void AttachMarketGroup(Guid predictionEventId, DateTimeOffset now)
    {
        if (HasMarkets) throw new DomainException("The weather occurrence already has a market group.");
        PredictionEventId = predictionEventId;
        MarketsCreatedAt = now;
        UpdatedAt = now;
    }

    public void MarkAwaitingObservation(DateTimeOffset now)
    {
        if (Status is NaturalOccurrenceStatus.Resolved) return;
        if (Status is NaturalOccurrenceStatus.MarketsCreated) Status = NaturalOccurrenceStatus.AwaitingObservation;
        UpdatedAt = now;
    }

    public void MarkStalled(DateTimeOffset now)
    {
        if (Status is not (NaturalOccurrenceStatus.MarketsCreated or NaturalOccurrenceStatus.AwaitingObservation)) return;
        Status = NaturalOccurrenceStatus.Stalled;
        UpdatedAt = now;
    }

    /// <summary>
    /// Stores the confirmed settlement reading. The value is never rounded: rounding belongs to threshold creation
    /// only, and rounding it here would flip 33.9 against a 34 threshold into a win.
    /// </summary>
    public void RecordActual(decimal actualMaximum, decimal actualMinimum, string? settlementSourceUrl,
        string? verificationSourceUrl, DateTimeOffset now)
    {
        if (Status is NaturalOccurrenceStatus.Resolved) return;
        if (!HasMarkets) throw new DomainException("Only an occurrence with markets can record an actual reading.");
        ActualMaximumCelsius = NaturalMarketLimits.RequireTemperature(actualMaximum, "Actual maximum is out of range.");
        ActualMinimumCelsius = NaturalMarketLimits.RequireTemperature(actualMinimum, "Actual minimum is out of range.");
        if (ActualMinimumCelsius > ActualMaximumCelsius)
            throw new DomainException("Actual minimum must not exceed the actual maximum.");
        SettlementSourceUrl = NaturalMarketLimits.Optional(settlementSourceUrl, NaturalMarketLimits.MaximumUrlLength,
            "Settlement URL is too long.");
        VerificationSourceUrl = NaturalMarketLimits.Optional(verificationSourceUrl, NaturalMarketLimits.MaximumUrlLength,
            "Verification URL is too long.");
        ActualObservedAt ??= now;
        UpdatedAt = now;
    }

    public void MarkResolved(bool maximumResult, bool minimumResult, string evidenceJson, DateTimeOffset now)
    {
        if (Status == NaturalOccurrenceStatus.Resolved) return;
        if (ActualMaximumCelsius is null || ActualMinimumCelsius is null)
            throw new DomainException("An occurrence cannot resolve without a confirmed actual reading.");
        if (string.IsNullOrWhiteSpace(evidenceJson) || evidenceJson.Length > NaturalMarketLimits.MaximumEvidenceLength)
            throw new DomainException("Weather evidence is invalid.");
        MaximumResult = maximumResult;
        MinimumResult = minimumResult;
        EvidenceJson = evidenceJson;
        Status = NaturalOccurrenceStatus.Resolved;
        ResolvedAt ??= now;
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    public void ScheduleRetry(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status == NaturalOccurrenceStatus.Resolved) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1);
        LastAttemptAt = now;
        NextAttemptAt = nextAttemptAt;
        LastError = NaturalMarketLimits.Trim(string.IsNullOrWhiteSpace(error) ? "Unknown weather automation error." : error,
            NaturalMarketLimits.MaximumErrorLength);
        UpdatedAt = now;
    }

    public void ClearRetry(DateTimeOffset now)
    {
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    private static int RequireThreshold(int value) => value is >= -95 and <= 65
        ? value
        : throw new DomainException("Temperature threshold is out of range.");

    private static int RequireRawProbabilityBps(int value) => value is >= 0 and <= MarketConstants.ProbabilityBasisPoints
        ? value
        : throw new DomainException("Raw probability must be between 0 and 10,000 bps.");
}

/// <summary>Links one weather occurrence to the market carrying a single question.</summary>
public sealed class NaturalWeatherMarket
{
    private NaturalWeatherMarket() { }

    private NaturalWeatherMarket(Guid occurrenceId, Guid marketId, NaturalWeatherMarketKind kind, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        OccurrenceId = occurrenceId;
        MarketId = marketId;
        Kind = kind;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid OccurrenceId { get; private set; }
    public Guid MarketId { get; private set; }
    public NaturalWeatherMarketKind Kind { get; private set; }
    public Guid? ResolutionId { get; private set; }
    public bool? Result { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static NaturalWeatherMarket Create(Guid occurrenceId, Guid marketId, NaturalWeatherMarketKind kind,
        DateTimeOffset now) => new(occurrenceId, marketId, kind, now);

    public void MarkResolved(Guid resolutionId, bool result, DateTimeOffset now)
    {
        if (ResolutionId.HasValue) return;
        ResolutionId = resolutionId;
        Result = result;
        ResolvedAt = now;
    }
}
