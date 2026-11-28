using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>
/// One occurrence of an economic-calendar release. Forecast and previous values are frozen when the
/// market group is created, because the provider revises them in place without a version marker.
/// </summary>
public sealed class EconomicRelease
{
    public const int MaximumEventNameLength = 200;
    public const int MaximumRawValueLength = 64;

    /// <summary>
    /// Bounded by what a market can carry in <c>SourceSymbol</c>. A longer id would be stored here and then fail
    /// forever at market creation, so it is rejected at ingestion instead.
    /// </summary>
    public const int MaximumExternalIdLength = 32;
    public const int MaximumSkipReasonLength = 300;
    public const int MaximumErrorLength = 2_000;
    public const int MaximumEvidenceLength = 20_000;

    private EconomicRelease() { }

    private EconomicRelease(string provider, string externalId, string eventName, EconomicReleaseCountry country,
        string currency, EconomicReleaseEventType eventType, DateTimeOffset publishTime, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Provider = NormalizeProvider(provider);
        ExternalId = NormalizeExternalId(externalId);
        EventName = Text(eventName, MaximumEventNameLength, "Economic release name is invalid.");
        Country = country;
        Currency = NormalizeCurrency(currency);
        EventType = eventType;
        PublishTime = RequireUtc(publishTime);
        Status = EconomicReleaseStatus.Discovered;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string ExternalId { get; private set; } = string.Empty;
    public string EventName { get; private set; } = string.Empty;
    public EconomicReleaseCountry Country { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public EconomicReleaseEventType EventType { get; private set; }

    /// <summary>Publish instant in UTC. Frozen once the market group exists.</summary>
    public DateTimeOffset PublishTime { get; private set; }
    /// <summary>The last time reported by discovery. It locates the provider page without moving the published market.</summary>
    public DateTimeOffset? ProviderPublishTime { get; private set; }

    public string? ForecastValueRaw { get; private set; }
    public decimal? ForecastValueNum { get; private set; }
    public string? PreviousValueRaw { get; private set; }
    public decimal? PreviousValueNum { get; private set; }
    public string? ActualValueRaw { get; private set; }
    public decimal? ActualValueNum { get; private set; }

    /// <summary>The previous value the provider reported alongside the actual. Audit only; never resolves.</summary>
    public string? ObservedPreviousValueRaw { get; private set; }
    public decimal? ObservedPreviousValueNum { get; private set; }

    public EconomicReleaseStatus Status { get; private set; }
    public string? SkipReason { get; private set; }
    public Guid? PredictionEventId { get; private set; }
    public EconomicReleaseDirection? Result { get; private set; }

    /// <summary>
    /// The comparison tolerance frozen when the market group was created. Resolution uses only this value, never the
    /// current configuration, because the published rules quote it and participants trade on it.
    /// </summary>
    public decimal? EpsilonUsed { get; private set; }
    /// <summary>
    /// What the provider now reports that disagrees with the frozen basis. Kept separate from <see cref="LastError"/>
    /// so a retry message cannot overwrite it, because the provider does revise values and move publish times.
    /// </summary>
    public string? ProviderDriftNote { get; private set; }
    public string? EvidenceJson { get; private set; }
    public string? SourceUrl { get; private set; }
    public string? VerificationSourceUrl { get; private set; }
    public DateTimeOffset? MarketsCreatedAt { get; private set; }
    public DateTimeOffset? ActualObservedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset LastSyncedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasMarkets => PredictionEventId.HasValue;

    public static EconomicRelease Create(string provider, string externalId, string eventName,
        EconomicReleaseCountry country, string currency, EconomicReleaseEventType eventType,
        DateTimeOffset publishTime, DateTimeOffset now) =>
        new(provider, externalId, eventName, country, currency, eventType, publishTime, now);

    /// <summary>
    /// Applies a fresh calendar reading. Forecast, previous and the publish instant may only move while the
    /// release has no markets; afterwards the traded basis is immutable and a difference is recorded as drift.
    /// </summary>
    public void ApplyCalendarReading(string eventName, EconomicReleaseEventType eventType, DateTimeOffset publishTime,
        string? forecastRaw, decimal? forecastNum, string? previousRaw, decimal? previousNum, DateTimeOffset now)
    {
        LastSyncedAt = now;
        UpdatedAt = now;
        ProviderPublishTime = RequireUtc(publishTime);
        if (HasMarkets)
        {
            var drift = DescribeDrift(publishTime, previousRaw, previousNum);
            if (drift is not null) ProviderDriftNote = Trim(drift, MaximumSkipReasonLength);
            return;
        }

        EventName = Text(eventName, MaximumEventNameLength, "Economic release name is invalid.");
        EventType = eventType;
        PublishTime = RequireUtc(publishTime);
        ForecastValueRaw = RawValue(forecastRaw);
        ForecastValueNum = forecastNum;
        PreviousValueRaw = RawValue(previousRaw);
        PreviousValueNum = previousNum;
    }

    /// <summary>Records why a stored release is not eligible for markets. Clearing happens when it becomes eligible.</summary>
    public void RecordSkipReason(string? reason, DateTimeOffset now)
    {
        if (HasMarkets) return;
        SkipReason = string.IsNullOrWhiteSpace(reason) ? null : Trim(reason, MaximumSkipReasonLength);
        UpdatedAt = now;
    }

    public void AttachMarketGroup(Guid predictionEventId, decimal epsilon, DateTimeOffset now)
    {
        if (HasMarkets) throw new DomainException("The economic release already has a market group.");
        if (Status != EconomicReleaseStatus.Discovered) throw new DomainException("Only a discovered release can receive markets.");
        if (ForecastValueNum is null || PreviousValueNum is null)
            throw new DomainException("A market group requires numeric forecast and previous values.");
        if (epsilon < 0) throw new DomainException("Epsilon must not be negative.");
        EpsilonUsed = epsilon;
        PredictionEventId = predictionEventId;
        SkipReason = null;
        Status = EconomicReleaseStatus.MarketsCreated;
        MarketsCreatedAt = now;
        UpdatedAt = now;
    }

    public void MarkAwaitingActual(DateTimeOffset now)
    {
        if (Status is EconomicReleaseStatus.Resolved) return;
        if (Status is EconomicReleaseStatus.Discovered) throw new DomainException("A release without markets cannot await an actual value.");
        if (Status is EconomicReleaseStatus.MarketsCreated) Status = EconomicReleaseStatus.AwaitingActual;
        UpdatedAt = now;
    }

    public void MarkStalled(DateTimeOffset now)
    {
        if (Status is not (EconomicReleaseStatus.MarketsCreated or EconomicReleaseStatus.AwaitingActual)) return;
        Status = EconomicReleaseStatus.Stalled;
        UpdatedAt = now;
    }

    public void RecordActual(string actualRaw, decimal actualNum, string? observedPreviousRaw, decimal? observedPreviousNum,
        string? sourceUrl, string? verificationSourceUrl, DateTimeOffset now)
    {
        if (Status is EconomicReleaseStatus.Resolved) return;
        if (!HasMarkets) throw new DomainException("Only a release with markets can record an actual value.");
        ActualValueRaw = RawValue(actualRaw) ?? throw new DomainException("Actual raw value is required.");
        ActualValueNum = actualNum;
        ObservedPreviousValueRaw = RawValue(observedPreviousRaw);
        ObservedPreviousValueNum = observedPreviousNum;
        SourceUrl = Url(sourceUrl);
        VerificationSourceUrl = Url(verificationSourceUrl);
        ActualObservedAt ??= now;
        UpdatedAt = now;
    }

    public void MarkResolved(EconomicReleaseDirection direction, string evidenceJson, DateTimeOffset now)
    {
        if (Status == EconomicReleaseStatus.Resolved) return;
        if (ActualValueNum is null) throw new DomainException("A release cannot resolve without a numeric actual value.");
        if (EpsilonUsed is null) throw new DomainException("A release cannot resolve without the epsilon frozen at creation.");
        if (string.IsNullOrWhiteSpace(evidenceJson) || evidenceJson.Length > MaximumEvidenceLength)
            throw new DomainException("Economic release evidence is invalid.");
        Result = direction;
        EvidenceJson = evidenceJson;
        Status = EconomicReleaseStatus.Resolved;
        ResolvedAt ??= now;
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    public void ScheduleRetry(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status == EconomicReleaseStatus.Resolved) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1);
        LastAttemptAt = now;
        NextAttemptAt = nextAttemptAt;
        LastError = Trim(string.IsNullOrWhiteSpace(error) ? "Unknown economic-calendar error." : error, MaximumErrorLength);
        UpdatedAt = now;
    }

    public void ClearRetry(DateTimeOffset now)
    {
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    private string? DescribeDrift(DateTimeOffset publishTime, string? previousRaw, decimal? previousNum)
    {
        var utc = publishTime.ToUniversalTime();
        var details = new List<string>(2);
        if (utc != PublishTime)
            details.Add($"publish time moved from {PublishTime:O} to {utc:O}");
        if (previousNum.HasValue && PreviousValueNum.HasValue && previousNum.Value != PreviousValueNum.Value)
            details.Add($"previous value revised from {PreviousValueRaw} to {previousRaw}");
        return details.Count == 0
            ? null
            : $"Provider drift after market creation: {string.Join("; ", details)}. The frozen basis is unchanged.";
    }

    private static string NormalizeProvider(string value)
    {
        var provider = Text(value, 40, "Economic release provider is invalid.").ToLowerInvariant();
        return provider;
    }

    private static string NormalizeExternalId(string value)
    {
        var externalId = Text(value, MaximumExternalIdLength, "Economic release external id is invalid.");
        if (externalId.Any(character => !char.IsLetterOrDigit(character) && character is not ('-' or '_' or '.')))
            throw new DomainException("Economic release external id contains unsupported characters.");
        return externalId;
    }

    private static string NormalizeCurrency(string value)
    {
        var currency = Text(value, 8, "Economic release currency is invalid.").ToUpperInvariant();
        if (currency.Any(character => !char.IsAsciiLetterUpper(character)))
            throw new DomainException("Economic release currency contains unsupported characters.");
        return currency;
    }

    private static DateTimeOffset RequireUtc(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero) throw new DomainException("Economic release publish time must be stored in UTC.");
        return value;
    }

    private static string Text(string value, int maximumLength, string error)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > maximumLength) throw new DomainException(error);
        return text;
    }

    private static string? RawValue(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > MaximumRawValueLength) throw new DomainException("Economic release raw value is too long.");
        return text;
    }

    private static string? Url(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 2_048) throw new DomainException("Economic release source URL is too long.");
        return text;
    }

    private static string Trim(string value, int maximumLength)
    {
        var text = value.Trim();
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}

