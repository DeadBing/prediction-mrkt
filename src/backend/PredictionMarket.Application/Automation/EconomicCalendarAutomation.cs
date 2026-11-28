using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

/// <summary>One calendar entry exactly as the provider reported it, with the publish instant already in UTC.</summary>
public sealed record EconomicCalendarEntry(
    string ExternalId,
    string EventName,
    string Currency,
    string Impact,
    DateTimeOffset PublishTime,
    string? ForecastRaw,
    string? PreviousRaw,
    string? ActualRaw);

/// <summary>
/// Provider result. A failure never carries entries, so a caller cannot accidentally act on partial data.
/// </summary>
public sealed record EconomicCalendarFetchResult(
    IReadOnlyList<EconomicCalendarEntry>? Entries,
    string? SourceUrl,
    string? VerificationSourceUrl,
    string? RetryableError,
    /// <summary>Rows the provider returned that could not be read. They never become markets and are reported.</summary>
    int UnreadableRows = 0)
{
    public bool IsAvailable => Entries is not null;

    public static EconomicCalendarFetchResult Available(
        IReadOnlyList<EconomicCalendarEntry> entries,
        string? sourceUrl,
        string? verificationSourceUrl = null,
        int unreadableRows = 0) =>
        new(entries, sourceUrl, verificationSourceUrl, null, unreadableRows);

    public static EconomicCalendarFetchResult Retryable(string error) =>
        new(null, null, null, string.IsNullOrWhiteSpace(error) ? "Economic calendar provider is unavailable." : error.Trim());
}

/// <summary>The provider clock. ForexFactory pages are addressed and rendered in America/New_York.</summary>
public static class EconomicCalendarClock
{
    /// <summary>Turn the calendar day recorded by the scraper into the publisher's public archive page.</summary>
    public static string? PublicEvidenceUrl(string? source, string? externalId)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            !uri.AbsolutePath.EndsWith("/api/forex/daily", StringComparison.OrdinalIgnoreCase)) return source;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (!DateOnly.TryParseExact($"{query["year"]}-{query["month"]}-{query["day"]}", "yyyy-M-d",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        var day = date.ToString("MMMd.yyyy", CultureInfo.InvariantCulture).ToLowerInvariant();
        var detail = !string.IsNullOrEmpty(externalId) && externalId.All(char.IsAsciiDigit) ? $"#detail={externalId}" : "";
        return $"https://www.forexfactory.com/calendar?day={day}{detail}";
    }

    public static TimeZoneInfo ProviderTimeZone { get; } = ResolveProviderTimeZone();

    /// <summary>The provider calendar date that contains the given UTC instant.</summary>
    public static DateOnly ToProviderDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant.ToUniversalTime(), ProviderTimeZone).DateTime);

    /// <summary>
    /// Converts a provider-local wall-clock reading to UTC. Fails for a non-existent instant inside the
    /// spring-forward gap and for an ambiguous instant inside the fall-back overlap, because neither maps to a
    /// single UTC instant and guessing would silently move a release by an hour.
    /// </summary>
    public static bool TryToUtc(DateTime providerLocal, out DateTimeOffset utc)
    {
        utc = default;
        if (providerLocal.Kind == DateTimeKind.Utc) return false;
        var unspecified = DateTime.SpecifyKind(providerLocal, DateTimeKind.Unspecified);
        if (ProviderTimeZone.IsInvalidTime(unspecified) || ProviderTimeZone.IsAmbiguousTime(unspecified)) return false;
        var offset = ProviderTimeZone.GetUtcOffset(unspecified);
        utc = new DateTimeOffset(unspecified, offset).ToUniversalTime();
        return true;
    }

    private static TimeZoneInfo ResolveProviderTimeZone()
    {
        foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        throw new InvalidOperationException("The America/New_York time zone is required to read the economic calendar.");
    }
}

