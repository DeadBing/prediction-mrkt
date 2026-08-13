using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

public sealed class HourlyMarketJob
{
    private HourlyMarketJob() { }
    private HourlyMarketJob(string automationKey, Guid eventId, Guid marketId, string symbol, string period,
        DateTimeOffset observationStart, DateTimeOffset observationEnd, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(automationKey) || automationKey.Length > 200) throw new DomainException("Automation key is invalid.");
        if (string.IsNullOrWhiteSpace(symbol) || symbol.Length > 32) throw new DomainException("Automation symbol is invalid.");
        var normalizedPeriod = NormalizePeriod(period);
        if (!IsExactUtcWindow(normalizedPeriod, observationStart, observationEnd))
            throw new DomainException("Automation observation must be an exact UTC 1h, 1d, 1mo, or 1y window.");
        Id = Guid.NewGuid(); AutomationKey = automationKey; EventId = eventId; MarketId = marketId; Symbol = symbol;
        Period = normalizedPeriod; ObservationStart = observationStart; ObservationEnd = observationEnd; Status = HourlyMarketJobStatus.Scheduled;
        CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string AutomationKey { get; private set; } = string.Empty;
    public Guid EventId { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid? ResolutionId { get; private set; }
    public string Symbol { get; private set; } = string.Empty;
    public string Period { get; private set; } = "1h";
    public DateTimeOffset ObservationStart { get; private set; }
    public DateTimeOffset ObservationEnd { get; private set; }
    public HourlyMarketJobStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public static HourlyMarketJob Create(string automationKey, Guid eventId, Guid marketId, string symbol,
        DateTimeOffset observationStart, DateTimeOffset observationEnd, DateTimeOffset now) =>
        new(automationKey, eventId, marketId, symbol, "1h", observationStart, observationEnd, now);

    public static HourlyMarketJob Create(string automationKey, Guid eventId, Guid marketId, string symbol, string period,
        DateTimeOffset observationStart, DateTimeOffset observationEnd, DateTimeOffset now) =>
        new(automationKey, eventId, marketId, symbol, period, observationStart, observationEnd, now);

    public void MarkTrading(DateTimeOffset now)
    {
        if (Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        Status = HourlyMarketJobStatus.Trading; ClearError(now);
    }

    public void MarkAwaitingCandle(DateTimeOffset now)
    {
        if (Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        Status = HourlyMarketJobStatus.AwaitingCandle; UpdatedAt = now;
    }

    public void ScheduleRetry(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1); LastAttemptAt = now; NextAttemptAt = nextAttemptAt;
        LastError = TrimError(error); Status = HourlyMarketJobStatus.AwaitingCandle; UpdatedAt = now;
    }

    public void RecordOperationalError(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1); LastAttemptAt = now; NextAttemptAt = nextAttemptAt;
        LastError = TrimError(error); UpdatedAt = now;
    }

    public void MarkResolving(Guid resolutionId, DateTimeOffset now, bool countAttempt)
    {
        if (Status == HourlyMarketJobStatus.Completed) return;
        if (countAttempt) { Attempts = checked(Attempts + 1); LastAttemptAt = now; }
        ResolutionId = resolutionId; Status = HourlyMarketJobStatus.Resolving; NextAttemptAt = null; LastError = null; UpdatedAt = now;
    }

    public void MarkCompleted(DateTimeOffset now)
    {
        Status = HourlyMarketJobStatus.Completed; NextAttemptAt = null; LastError = null; CompletedAt ??= now; UpdatedAt = now;
    }

    private void ClearError(DateTimeOffset now) { NextAttemptAt = null; LastError = null; UpdatedAt = now; }
    private static string TrimError(string value)
    {
        var error = string.IsNullOrWhiteSpace(value) ? "Unknown automation error." : value.Trim();
        return error.Length <= 2_000 ? error : error[..2_000];
    }

    internal static string NormalizePeriod(string value) => value?.Trim().ToLowerInvariant() switch
    {
        "1h" => "1h",
        "1d" => "1d",
        "1mo" => "1mo",
        "1y" => "1y",
        _ => throw new DomainException("Automation period must be 1h, 1d, 1mo, or 1y.")
    };

    internal static bool IsExactUtcWindow(string period, DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || end <= start) return false;
        return period switch
        {
            "1h" => start.Ticks % TimeSpan.TicksPerHour == 0 && end == start.AddHours(1),
            "1d" => start.TimeOfDay == TimeSpan.Zero && end == start.AddDays(1),
            "1mo" => start.Day == 1 && start.TimeOfDay == TimeSpan.Zero && end == start.AddMonths(1),
            "1y" => start.Month == 1 && start.Day == 1 && start.TimeOfDay == TimeSpan.Zero && end == start.AddYears(1),
            _ => false
        };
    }
}

