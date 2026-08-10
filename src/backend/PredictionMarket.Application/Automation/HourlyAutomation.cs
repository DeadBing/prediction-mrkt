using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

public sealed record HourlyObservationWindow(DateTimeOffset MarketOpensAt, DateTimeOffset ObservationStart, DateTimeOffset ObservationEnd);

public static class HourlyWindowPlanner
{
    public static IReadOnlyList<HourlyObservationWindow> NextUtcWindows(DateTimeOffset now, int count)
    {
        if (count is < 1 or > 24) throw new DomainException("Hourly automation window count must be between 1 and 24.");
        var utc = now.ToUniversalTime();
        var firstStart = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        return Enumerable.Range(0, count).Select(index =>
        {
            var start = firstStart.AddHours(index);
            return new HourlyObservationWindow(start.AddHours(-1), start, start.AddHours(1));
        }).ToArray();
    }

    public static string NormalizeProductId(string value)
    {
        var productId = value?.Trim().ToUpperInvariant() ?? string.Empty;
        var parts = productId.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (productId.Length is < 3 or > 32 || productId.Count(character => character == '-') != 1 || parts.Length != 2 ||
            parts.Any(part => part.Length is < 2 or > 12 || part.Any(character => !char.IsAsciiLetterOrDigit(character))))
            throw new DomainException("Price product id must contain two safe alphanumeric assets separated by a dash.");
        return productId;
    }

    public static string AutomationKey(string productId, DateTimeOffset observationStart) =>
        $"hourly:{NormalizeProductId(productId)}:{observationStart.ToUniversalTime():yyyyMMddTHHmmssZ}";

    public static string MarketSlug(string productId, DateTimeOffset observationStart) =>
        $"{NormalizeProductId(productId).ToLowerInvariant()}-{observationStart.ToUniversalTime():yyyyMMdd-HHmm}";

    public static string DailyEventSlug(DateTimeOffset observationStart) => $"crypto-hourly-{observationStart.ToUniversalTime():yyyyMMdd}";
}

public enum HourlyCandleDecision { Up, Down, Void }

public static class HourlyCandleResolver
{
    public static HourlyCandleDecision Decide(decimal open, decimal close)
    {
        if (open <= 0 || close <= 0) throw new DomainException("Candle prices must be positive.");
        return close > open ? HourlyCandleDecision.Up : close < open ? HourlyCandleDecision.Down : HourlyCandleDecision.Void;
    }
}

public sealed record ReferenceCandleData(
    string Provider,
    string Symbol,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    decimal Low,
    decimal High,
    decimal Open,
    decimal Close,
    decimal Volume,
    string? SourceUrl);

public sealed record ReferencePriceFetchResult(ReferenceCandleData? Candle, string? RetryableError)
{
    public bool IsAvailable => Candle is not null;
    public static ReferencePriceFetchResult Available(ReferenceCandleData candle) => new(candle, null);
    public static ReferencePriceFetchResult Retryable(string error) => new(null, string.IsNullOrWhiteSpace(error) ? "Reference candle is unavailable." : error);
}