/// <summary>Normalises a provider value string into a comparable number, or reports it as unusable.</summary>
public static class EconomicValueParser
{
    public static bool TryParse(string? raw, out decimal value)
    {
        value = 0m;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Equals("n/a", StringComparison.OrdinalIgnoreCase) || text.Equals("na", StringComparison.OrdinalIgnoreCase)) return false;

        var multiplier = 1m;
        if (text.EndsWith('%')) text = text[..^1].TrimEnd();
        else
        {
            var suffix = char.ToUpperInvariant(text[^1]);
            var factor = suffix switch { 'K' => 1_000m, 'M' => 1_000_000m, 'B' => 1_000_000_000m, 'T' => 1_000_000_000_000m, _ => 0m };
            if (factor != 0m)
            {
                multiplier = factor;
                text = text[..^1].TrimEnd();
            }
        }

        if (text.Length == 0) return false;
        if (text[0] == '+')
        {
            text = text[1..];
            if (text.Length == 0 || text[0] is '+' or '-') return false;
        }
        if (!TryStripThousandsSeparators(text, out text)) return false;
        if (!IsPlainDecimal(text)) return false;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsed))
            return false;

        // Decimal.TryParse may round an over-precise reading. Numeric(38,18) may also round or reject a
        // value that fits in Decimal. Only store values whose significant digits survive both boundaries.
        var digits = text.TrimStart('-').Split('.');
        var whole = digits[0].TrimStart('0');
        var fraction = digits.Length == 2 ? digits[1].TrimEnd('0') : "";
        var canonical = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
        if (Math.Abs(parsed).ToString("0.############################", CultureInfo.InvariantCulture) != canonical)
            return false;
        decimal scaled;
        try { scaled = parsed * multiplier; }
        catch (OverflowException) { return false; }
        if (Math.Abs(scaled) >= 100_000_000_000_000_000_000m || decimal.Round(scaled, 18) != scaled)
            return false;
        value = scaled;
        return true;
    }

    /// <summary>
    /// Removes thousands separators only when they group the integer part exactly: `1,234` and `12,345.6` are read,
    /// while `1,2`, `1,,234` and `,123` are rejected. Stripping every comma would silently turn a decimal comma or a
    /// malformed reading into a different number, and that number could decide a payout.
    /// </summary>
    private static bool TryStripThousandsSeparators(string text, out string normalized)
    {
        normalized = text;
        if (!text.Contains(',', StringComparison.Ordinal)) return true;

        var sign = text.StartsWith('-') ? "-" : string.Empty;
        var body = sign.Length == 0 ? text : text[1..];
        var separatorIndex = body.IndexOf('.', StringComparison.Ordinal);
        var integerPart = separatorIndex < 0 ? body : body[..separatorIndex];
        var fractionPart = separatorIndex < 0 ? string.Empty : body[separatorIndex..];
        if (fractionPart.Contains(',', StringComparison.Ordinal)) return false;

        var groups = integerPart.Split(',');
        if (groups.Length < 2) return false;
        if (groups[0].Length is < 1 or > 3 || !groups[0].All(char.IsAsciiDigit)) return false;
        foreach (var group in groups.Skip(1))
            if (group.Length != 3 || !group.All(char.IsAsciiDigit)) return false;

        normalized = sign + string.Concat(groups) + fractionPart;
        return true;
    }

    private static bool IsPlainDecimal(string text)
    {
        var index = 0;
        if (text[index] is '-') index++;
        var digits = 0;
        var separators = 0;
        for (; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsAsciiDigit(character)) { digits++; continue; }
            if (character == '.' && separators == 0) { separators++; continue; }
            return false;
        }

        return digits > 0;
    }
}

