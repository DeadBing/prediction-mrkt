using System.Globalization;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

/// <summary>
/// Rounding used to derive a published threshold from a measured value. Half always rounds up on the number line, so
/// 6.5 becomes 7 and -3.5 becomes -3 — deliberately not "away from zero", which would turn -3.5 into -4.
/// </summary>
public static class NaturalRounding
{
    public static int RoundHalfUp(decimal value)
    {
        var rounded = decimal.Floor(value + 0.5m);
        if (rounded is < int.MinValue or > int.MaxValue) throw new DomainException("Rounded threshold is out of range.");
        return (int)rounded;
    }
}

/// <summary>Statistics over a fixed history window. The window length is part of the published question.</summary>
public static class NaturalStatistics
{
    /// <summary>
    /// The median of an already-known sample. An even sample size averages the two central values, which is why a
    /// median of 7.5 exists at all and has to be rounded afterwards.
    /// </summary>
    public static decimal Median(IReadOnlyList<decimal> values)
    {
        if (values.Count == 0) throw new DomainException("A median requires at least one value.");
        var sorted = values.OrderBy(value => value).ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}

/// <summary>
/// Converts an observed frequency into the initial probability a market is published with.
/// <para>
/// The platform stores probabilities as integer basis points that must sum to 10 000 across the two outcomes, so the
/// raw ratio is rounded to basis points and then clamped. Both values are persisted: the clamp must be visible.
/// </para>
/// </summary>
public static class NaturalProbability
{
    public const int MinimumBps = 500;
    public const int MaximumBps = 9_500;

    /// <summary>The unclamped ratio in basis points. May legitimately be 0 or 10 000.</summary>
    public static int RawBps(int matching, int total)
    {
        if (total <= 0) throw new DomainException("A probability requires a positive sample size.");
        if (matching < 0 || matching > total) throw new DomainException("Matching count must fall inside the sample.");
        return NaturalRounding.RoundHalfUp(matching * (decimal)MarketConstants.ProbabilityBasisPoints / total);
    }

    /// <summary>The published probability: never below 5% and never above 95%.</summary>
    public static int ClampBps(int rawBps) => Math.Clamp(rawBps, MinimumBps, MaximumBps);
}

/// <summary>The traded calendar month of one earthquake occurrence, and the boundaries derived from it.</summary>
public sealed record NaturalEarthquakePeriod(
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd,
    DateTimeOffset ExpectedResolutionAt,
    DateTimeOffset HistoryStart,
    DateTimeOffset HistoryEnd,
    int HistoryMonths)
{
    /// <summary>`202604` — the month token used in every identity string.</summary>
    public string MonthToken => PeriodStart.ToString("yyyyMM", CultureInfo.InvariantCulture);
}

public static class NaturalEarthquakePlanner
{
    public const string AutomationKeyPrefix = "natural-earthquake:v1";
    public const int DefaultHistoryMonths = 24;
    public static readonly TimeSpan DefaultFinalSettlementDelay = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultCreationGrace = TimeSpan.FromHours(6);
    public static readonly decimal DefaultMinimumMagnitude = 3.0m;

    public static IReadOnlyList<NaturalEarthquakeMarketKind> Kinds { get; } =
        [NaturalEarthquakeMarketKind.MaximumMagnitude, NaturalEarthquakeMarketKind.EarthquakeCount];

