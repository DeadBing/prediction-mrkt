using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

public enum AutomatedMarketPeriod
{
    Hour,
    Day,
    Month,
    Year
}

public sealed record AutomatedMarketWindow(
    AutomatedMarketPeriod Period,
    DateTimeOffset ObservationStart,
    DateTimeOffset ObservationEnd,
    DateTimeOffset MarketOpensAt,
    DateTimeOffset TradingClosesAt);

public sealed record LocalizedMarketText(string Ru, string En);

public static class AutomatedMarketWindowPlanner
{
    private static readonly IReadOnlyList<AutomatedMarketPeriod> SupportedPeriods =
        Array.AsReadOnly([
            AutomatedMarketPeriod.Hour,
            AutomatedMarketPeriod.Day,
            AutomatedMarketPeriod.Month,
            AutomatedMarketPeriod.Year
        ]);

    public static readonly TimeSpan DefaultCreationGrace = HourlyWindowPlanner.DefaultCreationGrace;

    public static IReadOnlyList<AutomatedMarketPeriod> Periods => SupportedPeriods;

    public static IReadOnlyList<AutomatedMarketWindow> CurrentUtcWindows(DateTimeOffset now) =>
        CurrentUtcWindows(now, DefaultCreationGrace);

    public static IReadOnlyList<AutomatedMarketWindow> CurrentUtcWindows(DateTimeOffset now, TimeSpan creationGrace) =>
        SupportedPeriods
            .Select(period => CurrentUtcWindow(period, now, creationGrace))
            .OfType<AutomatedMarketWindow>()
            .ToArray();

    public static AutomatedMarketWindow? CurrentUtcWindow(
        AutomatedMarketPeriod period,
        DateTimeOffset now,
        TimeSpan creationGrace = default)
    {
        if (creationGrace == default) creationGrace = DefaultCreationGrace;
        if (creationGrace < TimeSpan.Zero) throw new DomainException("Creation grace cannot be negative.");

        var utc = now.ToUniversalTime();
        var start = UtcWindowStart(period, utc);
        var end = UtcWindowEnd(period, start);
        var tradingClosesAt = HourlyWindowPlanner.TradingClosesAt(start, end);
        if (utc - start >= creationGrace || utc >= tradingClosesAt) return null;

        return new AutomatedMarketWindow(period, start, end, start, tradingClosesAt);
    }

    public static DateTimeOffset UtcWindowStart(AutomatedMarketPeriod period, DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return period switch
        {
            AutomatedMarketPeriod.Hour => new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero),
            AutomatedMarketPeriod.Day => new(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketPeriod.Month => new(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero),
            AutomatedMarketPeriod.Year => new(utc.Year, 1, 1, 0, 0, 0, TimeSpan.Zero),
            _ => throw new DomainException($"Unsupported automated market period: {period}.")
        };
    }

    public static DateTimeOffset UtcWindowEnd(AutomatedMarketPeriod period, DateTimeOffset observationStart)
    {
        var start = observationStart.ToUniversalTime();
        return period switch
        {
            AutomatedMarketPeriod.Hour => start.AddHours(1),
            AutomatedMarketPeriod.Day => start.AddDays(1),
            AutomatedMarketPeriod.Month => start.AddMonths(1),
            AutomatedMarketPeriod.Year => start.AddYears(1),
            _ => throw new DomainException($"Unsupported automated market period: {period}.")
        };
    }

    public static string PeriodToken(AutomatedMarketPeriod period) => period switch
    {
        AutomatedMarketPeriod.Hour => "1h",
        AutomatedMarketPeriod.Day => "1d",
        AutomatedMarketPeriod.Month => "1mo",
        AutomatedMarketPeriod.Year => "1y",
        _ => throw new DomainException($"Unsupported automated market period: {period}.")
    };

    public static string AutomationKey(
        string productId,
        AutomatedMarketPeriod period,
        DateTimeOffset observationStart) =>
        $"automatic:live-v1:{PeriodToken(period)}:{HourlyWindowPlanner.NormalizeProductId(productId)}:{observationStart.ToUniversalTime():yyyyMMddTHHmmssZ}";