/// <summary>Links one release to the market that carries a single Increase/Decrease/Unchanged variant.</summary>
public sealed class EconomicReleaseMarket
{
    private EconomicReleaseMarket() { }

    private EconomicReleaseMarket(Guid releaseId, Guid marketId, EconomicReleaseVariant variant, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        ReleaseId = releaseId;
        MarketId = marketId;
        Variant = variant;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid ReleaseId { get; private set; }
    public Guid MarketId { get; private set; }
    public EconomicReleaseVariant Variant { get; private set; }
    public Guid? ResolutionId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static EconomicReleaseMarket Create(Guid releaseId, Guid marketId, EconomicReleaseVariant variant, DateTimeOffset now) =>
        new(releaseId, marketId, variant, now);

    public void MarkResolved(Guid resolutionId, DateTimeOffset now)
    {
        if (ResolutionId.HasValue) return;
        ResolutionId = resolutionId;
        ResolvedAt = now;
    }
}

/// <summary>Tracks which weekly full-refresh epoch has already completed for a calendar provider.</summary>
public sealed class EconomicCalendarSyncState
{
    private EconomicCalendarSyncState() { }

    private EconomicCalendarSyncState(string provider, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Provider = provider?.Trim().ToLowerInvariant() ?? string.Empty;
        if (Provider.Length is 0 or > 40) throw new DomainException("Calendar sync provider is invalid.");
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public DateTimeOffset? CompletedEpoch { get; private set; }
    public DateTimeOffset? ScanEpoch { get; private set; }
    public DateOnly? ScanStartedOn { get; private set; }
    public DateOnly[]? ScannedDates { get; private set; }
    public DateOnly[]? ReadableDates { get; private set; }
    public DateTimeOffset? LastRunAt { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static EconomicCalendarSyncState Create(string provider, DateTimeOffset now) => new(provider, now);

    public bool IsEpochComplete(DateTimeOffset epoch) => CompletedEpoch.HasValue && CompletedEpoch.Value >= epoch;

    public void RecordDay(DateTimeOffset epoch, DateOnly start, DateOnly date, bool readable)
    {
        if (ScanEpoch != epoch)
        {
            ScanEpoch = epoch;
            ScanStartedOn = start;
            ScannedDates = [];
            ReadableDates = [];
        }
        if (ScannedDates?.Contains(date) != true) ScannedDates = [.. ScannedDates ?? [], date];
        if (readable && ReadableDates?.Contains(date) != true) ReadableDates = [.. ReadableDates ?? [], date];
    }

    public void ClearScan()
    {
        ScanEpoch = null;
        ScanStartedOn = null;
        ScannedDates = null;
        ReadableDates = null;
    }

    public void RecordSuccess(DateTimeOffset epoch, DateTimeOffset now)
    {
        if (epoch.Offset != TimeSpan.Zero) throw new DomainException("Calendar sync epoch must be UTC.");
        if (!CompletedEpoch.HasValue || CompletedEpoch.Value < epoch) CompletedEpoch = epoch;
        ClearScan();
        LastRunAt = now;
        LastSuccessAt = now;
        Attempts = 0;
        LastError = null;
        UpdatedAt = now;
    }

    public void RecordFailure(string error, DateTimeOffset now)
    {
        Attempts = checked(Attempts + 1);
        LastRunAt = now;
        var text = string.IsNullOrWhiteSpace(error) ? "Unknown calendar sync error." : error.Trim();
        LastError = text.Length <= EconomicRelease.MaximumErrorLength ? text : text[..EconomicRelease.MaximumErrorLength];
        UpdatedAt = now;
    }
}