/// <summary>Country and impact filters. Anything outside the allow-lists is ignored, never stored.</summary>
public static class EconomicCalendarFilter
{
    private static readonly Dictionary<string, EconomicReleaseCountry> CountriesByCurrency = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = EconomicReleaseCountry.US,
        ["EUR"] = EconomicReleaseCountry.EU,
        ["JPY"] = EconomicReleaseCountry.JP,
        ["GBP"] = EconomicReleaseCountry.GB,
        ["CNY"] = EconomicReleaseCountry.CN,
        ["CAD"] = EconomicReleaseCountry.CA,
        ["AUD"] = EconomicReleaseCountry.AU,
        ["CHF"] = EconomicReleaseCountry.CH
    };

    public static bool TryMapCurrency(string? currency, out EconomicReleaseCountry country)
    {
        country = default;
        var text = currency?.Trim();
        return !string.IsNullOrEmpty(text) && CountriesByCurrency.TryGetValue(text, out country);
    }

    public static bool IsHighImpact(string? impact) =>
        impact?.Trim().Equals("high", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The calendar is an English-language source; a non-Latin name means the reading is not trustworthy.</summary>
    public static bool IsEnglishEventName(string? eventName)
    {
        var text = eventName?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > Domain.Automation.EconomicRelease.MaximumEventNameLength) return false;
        if (text.Equals("n/a", StringComparison.OrdinalIgnoreCase)) return false;
        var letters = 0;
        foreach (var character in text)
        {
            if (char.IsLetter(character))
            {
                if (!char.IsAsciiLetter(character)) return false;
                letters++;
            }
        }

        return letters > 0;
    }
}

/// <summary>Name-based, deliberately conservative classification used only to pick a probability table.</summary>
public static class EconomicReleaseClassifier
{
    private static readonly string[] RateDecisionMarkers =
    [
        "rate decision", "interest rate", "cash rate", "official bank rate", "bank rate",
        "federal funds rate", "main refinancing rate", "deposit facility rate", "policy rate",
        "official cash rate", "monetary policy rate", "loan prime rate", "libor rate", "policy balance rate"
    ];

    public static EconomicReleaseEventType Classify(string? eventName)
    {
        var text = eventName?.Trim().ToLowerInvariant() ?? string.Empty;
        if (text.Length == 0) return EconomicReleaseEventType.Other;
        if (RateDecisionMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal)))
            return EconomicReleaseEventType.RateDecision;
        if (text.Contains("cpi", StringComparison.Ordinal) && text.Contains("y/y", StringComparison.Ordinal))
            return EconomicReleaseEventType.InflationCpiYoY;
        if (text.Contains("unemployment rate", StringComparison.Ordinal))
            return EconomicReleaseEventType.UnemploymentRate;
        return EconomicReleaseEventType.Other;
    }
}

/// <summary>Initial probability of each variant, in basis points. Always sums to 10 000.</summary>
public sealed record EconomicReleaseProbabilities(int IncreaseBps, int DecreaseBps, int UnchangedBps)
{
    public int ForVariant(EconomicReleaseVariant variant) => variant switch
    {
        EconomicReleaseVariant.Increase => IncreaseBps,
        EconomicReleaseVariant.Decrease => DecreaseBps,
        EconomicReleaseVariant.Unchanged => UnchangedBps,
        _ => throw new DomainException("Unknown economic-release variant.")
    };

    public static EconomicReleaseProbabilities Resolve(EconomicReleaseEventType eventType, decimal forecast, decimal previous)
    {
        var comparison = forecast.CompareTo(previous);
        return eventType switch
        {
            EconomicReleaseEventType.RateDecision => comparison switch
            {
                0 => new EconomicReleaseProbabilities(500, 500, 9_000),
                > 0 => new EconomicReleaseProbabilities(8_500, 500, 1_000),
                _ => new EconomicReleaseProbabilities(500, 8_500, 1_000)
            },
            EconomicReleaseEventType.InflationCpiYoY or EconomicReleaseEventType.UnemploymentRate => comparison switch
            {
                0 => new EconomicReleaseProbabilities(2_750, 2_750, 4_500),
                > 0 => new EconomicReleaseProbabilities(6_000, 2_000, 2_000),
                _ => new EconomicReleaseProbabilities(2_000, 6_000, 2_000)
            },
            _ => comparison switch
            {
                0 => new EconomicReleaseProbabilities(2_500, 2_500, 5_000),
                > 0 => new EconomicReleaseProbabilities(6_000, 2_000, 2_000),
                _ => new EconomicReleaseProbabilities(2_000, 6_000, 2_000)
            }
        };
    }
}

