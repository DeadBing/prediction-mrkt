using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

public sealed class TwelveDataRestObservation
{
    private TwelveDataRestObservation() { }

    private TwelveDataRestObservation(string symbol, string interval, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, string seriesFingerprint, int candleCount, decimal open, decimal high,
        decimal low, decimal close, decimal volume, string evidenceSource, DateTimeOffset observedAt)
    {
        var normalizedInterval = HourlyMarketJob.NormalizePeriod(interval);
        if (!HourlyMarketJob.IsExactUtcWindow(normalizedInterval, windowStart, windowEnd))
            throw new DomainException("Twelve Data REST observation must cover an exact UTC period.");
        if (candleCount <= 0 || open <= 0 || close <= 0 || low <= 0 || high <= 0 || volume < 0 ||
            high < Math.Max(open, close) || low > Math.Min(open, close) || low > high)
            throw new DomainException("Twelve Data REST observation values are inconsistent.");

        var fingerprint = Required(seriesFingerprint, 64).ToLowerInvariant();
        if (fingerprint.Length != 64 || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
            throw new DomainException("Twelve Data REST observation fingerprint is invalid.");

        Id = Guid.NewGuid();
        Symbol = Required(symbol, 32).ToUpperInvariant();
        Interval = normalizedInterval;
        WindowStart = windowStart;
        WindowEnd = windowEnd;
        SeriesFingerprint = fingerprint;
        CandleCount = candleCount;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
        EvidenceSource = Required(evidenceSource, 2_048);
        ObservedAt = observedAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string Symbol { get; private set; } = string.Empty;
    public string Interval { get; private set; } = string.Empty;
    public DateTimeOffset WindowStart { get; private set; }
    public DateTimeOffset WindowEnd { get; private set; }
    public string SeriesFingerprint { get; private set; } = string.Empty;
    public int CandleCount { get; private set; }
    public decimal Open { get; private set; }
    public decimal High { get; private set; }
    public decimal Low { get; private set; }
    public decimal Close { get; private set; }
    public decimal Volume { get; private set; }
    public string EvidenceSource { get; private set; } = string.Empty;
    public DateTimeOffset ObservedAt { get; private set; }

    public static TwelveDataRestObservation Create(string symbol, string interval, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, string seriesFingerprint, int candleCount, decimal open, decimal high,
        decimal low, decimal close, decimal volume, string evidenceSource, DateTimeOffset observedAt) =>
        new(symbol, interval, windowStart, windowEnd, seriesFingerprint, candleCount, open, high, low, close,
            volume, evidenceSource, observedAt);

    private static string Required(string value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is 0 || normalized.Length > maxLength)
            throw new DomainException("Twelve Data REST observation identity is invalid.");
        return normalized;
    }
}