    public static DateTimeOffset MonthStart(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>
    /// Describes the month that contains <paramref name="now"/>. The history window ends where the traded period
    /// begins, so only fully completed months can influence a threshold.
    /// </summary>
    public static NaturalEarthquakePeriod Describe(DateTimeOffset now, TimeSpan finalSettlementDelay, int historyMonths)
    {
        var months = historyMonths < 1 ? DefaultHistoryMonths : historyMonths;
        var delay = finalSettlementDelay <= TimeSpan.Zero ? DefaultFinalSettlementDelay : finalSettlementDelay;
        var periodStart = MonthStart(now);
        var periodEnd = periodStart.AddMonths(1);
        return new NaturalEarthquakePeriod(periodStart, periodEnd, periodEnd + delay, periodStart.AddMonths(-months),
            periodStart, months);
    }

    /// <summary>
    /// The current month, but only while it is still inside the creation grace. A month whose first hours have already
    /// passed unobserved must not open: quakes that already happened would otherwise be traded as if unknown.
    /// </summary>
    public static NaturalEarthquakePeriod? TryPlanCurrent(DateTimeOffset now, TimeSpan creationGrace,
        TimeSpan finalSettlementDelay, int historyMonths)
    {
        var grace = creationGrace <= TimeSpan.Zero ? DefaultCreationGrace : creationGrace;
        var period = Describe(now, finalSettlementDelay, historyMonths);
        return now.ToUniversalTime() < period.PeriodStart + grace ? period : null;
    }

    /// <summary>The calendar months of the history window, oldest first.</summary>
    public static IReadOnlyList<DateTimeOffset> HistoryMonthStarts(NaturalEarthquakePeriod period)
    {
        var months = new List<DateTimeOffset>(period.HistoryMonths);
        for (var offset = 0; offset < period.HistoryMonths; offset++) months.Add(period.HistoryStart.AddMonths(offset));
        return months;
    }

    public static string KindToken(NaturalEarthquakeMarketKind kind) => kind switch
    {
        NaturalEarthquakeMarketKind.MaximumMagnitude => "magnitude",
        NaturalEarthquakeMarketKind.EarthquakeCount => "count",
        _ => throw new DomainException("Unknown earthquake market kind.")
    };

    /// <summary>The stable per-market automation identity. Never reused, never rewritten.</summary>
    public static string AutomationKey(string provider, string countryCode, DateTimeOffset periodStart,
        NaturalEarthquakeMarketKind kind) =>
        $"{AutomationKeyPrefix}:{NaturalIdentity.Token(provider)}:{NaturalIdentity.Token(countryCode)}:" +
        $"{periodStart.ToUniversalTime().ToString("yyyyMM", CultureInfo.InvariantCulture)}:{KindToken(kind)}";

    /// <summary>The value stored in <c>Market.SourceSymbol</c>, bounded by its 32-character column.</summary>
    public static string OccurrenceKey(string countryCode, DateTimeOffset periodStart) =>
        $"{NaturalIdentity.Token(countryCode)}-{periodStart.ToUniversalTime().ToString("yyyyMM", CultureInfo.InvariantCulture)}";

    public static string EventSlug(string provider, string countryCode, DateTimeOffset periodStart) =>
        $"natural-eq-{NaturalIdentity.Token(provider)}-{OccurrenceKey(countryCode, periodStart)}";

    public static string MarketSlug(string provider, string countryCode, DateTimeOffset periodStart,
        NaturalEarthquakeMarketKind kind) =>
        $"{EventSlug(provider, countryCode, periodStart)}-{KindToken(kind)}";

    public static string SeriesKey(string provider, string countryCode) =>
        $"natural-earthquake:{NaturalIdentity.Token(provider)}:{NaturalIdentity.Token(countryCode).ToUpperInvariant()}";
}

/// <summary>The two thresholds and the probabilities implied by one 24-month history.</summary>
public sealed record NaturalEarthquakeThresholds(
    int CalculatedMagnitude,
    int MagnitudeRawProbabilityBps,
    int MagnitudeBaseProbabilityBps,
    int CalculatedCount,
    int CountRawProbabilityBps,
    int CountBaseProbabilityBps)
{
    /// <summary>
    /// Derives both thresholds from the monthly series. The threshold is the rounded median, and the probability is
    /// the share of months that would have satisfied it — never a default 50%.
    /// <para>
    /// Returns null when either median rounds below 1. A country whose recent history holds no qualifying quake in
    /// most months would otherwise publish a "magnitude 0 or higher" question that is true by construction, and the
    /// clamped 5% probability attached to it would be actively misleading. Such a country is skipped instead.
    /// </para>
    /// </summary>
    public static NaturalEarthquakeThresholds? FromHistory(
        IReadOnlyList<decimal> monthlyMaximumMagnitudes,
        IReadOnlyList<int> monthlyCounts)
    {
        if (monthlyMaximumMagnitudes.Count == 0 || monthlyMaximumMagnitudes.Count != monthlyCounts.Count)
            throw new DomainException("Earthquake history series must be non-empty and aligned.");

        var magnitude = NaturalRounding.RoundHalfUp(NaturalStatistics.Median(monthlyMaximumMagnitudes));
        var count = NaturalRounding.RoundHalfUp(NaturalStatistics.Median(monthlyCounts.Select(value => (decimal)value).ToArray()));
        if (magnitude < 1 || count < 1) return null;

        var magnitudeMatches = monthlyMaximumMagnitudes.Count(value => value >= magnitude);
        var magnitudeRaw = NaturalProbability.RawBps(magnitudeMatches, monthlyMaximumMagnitudes.Count);
        var countMatches = monthlyCounts.Count(value => value >= count);
        var countRaw = NaturalProbability.RawBps(countMatches, monthlyCounts.Count);
        return new NaturalEarthquakeThresholds(magnitude, magnitudeRaw, NaturalProbability.ClampBps(magnitudeRaw),
            count, countRaw, NaturalProbability.ClampBps(countRaw));
    }
}

/// <summary>Decides the two earthquake answers from the confirmed full-period reading.</summary>
public static class NaturalEarthquakeResolver
{
    public static bool MagnitudeYes(decimal observedMaximumMagnitude, int calculatedMagnitude) =>
        observedMaximumMagnitude >= calculatedMagnitude;