public sealed class ReferenceCandle
{
    private ReferenceCandle() { }
    private ReferenceCandle(Guid jobId, Guid marketId, string provider, string symbol, string interval, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, decimal low, decimal high, decimal open, decimal close, decimal volume,
        string evidenceJson, string? sourceUrl, DateTimeOffset retrievedAt)
    {
        if (string.IsNullOrWhiteSpace(provider) || provider.Length > 40 || string.IsNullOrWhiteSpace(symbol) || symbol.Length > 32)
            throw new DomainException("Reference candle source is invalid.");
        var normalizedInterval = HourlyMarketJob.NormalizePeriod(interval);
        if (!HourlyMarketJob.IsExactUtcWindow(normalizedInterval, windowStart, windowEnd))
            throw new DomainException("Reference candle must cover an exact UTC 1h, 1d, 1mo, or 1y window.");
        if (open <= 0 || close <= 0 || low <= 0 || high <= 0 || volume < 0 || high < Math.Max(open, close) || low > Math.Min(open, close) || low > high)
            throw new DomainException("Reference candle values are inconsistent.");
        if (string.IsNullOrWhiteSpace(evidenceJson) || evidenceJson.Length > 20_000) throw new DomainException("Reference candle evidence is invalid.");
        if (sourceUrl?.Length > 2_048) throw new DomainException("Reference candle source URL is too long.");
        Id = Guid.NewGuid(); JobId = jobId; MarketId = marketId; Provider = provider.Trim().ToLowerInvariant(); Symbol = symbol.Trim().ToUpperInvariant(); Interval = normalizedInterval;
        WindowStart = windowStart; WindowEnd = windowEnd; Low = low; High = high; Open = open; Close = close; Volume = volume;
        EvidenceJson = evidenceJson; SourceUrl = string.IsNullOrWhiteSpace(sourceUrl) ? null : sourceUrl; RetrievedAt = retrievedAt;
    }

    public Guid Id { get; private set; }
    public Guid JobId { get; private set; }
    public Guid MarketId { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string Symbol { get; private set; } = string.Empty;
    public string Interval { get; private set; } = "1h";
    public DateTimeOffset WindowStart { get; private set; }
    public DateTimeOffset WindowEnd { get; private set; }
    public decimal Low { get; private set; }
    public decimal High { get; private set; }
    public decimal Open { get; private set; }
    public decimal Close { get; private set; }
    public decimal Volume { get; private set; }
    public string EvidenceJson { get; private set; } = "{}";
    public string? SourceUrl { get; private set; }
    public DateTimeOffset RetrievedAt { get; private set; }

    public static ReferenceCandle Create(Guid jobId, Guid marketId, string provider, string symbol, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, decimal low, decimal high, decimal open, decimal close, decimal volume,
        string evidenceJson, string? sourceUrl, DateTimeOffset retrievedAt) =>
        new(jobId, marketId, provider, symbol, "1h", windowStart, windowEnd, low, high, open, close, volume, evidenceJson, sourceUrl, retrievedAt);

    public static ReferenceCandle Create(Guid jobId, Guid marketId, string provider, string symbol, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, decimal low, decimal high, decimal open, decimal close, decimal volume,
        string evidenceJson, string? sourceUrl, DateTimeOffset retrievedAt) =>
        new(jobId, marketId, provider, symbol, interval, windowStart, windowEnd, low, high, open, close, volume, evidenceJson, sourceUrl, retrievedAt);
}