/// <summary>Decides the realised direction from the actual value and the frozen previous value.</summary>
public static class EconomicReleaseResolver
{
    public static EconomicReleaseDirection Decide(decimal actual, decimal previous, decimal epsilon)
    {
        if (epsilon < 0) throw new DomainException("Epsilon must not be negative.");
        if (Math.Abs(actual - previous) < epsilon) return EconomicReleaseDirection.Unchanged;
        return actual.CompareTo(previous) switch
        {
            > 0 => EconomicReleaseDirection.Up,
            < 0 => EconomicReleaseDirection.Down,
            _ => EconomicReleaseDirection.Unchanged
        };
    }

    /// <summary>The single variant that pays out for a realised direction.</summary>
    public static EconomicReleaseVariant WinningVariant(EconomicReleaseDirection direction) => direction switch
    {
        EconomicReleaseDirection.Up => EconomicReleaseVariant.Increase,
        EconomicReleaseDirection.Down => EconomicReleaseVariant.Decrease,
        EconomicReleaseDirection.Unchanged => EconomicReleaseVariant.Unchanged,
        _ => throw new DomainException("Unknown economic-release direction.")
    };
}

/// <summary>Market boundaries derived from the publish instant.</summary>
public sealed record EconomicReleaseWindow(DateTimeOffset OpensAt, DateTimeOffset ClosesAt, DateTimeOffset ExpectedResolutionAt);

public static class EconomicReleasePlanner
{
    private const int MaximumSeriesKeyLength = 200;
    private const int SeriesKeyHashCharacters = 16;
    public static readonly TimeSpan DefaultBettingCutoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultMinimumLead = TimeSpan.FromMinutes(15);

    public const string AutomationKeyPrefix = "economic-release:v1";

    /// <summary>
    /// Plans the market window, or returns null when the release is too close to publication to create a market
    /// that could be traded meaningfully.
    /// </summary>
    public static EconomicReleaseWindow? TryPlan(DateTimeOffset publishTime, DateTimeOffset now, TimeSpan bettingCutoff, TimeSpan minimumLead)
    {
        if (bettingCutoff <= TimeSpan.Zero) bettingCutoff = DefaultBettingCutoff;
        if (minimumLead <= TimeSpan.Zero) minimumLead = DefaultMinimumLead;
        var publishUtc = publishTime.ToUniversalTime();
        var utcNow = now.ToUniversalTime();
        var closesAt = publishUtc - bettingCutoff;
        if (closesAt <= utcNow + minimumLead) return null;
        return new EconomicReleaseWindow(utcNow, closesAt, publishUtc);
    }

    public static DateTimeOffset ClosesAt(DateTimeOffset publishTime, TimeSpan bettingCutoff) =>
        publishTime.ToUniversalTime() - (bettingCutoff <= TimeSpan.Zero ? DefaultBettingCutoff : bettingCutoff);

    public static DateTimeOffset StallsAt(DateTimeOffset publishTime, TimeSpan stallAfter) =>
        publishTime.ToUniversalTime() + (stallAfter <= TimeSpan.Zero ? DefaultStallAfter : stallAfter);

    public static string AutomationKey(string provider, string externalId) =>
        $"{AutomationKeyPrefix}:{Normalize(provider)}:{Normalize(externalId)}";

    public static string EventSlug(string provider, string externalId) =>
        $"econ-{Normalize(provider)}-{Normalize(externalId)}";

    public static string MarketSlug(string provider, string externalId, EconomicReleaseVariant variant) =>
        $"{EventSlug(provider, externalId)}-{VariantSlug(variant)}";