    public static bool CountYes(int observedCount, int calculatedCount) => observedCount >= calculatedCount;
}

/// <summary>The traded local day of one weather occurrence, and the boundaries derived from it.</summary>
public sealed record NaturalWeatherWindow(
    DateOnly TargetDate,
    DateTimeOffset OpensAt,
    DateTimeOffset TradingClosesAt,
    DateTimeOffset ClosesAt,
    DateTimeOffset ExpectedResolutionAt);

public static class NaturalWeatherPlanner
{
    public const string AutomationKeyPrefix = "natural-weather:v1";
    public const string DefaultEnsembleModel = "gfs_seamless";
    public const string DefaultCellSelection = "land";
    public const string TemperatureUnit = "celsius";
    public const int DefaultMinimumEnsembleMembers = 10;
    public static readonly TimeOnly DefaultCreationTimeLocal = new(12, 0);
    public static readonly TimeSpan DefaultBettingCloseBuffer = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultSettlementDelay = TimeSpan.FromHours(6);
    public static readonly TimeSpan DefaultMinimumLead = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultSettlementRetryInterval = TimeSpan.FromHours(1);
    public const int DefaultSettlementMaximumRetries = 24;

    public static IReadOnlyList<NaturalWeatherMarketKind> Kinds { get; } =
        [NaturalWeatherMarketKind.MaximumTemperature, NaturalWeatherMarketKind.MinimumTemperature];

    /// <summary>
    /// The local calendar day a market may currently be created for, or null when the city is outside its creation
    /// window. Markets are never created for a day that has already started, and never with less trading time than the
    /// configured minimum lead.
    /// </summary>
    public static NaturalWeatherWindow? TryPlanNextDay(
        TimeZoneInfo zone,
        DateTimeOffset now,
        TimeOnly creationTimeLocal,
        TimeSpan bettingCloseBuffer,
        TimeSpan settlementDelay,
        TimeSpan minimumLead)
    {
        var buffer = bettingCloseBuffer < TimeSpan.Zero ? DefaultBettingCloseBuffer : bettingCloseBuffer;
        var delay = settlementDelay <= TimeSpan.Zero ? DefaultSettlementDelay : settlementDelay;
        var lead = minimumLead <= TimeSpan.Zero ? DefaultMinimumLead : minimumLead;
        var utcNow = now.ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        if (TimeOnly.FromDateTime(local.DateTime) < creationTimeLocal) return null;

        var targetDate = DateOnly.FromDateTime(local.DateTime).AddDays(1);
        return Describe(zone, targetDate, utcNow, buffer, delay) is { } window && window.TradingClosesAt - utcNow >= lead
            ? window
            : null;
    }

    /// <summary>The boundaries of one target date, or null when the day has already started.</summary>
    public static NaturalWeatherWindow? Describe(
        TimeZoneInfo zone,
        DateOnly targetDate,
        DateTimeOffset now,
        TimeSpan bettingCloseBuffer,
        TimeSpan settlementDelay)
    {
        var utcNow = now.ToUniversalTime();
        var dayStart = NaturalTimeZone.LocalDayStartUtc(zone, targetDate);
        var dayEnd = NaturalTimeZone.LocalDayStartUtc(zone, targetDate.AddDays(1));
        if (utcNow >= dayStart) return null;
        var tradingClosesAt = dayStart - bettingCloseBuffer;
        if (tradingClosesAt <= utcNow) return null;
        return new NaturalWeatherWindow(targetDate, utcNow, tradingClosesAt, dayEnd, dayEnd + settlementDelay);
    }