    public static string MarketSlug(
        string productId,
        AutomatedMarketPeriod period,
        DateTimeOffset observationStart) =>
        $"{HourlyWindowPlanner.NormalizeProductId(productId).ToLowerInvariant()}-{PeriodToken(period)}-{observationStart.ToUniversalTime():yyyyMMdd-HHmmss}-live-v1";

    /// <summary>
    /// One event per question occurrence: an instrument, a period and one exact window. The previous shape put every
    /// automated market under a single container event, which made the catalogue impossible to browse as events.
    /// </summary>
    public static string EventSlug(
        string productId,
        AutomatedMarketPeriod period,
        DateTimeOffset observationStart) =>
        $"automatic-{PeriodToken(period)}-{HourlyWindowPlanner.NormalizeProductId(productId).ToLowerInvariant()}-{observationStart.ToUniversalTime():yyyyMMdd-HHmmss}";

    /// <summary>The recurring family of one instrument and period, used to find sibling windows.</summary>
    public static string SeriesKey(string productId, AutomatedMarketPeriod period) =>
        $"automatic:{PeriodToken(period)}:{HourlyWindowPlanner.NormalizeProductId(productId)}";

    public static LocalizedMarketText PeriodLabel(AutomatedMarketPeriod period) => period switch
    {
        AutomatedMarketPeriod.Hour => new("1 час", "1 hour"),
        AutomatedMarketPeriod.Day => new("1 день", "1 day"),
        AutomatedMarketPeriod.Month => new("1 месяц", "1 month"),
        AutomatedMarketPeriod.Year => new("1 год", "1 year"),
        _ => throw new DomainException($"Unsupported automated market period: {period}.")
    };
}

public static class AutomatedPriceDirectionMarketCopy
{
    public static LocalizedMarketText InstrumentDisplay(string instrumentName)
    {
        var instrument = instrumentName?.Trim() ?? string.Empty;
        if (instrument.Length is < 2 or > 100) throw new DomainException("Instrument display name is invalid.");
        return instrument switch
        {
            "Gold" or "золото" or "XAU-USD" or "XAU/USD" => new("золото", "Gold"),
            "Silver" or "серебро" or "XAG-USD" or "XAG/USD" => new("серебро", "Silver"),
            "WTI Crude Oil" or "нефть WTI" or "WTI-USD" or "WTI/USD" => new("нефть WTI", "WTI Crude Oil"),
            "Brent Crude Oil" or "нефть Brent" or "XBR-USD" or "XBR/USD" => new("нефть Brent", "Brent Crude Oil"),
            _ => new(instrument, instrument)
        };
    }

    public static LocalizedMarketText Title(
        string instrumentName,
        AutomatedMarketPeriod period,
        DateTimeOffset observationStart)
    {
        var instrument = InstrumentDisplay(instrumentName);

        return period switch
        {
            AutomatedMarketPeriod.Hour => NextPeriodTitle(instrument, "часа", "hour"),
            AutomatedMarketPeriod.Day => NextPeriodTitle(instrument, "дня", "day"),
            AutomatedMarketPeriod.Month => NextPeriodTitle(instrument, "месяца", "month"),
            AutomatedMarketPeriod.Year => YearTitle(instrument, observationStart.ToUniversalTime().Year),
            _ => throw new DomainException($"Unsupported automated market period: {period}.")
        };
    }

    private static LocalizedMarketText NextPeriodTitle(LocalizedMarketText instrument, string periodRu, string periodEn) =>
        new($"Вырастет ли {instrument.Ru} в течение следующего {periodRu}?", $"Will {instrument.En} rise over the next {periodEn}?");

    private static LocalizedMarketText YearTitle(LocalizedMarketText instrument, int year) =>
        new($"Вырастет ли {instrument.Ru} к концу {year} года?", $"Will {instrument.En} rise by the end of {year}?");
}