    /// <summary>
    /// The recurring family of one indicator. The provider's release id is unique per occurrence, so this is the only
    /// way to relate this month's reading to the previous ones.
    /// </summary>
    public static string SeriesKey(string provider, EconomicReleaseCountry country, string eventName)
    {
        var indicator = new StringBuilder();
        foreach (var character in (eventName ?? string.Empty).Trim().ToLowerInvariant())
            indicator.Append(char.IsAsciiLetterOrDigit(character) ? character : '-');
        var normalized = indicator.ToString().Trim('-');
        while (normalized.Contains("--", StringComparison.Ordinal))
            normalized = normalized.Replace("--", "-", StringComparison.Ordinal);
        if (normalized.Length == 0) throw new DomainException("Economic release name cannot produce a series key.");
        var canonical = $"econ:{Normalize(provider)}:{country}:{normalized}";
        if (canonical.Length <= MaximumSeriesKeyLength) return canonical;

        // Keep short, already-published identities byte-for-byte stable. Only an overlong canonical identity is
        // shortened, and its suffix is derived from the complete value with an explicit, version-stable algorithm.
        // This prevents two 200-character indicator names with the same visible prefix from becoming one series.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant()[..SeriesKeyHashCharacters];
        var suffix = $"-sha256-{hash}";
        return canonical[..(MaximumSeriesKeyLength - suffix.Length)].TrimEnd('-') + suffix;
    }

    public static string VariantSlug(EconomicReleaseVariant variant) => variant switch
    {
        EconomicReleaseVariant.Increase => "increase",
        EconomicReleaseVariant.Decrease => "decrease",
        EconomicReleaseVariant.Unchanged => "unchanged",
        _ => throw new DomainException("Unknown economic-release variant.")
    };

    public static IReadOnlyList<EconomicReleaseVariant> Variants { get; } =
        [EconomicReleaseVariant.Increase, EconomicReleaseVariant.Decrease, EconomicReleaseVariant.Unchanged];

    private static string Normalize(string value)
    {
        var text = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (text.Length == 0) throw new DomainException("Economic-release identity part must not be empty.");
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
            builder.Append(char.IsAsciiLetterOrDigit(character) ? character : '-');
        return builder.ToString();
    }
}

/// <summary>Weekly full-refresh schedule: every Monday at 05:00 UTC.</summary>
public static class EconomicCalendarSyncSchedule
{
    public static readonly TimeSpan RefreshTimeOfDay = TimeSpan.FromHours(5);
    public const int DefaultHorizonDays = 28;

    /// <summary>The most recent Monday 05:00 UTC at or before <paramref name="now"/>.</summary>
    public static DateTimeOffset CurrentEpoch(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var daysSinceMonday = ((int)utc.DayOfWeek + 6) % 7;
        var candidate = new DateTimeOffset(utc.Date, TimeSpan.Zero).AddDays(-daysSinceMonday) + RefreshTimeOfDay;
        return candidate > utc ? candidate.AddDays(-7) : candidate;
    }

    /// <summary>Provider calendar dates covered by one full refresh, including today.</summary>
    public static IReadOnlyList<DateOnly> HorizonDates(DateTimeOffset now, int horizonDays) =>
        HorizonDates(EconomicCalendarClock.ToProviderDate(now), horizonDays);

    public static IReadOnlyList<DateOnly> HorizonDates(DateOnly start, int horizonDays)
    {
        var days = horizonDays < 1 ? DefaultHorizonDays : horizonDays;
        var dates = new List<DateOnly>(days);
        for (var offset = 0; offset < days; offset++) dates.Add(start.AddDays(offset));
        return dates;
    }
}