    /// <summary>Settlement may only read the provider once the delay after the local day has elapsed.</summary>
    public static DateTimeOffset SettlementDueAt(DateTimeOffset localDayEnd, TimeSpan settlementDelay) =>
        localDayEnd.ToUniversalTime() + (settlementDelay <= TimeSpan.Zero ? DefaultSettlementDelay : settlementDelay);

    public static string KindToken(NaturalWeatherMarketKind kind) => kind switch
    {
        NaturalWeatherMarketKind.MaximumTemperature => "max",
        NaturalWeatherMarketKind.MinimumTemperature => "min",
        _ => throw new DomainException("Unknown weather market kind.")
    };

    public static string AutomationKey(string provider, string cityCode, DateOnly targetDate, NaturalWeatherMarketKind kind) =>
        $"{AutomationKeyPrefix}:{NaturalIdentity.Token(provider)}:{NaturalIdentity.Token(cityCode)}:" +
        $"{targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{KindToken(kind)}";

    public static string OccurrenceKey(string cityCode, DateOnly targetDate) =>
        $"{NaturalIdentity.Token(cityCode)}-{targetDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";

    public static string EventSlug(string provider, string cityCode, DateOnly targetDate) =>
        $"natural-wx-{NaturalIdentity.Token(provider)}-{OccurrenceKey(cityCode, targetDate)}";

    public static string MarketSlug(string provider, string cityCode, DateOnly targetDate, NaturalWeatherMarketKind kind) =>
        $"{EventSlug(provider, cityCode, targetDate)}-{KindToken(kind)}";

    public static string SeriesKey(string provider, string cityCode) =>
        $"natural-weather:{NaturalIdentity.Token(provider)}:{NaturalIdentity.Token(cityCode)}";
}

/// <summary>One ensemble member's daily extremes. A member missing either value is not counted as valid.</summary>
public sealed record NaturalEnsembleMember(string Name, decimal? MaximumCelsius, decimal? MinimumCelsius)
{
    public bool IsValid =>
        MaximumCelsius is { } maximum &&
        MinimumCelsius is { } minimum &&
        maximum is >= NaturalMarketLimits.MinimumTemperatureCelsius and <= NaturalMarketLimits.MaximumTemperatureCelsius &&
        minimum is >= NaturalMarketLimits.MinimumTemperatureCelsius and <= NaturalMarketLimits.MaximumTemperatureCelsius &&
        minimum <= maximum;
}

/// <summary>The two ensemble probabilities of one weather occurrence.</summary>
public sealed record NaturalWeatherProbabilities(
    int ValidMembers,
    int MaximumRawBps,
    int MaximumBaseBps,
    int MinimumRawBps,
    int MinimumBaseBps)
{
    /// <summary>
    /// Counts the members that satisfy each threshold. `gte` for the maximum question and `lte` for the minimum
    /// question, matching how the two markets resolve.
    /// </summary>
    public static NaturalWeatherProbabilities FromEnsemble(
        IReadOnlyList<NaturalEnsembleMember> members,
        int maximumThresholdCelsius,
        int minimumThresholdCelsius)
    {
        var valid = members.Where(member => member.IsValid).ToArray();
        if (valid.Length == 0) throw new DomainException("An ensemble probability requires at least one valid member.");
        var maximumMatches = valid.Count(member => member.MaximumCelsius!.Value >= maximumThresholdCelsius);
        var minimumMatches = valid.Count(member => member.MinimumCelsius!.Value <= minimumThresholdCelsius);
        var maximumRaw = NaturalProbability.RawBps(maximumMatches, valid.Length);
        var minimumRaw = NaturalProbability.RawBps(minimumMatches, valid.Length);
        return new NaturalWeatherProbabilities(valid.Length, maximumRaw, NaturalProbability.ClampBps(maximumRaw),
            minimumRaw, NaturalProbability.ClampBps(minimumRaw));
    }

    /// <summary>
    /// The declared fallback when the ensemble is unavailable. It is deliberately an even split and is recorded as a
    /// fallback, so it can never be mistaken for an observed ensemble probability.
    /// </summary>
    public static NaturalWeatherProbabilities Fallback() =>
        new(0, MarketConstants.ProbabilityBasisPoints / 2, MarketConstants.ProbabilityBasisPoints / 2,
            MarketConstants.ProbabilityBasisPoints / 2, MarketConstants.ProbabilityBasisPoints / 2);
}

/// <summary>Decides the two temperature answers from the confirmed settlement reading.</summary>
public static class NaturalWeatherResolver
{
    /// <summary>The actual reading is compared unrounded; only the threshold was ever rounded.</summary>
    public static bool MaximumYes(decimal actualMaximumCelsius, int maximumThresholdCelsius) =>
        actualMaximumCelsius >= maximumThresholdCelsius;

