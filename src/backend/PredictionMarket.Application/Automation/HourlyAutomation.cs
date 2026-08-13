using System.Globalization;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

public sealed record HourlyObservationWindow(
    DateTimeOffset ObservationStart,
    DateTimeOffset ObservationEnd,
    DateTimeOffset MarketOpensAt,
    DateTimeOffset TradingClosesAt);

public static class HourlyWindowPlanner
{
    public const int TradingWindowNumerator = 7;
    public const int TradingWindowDenominator = 10;
    public static readonly TimeSpan DefaultCreationGrace = TimeSpan.FromSeconds(180);

    public static DateTimeOffset UtcHourStart(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    public static HourlyObservationWindow? CurrentUtcWindow(DateTimeOffset now) =>
        CurrentUtcWindow(now, DefaultCreationGrace);

    public static HourlyObservationWindow? CurrentUtcWindow(DateTimeOffset now, TimeSpan creationGrace)
    {
        if (creationGrace <= TimeSpan.Zero) creationGrace = DefaultCreationGrace;
        var utc = now.ToUniversalTime();
        var start = UtcHourStart(utc);
        var end = start.AddHours(1);
        var tradingClosesAt = TradingClosesAt(start, end);
        if (utc >= start + creationGrace || utc >= tradingClosesAt) return null;
        return new HourlyObservationWindow(start, end, start, tradingClosesAt);
    }

    public static DateTimeOffset TradingClosesAt(DateTimeOffset observationStart, DateTimeOffset observationEnd)
    {
        var start = observationStart.ToUniversalTime();
        var end = observationEnd.ToUniversalTime();
        var duration = end - start;
        if (duration <= TimeSpan.Zero) throw new DomainException("Observation window duration must be positive.");
        var tradingDuration = TimeSpan.FromTicks(checked(duration.Ticks * TradingWindowNumerator / TradingWindowDenominator));
        if (tradingDuration <= TimeSpan.Zero || start + tradingDuration >= end)
            throw new DomainException("Trading must close after 70% of the observation window and before the window ends.");
        return start + tradingDuration;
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

    public static string LiveAutomationKey(string productId, DateTimeOffset observationStart) =>
        $"hourly:live-v2:{NormalizeProductId(productId)}:{observationStart.ToUniversalTime():yyyyMMddTHHmmssZ}";

    public static string LiveMarketSlug(string productId, DateTimeOffset observationStart) =>
        $"{NormalizeProductId(productId).ToLowerInvariant()}-{observationStart.ToUniversalTime():yyyyMMdd-HHmm}-live-v2";

    /// <summary>
    /// The container event every hourly market used to share for one calendar day. Retained only so existing rows stay
    /// readable; new markets get their own event through <see cref="LiveEventSlug"/>.
    /// </summary>
    public static string DailyEventSlug(DateTimeOffset observationStart) => $"crypto-hourly-{observationStart.ToUniversalTime():yyyyMMdd}";

    /// <summary>One event per symbol and exact window, so an event always means a single question.</summary>
    public static string LiveEventSlug(string productId, DateTimeOffset observationStart) =>
        $"crypto-hourly-{NormalizeProductId(productId).ToLowerInvariant()}-{observationStart.ToUniversalTime():yyyyMMdd-HHmm}";

    /// <summary>The recurring family of one hourly symbol, used to find sibling windows.</summary>
    public static string SeriesKey(string productId) => $"crypto-hourly:{NormalizeProductId(productId)}";

    public static string DisplaySymbol(string productId) => NormalizeProductId(productId).Replace('-', '/');
}

public static class PriceDirectionMarketCopy
{
    public static string Title(string displaySymbol, decimal strikePrice, TimeSpan duration) =>
        $"Будет ли цена {RequireSymbol(displaySymbol)} выше {FormatStrikePrice(strikePrice)} USDT через {FormatDurationRu(duration)}?";

    public static string Rules(string displaySymbol, decimal strikePrice, TimeSpan duration)
    {
        var symbol = RequireSymbol(displaySymbol);
        var price = FormatStrikePrice(strikePrice);
        var durationText = FormatDurationRu(duration);
        return $"Источник результата — окончательная цена Binance Spot {symbol} в конце периода {durationText}. " +
               $"В начале периода фиксируется цена открытия часовой свечи {price} USDT и больше не изменяется. " +
               "UP выигрывает, если итоговая цена строго выше зафиксированной; NOT_UP выигрывает, если итоговая цена ниже или равна ей. " +
               "Приём ставок закрывается после 70% периода; рынок остаётся открытым до конца наблюдения. " +
               "Результат публикуется только после двух совпавших подтверждений Binance; недоступные или расходящиеся данные остаются на повторной проверке без автоматического void.";
    }

    public static string FormatStrikePrice(decimal strikePrice)
    {
        if (strikePrice <= 0) throw new DomainException("Strike price must be positive.");
        var formatted = strikePrice.ToString("#,##0.########", CultureInfo.GetCultureInfo("ru-RU"));
        return formatted.Replace('\u00A0', ' ').Replace('\u202F', ' ');
    }

    public static string FormatDurationRu(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) throw new DomainException("Market duration must be positive.");
        if (duration.Ticks % TimeSpan.TicksPerHour == 0)
        {
            var hours = checked((int)duration.TotalHours);
            return $"{hours} {RuPlural(hours, "час", "часа", "часов")}";
        }
        if (duration.Ticks % TimeSpan.TicksPerMinute == 0)
        {
            var minutes = checked((int)duration.TotalMinutes);
            return $"{minutes} {RuPlural(minutes, "минуту", "минуты", "минут")}";
        }
        var seconds = checked((int)Math.Round(duration.TotalSeconds, MidpointRounding.AwayFromZero));
        return $"{seconds} {RuPlural(seconds, "секунду", "секунды", "секунд")}";
    }

    private static string RequireSymbol(string displaySymbol)
    {
        var symbol = displaySymbol?.Trim() ?? string.Empty;
        if (symbol.Length is < 3 or > 32) throw new DomainException("Display symbol is invalid.");
        return symbol;
    }

    private static string RuPlural(int value, string one, string few, string many)
    {
        var n100 = Math.Abs(value) % 100;
        var n10 = Math.Abs(value) % 10;
        if (n100 is >= 11 and <= 14) return many;
        return n10 switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }
}

public enum HourlyCandleDecision { Up, Down }

public static class HourlyCandleResolver
{
    /// <summary>
    /// Compares the final price with the price captured at market creation.
    /// Strictly higher final price is Yes/UP. Equal or lower final price is No/NOT_UP.
    /// </summary>
    public static HourlyCandleDecision Decide(decimal startPrice, decimal finalPrice)
    {
        if (startPrice <= 0 || finalPrice <= 0) throw new DomainException("Candle prices must be positive.");
        return finalPrice > startPrice ? HourlyCandleDecision.Up : HourlyCandleDecision.Down;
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
    string? SourceUrl,
    string? VerificationSourceUrl = null);

public sealed record ReferencePriceFetchResult(ReferenceCandleData? Candle, string? RetryableError)
{
    public bool IsAvailable => Candle is not null;
    public static ReferencePriceFetchResult Available(ReferenceCandleData candle) => new(candle, null);
    public static ReferencePriceFetchResult Retryable(string error) => new(null, string.IsNullOrWhiteSpace(error) ? "Reference candle is unavailable." : error);
}