/// <summary>Authored bilingual copy for an economic-release market group.</summary>
public static class EconomicReleaseCopy
{
    private static readonly string[] RussianShortMonths =
        ["янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];

    /// <summary>`US PPI m/m` — the country code the requirement uses in front of the untranslated indicator name.</summary>
    public static string IndicatorLabel(EconomicReleaseCountry country, string eventName)
    {
        var name = eventName?.Trim() ?? string.Empty;
        var label = $"{country} {name}".Trim();
        return label.Length <= 120 ? label : label[..120].TrimEnd();
    }

    /// <summary>The requirement's English question, stored verbatim for audit.</summary>
    public static string EnglishQuestion(EconomicReleaseCountry country, string eventName, DateTimeOffset publishTime,
        string forecastRaw, decimal forecast, decimal previous)
    {
        var comparison = forecast >= previous ? "higher" : "lower";
        var date = publishTime.ToUniversalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        return $"Will {IndicatorLabel(country, eventName)}, released on {date}, be {comparison} than {forecastRaw}?";
    }

    public static string EventTitle(EconomicReleaseCountry country, string eventName, DateTimeOffset publishTime)
    {
        var title = $"{IndicatorLabel(country, eventName)} — публикация {RussianDate(publishTime)}";
        return title.Length <= 200 ? title : title[..200].TrimEnd();
    }

    public static string MarketTitle(EconomicReleaseVariant variant, EconomicReleaseCountry country, string eventName,
        DateTimeOffset publishTime, string previousRaw)
    {
        var movement = variant switch
        {
            EconomicReleaseVariant.Increase => "вырастет",
            EconomicReleaseVariant.Decrease => "снизится",
            EconomicReleaseVariant.Unchanged => "не изменится",
            _ => throw new DomainException("Unknown economic-release variant.")
        };
        var title = $"{IndicatorLabel(country, eventName)}, {RussianDate(publishTime)}: показатель {movement} относительно {previousRaw}?";
        return title.Length <= 200 ? title : title[..200].TrimEnd();
    }

    public static string MarketRules(EconomicReleaseVariant variant, EconomicReleaseCountry country, string eventName,
        DateTimeOffset publishTime, DateTimeOffset closesAt, string forecastRaw, decimal forecast,
        string previousRaw, decimal previous, decimal epsilon)
    {
        var label = IndicatorLabel(country, eventName);
        var movement = variant switch
        {
            EconomicReleaseVariant.Increase => "окажется строго выше",
            EconomicReleaseVariant.Decrease => "окажется строго ниже",
            EconomicReleaseVariant.Unchanged => "совпадёт с",
            _ => throw new DomainException("Unknown economic-release variant.")
        };
        return string.Join('\n',
            $"Показатель: {label}. Публикация {RussianDateTime(publishTime)} UTC.",
            $"«Да» побеждает, если фактическое значение {movement} зафиксированного предыдущего значения {previousRaw}. Иначе побеждает «Нет».",
            $"Результат определяется сравнением фактического значения с предыдущим значением {previousRaw}. Прогноз {forecastRaw} приведён только как контекст и в расчёте не участвует.",
            $"Предыдущее значение зафиксировано при создании рынка и не меняется, даже если источник пересмотрит его после публикации.",
            $"Разница меньше {FormatEpsilon(epsilon)} считается отсутствием изменения: в этом случае побеждает вариант «не изменится».",
            $"Приём заявок прекращается {RussianDateTime(closesAt)} UTC.",
            $"Ровно один из трёх вариантов (вырастет, снизится, не изменится) получает «Да».",
            $"Источник: экономический календарь ForexFactory. Исходная формулировка: {EnglishQuestion(country, eventName, publishTime, forecastRaw, forecast, previous)}");
    }

    public static string EventDescription(EconomicReleaseCountry country, string eventName, DateTimeOffset publishTime,
        string forecastRaw, decimal forecast, string previousRaw, decimal previous)
    {
        var english = EnglishQuestion(country, eventName, publishTime, forecastRaw, forecast, previous);
        return $"{english} Прогноз {forecastRaw}, предыдущее значение {previousRaw}. Рынки рассчитываются по сравнению факта с предыдущим значением.";
    }

    public static string OutcomeTitle(bool yes) => yes ? "Да" : "Нет";

    public static string RussianDate(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        return $"{utc.Day} {RussianShortMonths[utc.Month - 1]} {utc.Year}";
    }

    public static string RussianDateTime(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        return $"{RussianDate(utc)} {utc:HH\\:mm}";
    }

    private static string FormatEpsilon(decimal epsilon) =>
        epsilon.ToString("0.############################", CultureInfo.InvariantCulture);
}