    public static bool MinimumYes(decimal actualMinimumCelsius, int minimumThresholdCelsius) =>
        actualMinimumCelsius <= minimumThresholdCelsius;
}

/// <summary>
/// Local calendar arithmetic for city time zones. Daylight-saving transitions are resolved explicitly, because a
/// guessed instant would silently move the traded day by an hour.
/// </summary>
public static class NaturalTimeZone
{
    public static TimeZoneInfo Resolve(string timeZoneId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (TimeZoneNotFoundException) { throw new DomainException($"Time zone {timeZoneId} is not available on this host."); }
        catch (InvalidTimeZoneException) { throw new DomainException($"Time zone {timeZoneId} is not usable."); }
    }

    /// <summary>
    /// The first UTC instant of a local calendar date. When local midnight does not exist because the clock jumped
    /// forward, the first instant that does exist on that date is used instead.
    /// </summary>
    public static DateTimeOffset LocalDayStartUtc(TimeZoneInfo zone, DateOnly date)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        if (!zone.IsInvalidTime(midnight)) return ToUtc(zone, midnight);
        for (var minutes = 1; minutes <= 24 * 60; minutes++)
        {
            var candidate = midnight.AddMinutes(minutes);
            if (DateOnly.FromDateTime(candidate) != date) break;
            if (!zone.IsInvalidTime(candidate)) return ToUtc(zone, candidate);
        }

        throw new DomainException($"No valid local instant exists on {date:yyyy-MM-dd} in {zone.Id}.");
    }

    /// <summary>
    /// Converts an unambiguous local reading to UTC. An ambiguous reading — the hour a clock repeats when it falls
    /// back — resolves to its first occurrence, so a day still starts at the earliest instant showing that wall clock.
    /// </summary>
    private static DateTimeOffset ToUtc(TimeZoneInfo zone, DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var offset = zone.IsAmbiguousTime(unspecified)
            ? zone.GetAmbiguousTimeOffsets(unspecified).Max()
            : zone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }
}

/// <summary>Identity token normalisation shared by both natural families.</summary>
internal static class NaturalIdentity
{
    public static string Token(string? value)
    {
        var text = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (text.Length == 0) throw new DomainException("Natural-market identity part must not be empty.");
        return string.Concat(text.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-'));
    }
}

/// <summary>
/// Authored copy for natural markets. Titles and rules are generated from the structured facts, and the English
/// question required by the product specification is stored verbatim inside the rules for audit.
/// </summary>
public static class NaturalMarketCopy
{
    public const string CategorySlug = "natural";
    public const string CategoryTitleRu = "Природа";
    public const string CategoryTitleEn = "Natural";

    private static readonly string[] RussianMonthsNominative =
        ["январь", "февраль", "март", "апрель", "май", "июнь", "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь"];

    private static readonly string[] RussianMonthsPrepositional =
        ["январе", "феврале", "марте", "апреле", "мае", "июне", "июле", "августе", "сентябре", "октябре", "ноябре", "декабре"];

    private static readonly string[] RussianMonthsGenitive =
        ["января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря"];

    public static string OutcomeTitle(bool yes) => yes ? "Да" : "Нет";

