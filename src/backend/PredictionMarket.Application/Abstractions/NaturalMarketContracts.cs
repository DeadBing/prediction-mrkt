using PredictionMarket.Application.Automation;

namespace PredictionMarket.Application.Abstractions;

/// <summary>One provider earthquake as read from the catalogue, with the origin time already in UTC.</summary>
public sealed record NaturalEarthquakeReading(
    string ExternalId,
    DateTimeOffset OccurredAt,
    decimal Magnitude,
    decimal Latitude,
    decimal Longitude,
    decimal? DepthKm,
    string? Place,
    DateTimeOffset? SourceUpdatedAt);

/// <summary>
/// Provider result for one earthquake window. A failure never carries readings, so a caller cannot mistake an
/// unavailable window for an empty one and count zero quakes against a market.
/// </summary>
public sealed record NaturalEarthquakeFetchResult(
    IReadOnlyList<NaturalEarthquakeReading>? Readings,
    string? SourceUrl,
    string? VerificationSourceUrl,
    string? RetryableError,
    /// <summary>Rows the provider returned that could not be read. They never influence a market and are reported.</summary>
    int UnreadableRows = 0)
{
    public bool IsAvailable => Readings is not null;

    public static NaturalEarthquakeFetchResult Available(IReadOnlyList<NaturalEarthquakeReading> readings, string? sourceUrl,
        string? verificationSourceUrl = null, int unreadableRows = 0) =>
        new(readings, sourceUrl, verificationSourceUrl, null, unreadableRows);

    public static NaturalEarthquakeFetchResult Retryable(string error) =>
        new(null, null, null, string.IsNullOrWhiteSpace(error) ? "Earthquake catalogue is unavailable." : error.Trim());
}

public interface INaturalEarthquakeProvider
{
    string Name { get; }

    /// <summary>
    /// Reads one half-open window <c>[startInclusive, endExclusive)</c>. Used for history ingestion, where a single
    /// confirmation is enough because a threshold is published before anything can be traded on it.
    /// </summary>
    Task<NaturalEarthquakeFetchResult> FetchWindowAsync(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
        decimal minimumMagnitude, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one window twice and returns only the events both confirmations report identically. Used before any
    /// resolution, so a catalogue revision observed mid-flight cannot decide a payout.
    /// </summary>
    Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
        decimal minimumMagnitude, CancellationToken cancellationToken = default);
}

/// <summary>Assigns an epicentre to a country using stored boundaries. Never performs network I/O.</summary>
public interface INaturalCountryLocator
{
    /// <summary>The boundary dataset identity. It is stored with every classified quake and every published market.</summary>
    string GeoVersion { get; }

    /// <summary>The ISO 3166-1 alpha-2 code containing the point, or null when it is outside every known boundary.</summary>
    string? Locate(decimal latitude, decimal longitude);

    /// <summary>Whether the dataset can classify points for a country at all.</summary>
    bool Supports(string countryCode);
}

/// <summary>The deterministic daily forecast a threshold is derived from.</summary>
public sealed record NaturalTemperatureForecast(
    DateOnly TargetDate,
    decimal MaximumCelsius,
    decimal MinimumCelsius,
    decimal ResolvedLatitude,
    decimal ResolvedLongitude,
    decimal ResolvedElevation);

public sealed record NaturalTemperatureFetchResult(
    NaturalTemperatureForecast? Forecast,
    string? SourceUrl,
    string? VerificationSourceUrl,
    string? RetryableError)
{
    public bool IsAvailable => Forecast is not null;

    public static NaturalTemperatureFetchResult Available(NaturalTemperatureForecast forecast, string? sourceUrl,
        string? verificationSourceUrl = null) => new(forecast, sourceUrl, verificationSourceUrl, null);

    public static NaturalTemperatureFetchResult Retryable(string error) =>
        new(null, null, null, string.IsNullOrWhiteSpace(error) ? "Temperature provider is unavailable." : error.Trim());
}

public sealed record NaturalEnsembleFetchResult(
    IReadOnlyList<NaturalEnsembleMember>? Members,
    string? SourceUrl,
    string? RetryableError,
    NaturalWeatherLocation? ResolvedLocation = null)
{
    public bool IsAvailable => Members is not null;

    public static NaturalEnsembleFetchResult Available(IReadOnlyList<NaturalEnsembleMember> members, string? sourceUrl) =>
        new(members, sourceUrl, null);

    public static NaturalEnsembleFetchResult Retryable(string error) =>
        new(null, null, string.IsNullOrWhiteSpace(error) ? "Ensemble provider is unavailable." : error.Trim());
}

/// <summary>The exact observation point one weather occurrence is created and settled against.</summary>
public sealed record NaturalWeatherLocation(
    decimal Latitude,
    decimal Longitude,
    decimal Elevation,
    string TimeZoneId,
    string CellSelection);

public interface INaturalWeatherProvider
{
    string Name { get; }

    /// <summary>The deterministic forecast for the target date. Threshold creation refuses anything else.</summary>
    Task<NaturalTemperatureFetchResult> FetchForecastAsync(NaturalWeatherLocation location, DateOnly targetDate,
        CancellationToken cancellationToken = default);

    /// <summary>The ensemble members for the target date; MM requires exact resolved location metadata.</summary>
    Task<NaturalEnsembleFetchResult> FetchEnsembleAsync(NaturalWeatherLocation location, DateOnly targetDate,
        string ensembleModel, CancellationToken cancellationToken = default);

    /// <summary>
    /// The settlement reading for a completed target date, confirmed twice. It uses the same coordinates, elevation,
    /// unit, time zone and cell selection the market was created with.
    /// </summary>
    Task<NaturalTemperatureFetchResult> FetchSettlementAsync(NaturalWeatherLocation location, DateOnly targetDate,
        CancellationToken cancellationToken = default);
}

public sealed record NaturalEarthquakeIngestionResult(
    bool Enabled,
    bool LockAcquired,
    int WindowsFetched,
    int EventsStored,
    int WindowsCompleted,
    int Failed);

public sealed record NaturalEarthquakeCycleResult(
    bool Enabled,
    bool LockAcquired,
    int OccurrencesCreated,
    int MarketsClosed,
    int ConditionsMet,
    int OccurrencesResolved,
    int OccurrencesStalled,
    int Retried,
    int Failed);

public sealed record NaturalWeatherCycleResult(
    bool Enabled,
    bool LockAcquired,
    int OccurrencesCreated,
    int MarketsClosed,
    int Skipped,
    int Retried,
    int Failed);

public sealed record NaturalWeatherSettlementResult(
    bool Enabled,
    bool LockAcquired,
    int Observed,
    int Resolved,
    int Stalled,
    int Retried,
    int Failed);

public interface INaturalEarthquakeAutomationService
{
    /// <summary>Reads new and revised provider windows into the local catalogue. No market state is touched.</summary>
    Task<NaturalEarthquakeIngestionResult> RunIngestionCycleAsync(CancellationToken cancellationToken = default);

    /// <summary>Opens the current month, advances lifecycle, records met conditions and resolves due occurrences.</summary>
    Task<NaturalEarthquakeCycleResult> RunMarketCycleAsync(CancellationToken cancellationToken = default);
}

public interface INaturalWeatherAutomationService
{
    /// <summary>Opens tomorrow's markets for every active city and advances lifecycle.</summary>
    Task<NaturalWeatherCycleResult> RunMarketCycleAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads the settlement temperature for completed target dates and resolves both markets.</summary>
    Task<NaturalWeatherSettlementResult> RunSettlementCycleAsync(CancellationToken cancellationToken = default);
}
