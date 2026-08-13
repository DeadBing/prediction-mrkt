using System.Diagnostics;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>Final provider candle used for server-owned underlying-price history and recovery.</summary>
public sealed class QuoteCandle
{
    private QuoteCandle() { }

    private QuoteCandle(string provider, string symbol, string interval, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, decimal open, decimal high, decimal low, decimal close, decimal? volume,
        string source, DateTimeOffset retrievedAt)
    {
        Provider = Required(provider, 40).ToLowerInvariant();
        Symbol = Required(symbol, 32).ToUpperInvariant();
        Interval = NormalizeInterval(interval);
        if (!IsExactUtcWindow(Interval, windowStart, windowEnd))
            throw new DomainException("Quote candle does not match its exact UTC interval.");
        if (open <= 0 || close <= 0 || low <= 0 || high <= 0 || high < Math.Max(open, close) ||
            low > Math.Min(open, close) || low > high || volume < 0)
            throw new DomainException("Quote candle values are inconsistent.");
        Id = Guid.NewGuid();
        WindowStart = windowStart;
        WindowEnd = windowEnd;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
        Source = Required(source, 40).ToLowerInvariant();
        RetrievedAt = retrievedAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string Symbol { get; private set; } = string.Empty;
    public string Interval { get; private set; } = string.Empty;
    public DateTimeOffset WindowStart { get; private set; }
    public DateTimeOffset WindowEnd { get; private set; }
    public decimal Open { get; private set; }
    public decimal High { get; private set; }
    public decimal Low { get; private set; }
    public decimal Close { get; private set; }
    public decimal? Volume { get; private set; }
    public string Source { get; private set; } = string.Empty;
    public DateTimeOffset RetrievedAt { get; private set; }

    public static QuoteCandle Create(string provider, string symbol, string interval, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, decimal open, decimal high, decimal low, decimal close, decimal? volume,
        string source, DateTimeOffset retrievedAt) =>
        new(provider, symbol, interval, windowStart, windowEnd, open, high, low, close, volume, source, retrievedAt);

    public static string NormalizeInterval(string value) => value?.Trim().ToLowerInvariant() switch
    {
        "15m" => "15m",
        "1h" => "1h",
        "4h" => "4h",
        "1d" => "1d",
        "1mo" => "1mo",
        _ => throw new DomainException("Quote interval must be 15m, 1h, 4h, 1d, or 1mo.")
    };

    public static DateTimeOffset WindowEndFor(string interval, DateTimeOffset start) => NormalizeInterval(interval) switch
    {
        "15m" => start.AddMinutes(15),
        "1h" => start.AddHours(1),
        "4h" => start.AddHours(4),
        "1d" => start.AddDays(1),
        "1mo" => start.AddMonths(1),
        _ => throw new UnreachableException()
    };

    public static bool IsExactUtcWindow(string interval, DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || end <= start) return false;
        var aligned = interval switch
        {
            "15m" => start.Ticks % TimeSpan.TicksPerMinute == 0 && start.Minute % 15 == 0,
            "1h" => start.Ticks % TimeSpan.TicksPerHour == 0,
            "4h" => start.Ticks % TimeSpan.TicksPerHour == 0 && start.Hour % 4 == 0,
            "1d" => start.TimeOfDay == TimeSpan.Zero,
            "1mo" => start.Day == 1 && start.TimeOfDay == TimeSpan.Zero,
            _ => false
        };
        return aligned && end == WindowEndFor(interval, start);
    }

    private static string Required(string value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is 0 || normalized.Length > maxLength)
            throw new DomainException("Quote candle identity is invalid.");
        return normalized;
    }
}