    public static string EnglishMonthYear(DateTimeOffset periodStart)
    {
        var utc = periodStart.ToUniversalTime();
        return $"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(utc.Month)} {utc.Year.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string RussianMonthYearPrepositional(DateTimeOffset periodStart)
    {
        var utc = periodStart.ToUniversalTime();
        return $"{RussianMonthsPrepositional[utc.Month - 1]} {utc.Year.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string RussianMonthYearNominative(DateTimeOffset periodStart)
    {
        var utc = periodStart.ToUniversalTime();
        return $"{RussianMonthsNominative[utc.Month - 1]} {utc.Year.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string EnglishFullDate(DateOnly date) =>
        $"{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(date.Month)} " +
        $"{date.Day.ToString(CultureInfo.InvariantCulture)}, {date.Year.ToString(CultureInfo.InvariantCulture)}";

    public static string RussianFullDate(DateOnly date) =>
        $"{date.Day.ToString(CultureInfo.InvariantCulture)} {RussianMonthsGenitive[date.Month - 1]} " +
        $"{date.Year.ToString(CultureInfo.InvariantCulture)}";

    // ------------------------------------------------------------------ earthquakes

    /// <summary>The specification's English question, stored verbatim.</summary>
    public static string EarthquakeEnglishQuestion(NaturalEarthquakeMarketKind kind, string countryNameEn,
        DateTimeOffset periodStart, int threshold) => kind switch
    {
        NaturalEarthquakeMarketKind.MaximumMagnitude =>
            $"Will an earthquake of magnitude {threshold.ToString(CultureInfo.InvariantCulture)} or higher occur in {countryNameEn} in {EnglishMonthYear(periodStart)}?",
        NaturalEarthquakeMarketKind.EarthquakeCount =>
            $"Will {threshold.ToString(CultureInfo.InvariantCulture)} or more earthquakes occur in {countryNameEn} in {EnglishMonthYear(periodStart)}?",
        _ => throw new DomainException("Unknown earthquake market kind.")
    };

    public static string EarthquakeEventTitle(string countryLocativeRu, DateTimeOffset periodStart) =>
        Bounded($"Землетрясения {countryLocativeRu} — {RussianMonthYearNominative(periodStart)}");

    public static string EarthquakeEventDescription(string countryLocativeRu, DateTimeOffset periodStart,
        int calculatedMagnitude, int calculatedCount, decimal minimumMagnitude) =>
        $"Два независимых рынка по землетрясениям {countryLocativeRu} за {RussianMonthYearNominative(periodStart)}: " +
        $"максимальная магнитуда от {calculatedMagnitude.ToString(CultureInfo.InvariantCulture)} и " +
        $"количество событий от {calculatedCount.ToString(CultureInfo.InvariantCulture)} при магнитуде не ниже " +
        $"{FormatMagnitude(minimumMagnitude)}. Условия рассчитаны по истории и после публикации не меняются.";

    public static string EarthquakeMarketTitle(NaturalEarthquakeMarketKind kind, string countryLocativeRu,
        DateTimeOffset periodStart, int threshold) => Bounded(kind switch
    {
        NaturalEarthquakeMarketKind.MaximumMagnitude =>
            $"Произойдёт ли {countryLocativeRu} землетрясение магнитудой {threshold.ToString(CultureInfo.InvariantCulture)} или выше в {RussianMonthYearPrepositional(periodStart)}?",
        NaturalEarthquakeMarketKind.EarthquakeCount =>
            $"Произойдёт ли {countryLocativeRu} {threshold.ToString(CultureInfo.InvariantCulture)} или больше землетрясений в {RussianMonthYearPrepositional(periodStart)}?",
        _ => throw new DomainException("Unknown earthquake market kind.")
    });

    public static string EarthquakeMarketRules(NaturalEarthquakeMarketKind kind, string countryNameEn,
        string countryLocativeRu, DateTimeOffset periodStart, DateTimeOffset periodEnd,
        DateTimeOffset expectedResolutionAt, int threshold,
        decimal minimumMagnitude, int historyMonths, DateTimeOffset historyStart, DateTimeOffset historyEnd,
        int rawProbabilityBps, int baseProbabilityBps, NaturalThresholdSource thresholdSource, string geoVersion,
        string providerLabel)
    {
        var condition = kind == NaturalEarthquakeMarketKind.MaximumMagnitude
            ? $"«Да» побеждает, если хотя бы одно землетрясение магнитудой {threshold.ToString(CultureInfo.InvariantCulture)} или выше произойдёт {countryLocativeRu} в период с {RussianDateTime(periodStart)} до {RussianDateTime(periodEnd)} UTC."
            : $"«Да» побеждает, если {countryLocativeRu} произойдёт {threshold.ToString(CultureInfo.InvariantCulture)} или больше землетрясений магнитудой не ниже {FormatMagnitude(minimumMagnitude)} в период с {RussianDateTime(periodStart)} до {RussianDateTime(periodEnd)} UTC.";
        return string.Join('\n',
            condition,
            "Иначе побеждает «Нет».",
            $"Источник данных: {providerLabel}. Учитываются только события типа «earthquake» магнитудой не ниже {FormatMagnitude(minimumMagnitude)}.",
            $"Страна определяется по координатам эпицентра и границам стран из набора {geoVersion}; поле place источника не используется. События за пределами границ страны, включая морские, не учитываются.",
            "Каждое событие учитывается один раз по уникальному идентификатору источника.",
            $"Порог рассчитан как округлённая медиана {historyMonths.ToString(CultureInfo.InvariantCulture)} полностью завершённых календарных месяцев с {RussianDate(historyStart)} по {RussianDate(historyEnd.AddDays(-1))} ({ThresholdSourceRu(thresholdSource)}).",
            $"Исходная вероятность «Да» по истории: {FormatProbability(rawProbabilityBps)}; опубликованная вероятность после ограничения 5–95%: {FormatProbability(baseProbabilityBps)}. Порог, вероятность и формулировка после публикации не меняются.",
            $"Приём заявок открыт до {RussianDateTime(periodEnd)} UTC. Итоговая проверка полного периода выполняется не ранее {RussianDateTime(expectedResolutionAt)} UTC, после чего рынок рассчитывается.",
            "Досрочное выполнение условия фиксируется и публикуется, но выплата происходит только после итоговой проверки полного периода.",
            $"Исходная формулировка: {EarthquakeEnglishQuestion(kind, countryNameEn, periodStart, threshold)}");
    }

    // ------------------------------------------------------------------ weather

    public static string WeatherEnglishQuestion(NaturalWeatherMarketKind kind, string cityNameEn, DateOnly targetDate,
        int threshold) => kind switch
    {
        NaturalWeatherMarketKind.MaximumTemperature =>
            $"Will the maximum temperature in {cityNameEn} reach {threshold.ToString(CultureInfo.InvariantCulture)}°C or higher on {EnglishFullDate(targetDate)}?",
        NaturalWeatherMarketKind.MinimumTemperature =>
            $"Will the minimum temperature in {cityNameEn} fall to {threshold.ToString(CultureInfo.InvariantCulture)}°C or lower on {EnglishFullDate(targetDate)}?",
        _ => throw new DomainException("Unknown weather market kind.")
    };

    /// <summary>The specification's English event title, stored verbatim in the rules for audit.</summary>
    public static string WeatherEnglishEventTitle(string cityNameEn, DateOnly targetDate) =>
        $"{cityNameEn} Temperature — {EnglishFullDate(targetDate)}";

    public static string WeatherEventTitle(string cityLocativeRu, DateOnly targetDate) =>
        Bounded($"Температура {cityLocativeRu} — {RussianFullDate(targetDate)}");

    public static string WeatherEventDescription(string cityNameEn, string cityLocativeRu, DateOnly targetDate,
        int maximumThreshold, int minimumThreshold, string timeZoneId) =>
        $"Два независимых рынка по температуре {cityLocativeRu} за {RussianFullDate(targetDate)} по местному времени " +
        $"({timeZoneId}): максимум от {maximumThreshold.ToString(CultureInfo.InvariantCulture)} °C и минимум до " +
        $"{minimumThreshold.ToString(CultureInfo.InvariantCulture)} °C. Пороги рассчитаны по прогнозу и после публикации не меняются. " +
        $"Исходная формулировка: {WeatherEnglishEventTitle(cityNameEn, targetDate)}";

    public static string WeatherMarketTitle(NaturalWeatherMarketKind kind, string cityLocativeRu, DateOnly targetDate,
        int threshold) => Bounded(kind switch
    {
        NaturalWeatherMarketKind.MaximumTemperature =>
            $"Достигнет ли максимальная температура {cityLocativeRu} {threshold.ToString(CultureInfo.InvariantCulture)} °C или выше {RussianFullDate(targetDate)}?",
        NaturalWeatherMarketKind.MinimumTemperature =>
            $"Опустится ли минимальная температура {cityLocativeRu} до {threshold.ToString(CultureInfo.InvariantCulture)} °C или ниже {RussianFullDate(targetDate)}?",
        _ => throw new DomainException("Unknown weather market kind.")
    });

    public static string WeatherMarketRules(NaturalWeatherMarketKind kind, string cityNameEn, string cityLocativeRu,
        DateOnly targetDate, string timeZoneId, DateTimeOffset tradingClosesAt, DateTimeOffset expectedResolutionAt,
        int threshold, decimal forecast, decimal latitude, decimal longitude, decimal elevation, string cellSelection,
        string ensembleModel, int rawProbabilityBps, int baseProbabilityBps, NaturalProbabilitySource probabilitySource,
        int ensembleMembers, string? fallbackDetail, string providerLabel)
    {
        var comparison = kind == NaturalWeatherMarketKind.MaximumTemperature
            ? $"«Да» побеждает, если фактическая максимальная температура воздуха {cityLocativeRu} за {RussianFullDate(targetDate)} по местному времени ({timeZoneId}) окажется не ниже {threshold.ToString(CultureInfo.InvariantCulture)} °C."
            : $"«Да» побеждает, если фактическая минимальная температура воздуха {cityLocativeRu} за {RussianFullDate(targetDate)} по местному времени ({timeZoneId}) окажется не выше {threshold.ToString(CultureInfo.InvariantCulture)} °C.";
        var probabilityLine = probabilitySource == NaturalProbabilitySource.Ensemble
            ? $"Вероятность рассчитана по ансамблю {ensembleModel} ({ensembleMembers.ToString(CultureInfo.InvariantCulture)} валидных членов): исходная {FormatProbability(rawProbabilityBps)}, опубликованная после ограничения 5–95% — {FormatProbability(baseProbabilityBps)}."
            : $"Ансамбль {ensembleModel} был недоступен ({fallbackDetail}), поэтому опубликована резервная вероятность {FormatProbability(baseProbabilityBps)}. Это не ансамблевая оценка.";
        return string.Join('\n',
            comparison,
            "Иначе побеждает «Нет».",
            $"Порог получен округлением прогноза {FormatTemperature(forecast)} °C по правилу «половина вверх» и после публикации не меняется.",
            "Фактическая температура при расчёте не округляется: 33,9 °C не считается достижением порога 34 °C.",
            probabilityLine,
            $"Источник данных: {providerLabel}. Точка наблюдения: {FormatCoordinate(latitude)}, {FormatCoordinate(longitude)}, высота {FormatTemperature(elevation)} м, выбор ячейки {cellSelection}, единицы — градусы Цельсия.",
            $"Приём заявок прекращается {RussianDateTime(tradingClosesAt)} UTC, до начала целевых суток по местному времени города.",
            $"Расчёт выполняется не ранее {RussianDateTime(expectedResolutionAt)} UTC по итоговым данным за целевые сутки.",
            $"Исходная формулировка: {WeatherEnglishQuestion(kind, cityNameEn, targetDate, threshold)}");
    }

    // ------------------------------------------------------------------ formatting

    public static string FormatMagnitude(decimal value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    public static string FormatTemperature(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatCoordinate(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static string FormatProbability(int bps) =>
        (bps / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public static string RussianDate(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        return RussianFullDate(DateOnly.FromDateTime(utc.DateTime));
    }

    public static string RussianDateTime(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        return $"{RussianDate(utc)} {utc:HH\\:mm}";
    }

    private static string ThresholdSourceRu(NaturalThresholdSource source) => source switch
    {
        NaturalThresholdSource.History => "по данным источника",
        NaturalThresholdSource.LastKnownGood => "источник был недоступен, использован последний успешный расчёт для этой страны",
        NaturalThresholdSource.Default => "источник был недоступен и предыдущего расчёта не было, использовано резервное значение",
        _ => throw new DomainException("Unknown threshold source.")
    };

    private static string Bounded(string value) => value.Length <= 200 ? value : value[..200].TrimEnd();
}
