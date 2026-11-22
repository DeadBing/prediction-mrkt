using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Reads the economic calendar from a ForexFactoryScrapper instance.
/// <para>
/// Only <c>/api/forex/daily</c> is used. <c>/api/bundle</c> logs a failed day and still answers HTTP 200 with a
/// shortened list, which is indistinguishable from "no events that day"; one request per day keeps every failure
/// visible and retryable.
/// </para>
/// </summary>
public sealed class ForexFactoryCalendarProvider(HttpClient primaryClient, HttpClient verificationClient)
    : IEconomicCalendarProvider
{
    private const int MaximumResponseCharacters = 2_000_000;
    private const int MaximumEntriesPerDay = 500;

    public string Name => "forexfactory";

    public Task<EconomicCalendarFetchResult> FetchDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default) =>
        FetchSingleAsync(primaryClient, "primary", calendarDate, cancellationToken);

    public async Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default)
    {
        var primaryTask = FetchSingleAsync(primaryClient, "primary", calendarDate, cancellationToken);
        var verificationTask = FetchSingleAsync(verificationClient, "verification", calendarDate, cancellationToken);
        await Task.WhenAll(primaryTask, verificationTask);
        var primary = await primaryTask;
        var verification = await verificationTask;
        if (!primary.IsAvailable || !verification.IsAvailable)
        {
            var errors = new[] { primary.RetryableError, verification.RetryableError }
                .Where(error => !string.IsNullOrWhiteSpace(error));
            return EconomicCalendarFetchResult.Retryable(
                $"Economic calendar confirmations are unavailable: {string.Join(" ", errors)}");
        }

        var agreed = Intersect(primary.Entries!, verification.Entries!);
        return EconomicCalendarFetchResult.Available(agreed, primary.SourceUrl, verification.SourceUrl,
            primary.UnreadableRows + verification.UnreadableRows);
    }

    /// <summary>
    /// Keeps only entries both confirmations reported identically. A disagreement drops the entry rather than
    /// choosing a reading, so the caller simply retries instead of resolving on a value observed mid-revision.
    /// </summary>
    internal static IReadOnlyList<EconomicCalendarEntry> Intersect(
        IReadOnlyList<EconomicCalendarEntry> primary,
        IReadOnlyList<EconomicCalendarEntry> verification)
    {
        var verificationByExternalId = new Dictionary<string, EconomicCalendarEntry>(StringComparer.Ordinal);
        foreach (var entry in verification) verificationByExternalId[entry.ExternalId] = entry;

        var agreed = new List<EconomicCalendarEntry>(primary.Count);
        foreach (var entry in primary)
        {
            if (!verificationByExternalId.TryGetValue(entry.ExternalId, out var other)) continue;
            if (entry == other) agreed.Add(entry);
        }

        return agreed;
    }

    private static async Task<EconomicCalendarFetchResult> FetchSingleAsync(
        HttpClient client,
        string confirmationName,
        DateOnly calendarDate,
        CancellationToken cancellationToken)
    {
        var relativeUrl = BuildRelativeUrl(calendarDate);
        var sourceUrl = client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} returned retryable HTTP {(int)response.StatusCode}.");
            if (!response.IsSuccessStatusCode)
                return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} returned HTTP {(int)response.StatusCode} for {calendarDate:yyyy-MM-dd}.");
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (json.Length > MaximumResponseCharacters)
                return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} response exceeded the safety limit.");
            var entries = ParseDay(json, calendarDate);
            return entries.RetryableError is null
                ? EconomicCalendarFetchResult.Available(entries.Entries!, sourceUrl,
                    unreadableRows: entries.UnreadableRows)
                : EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName}: {entries.RetryableError}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} request failed: {exception.Message}");
        }
        catch (JsonException exception)
        {
            return EconomicCalendarFetchResult.Retryable($"Calendar {confirmationName} returned malformed JSON: {exception.Message}");
        }
    }

    internal static string BuildRelativeUrl(DateOnly calendarDate) =>
        $"api/forex/daily?day={calendarDate.Day.ToString(CultureInfo.InvariantCulture)}" +
        $"&month={calendarDate.Month.ToString(CultureInfo.InvariantCulture)}" +
        $"&year={calendarDate.Year.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Parses one day payload. A row that cannot be read unambiguously is dropped; a payload whose envelope is
    /// wrong is retryable, because that means the whole reading is untrustworthy.
    /// </summary>
    internal static EconomicCalendarFetchResult ParseDay(string json, DateOnly calendarDate)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && TryGetProperty(root, "error") is { } error)
            return EconomicCalendarFetchResult.Retryable($"provider reported an error for {calendarDate:yyyy-MM-dd}: {error}");

        JsonElement results;
        if (root.ValueKind == JsonValueKind.Array) results = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var wrapped) &&
                 wrapped.ValueKind == JsonValueKind.Array) results = wrapped;
        else return EconomicCalendarFetchResult.Retryable($"unexpected calendar payload shape for {calendarDate:yyyy-MM-dd}.");

        if (results.GetArrayLength() > MaximumEntriesPerDay)
            return EconomicCalendarFetchResult.Retryable($"calendar day {calendarDate:yyyy-MM-dd} returned an implausible number of entries.");

        var entries = new List<EconomicCalendarEntry>(results.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unreadableRows = 0;
        foreach (var row in results.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var externalId = TryGetProperty(row, "ID") ?? TryGetProperty(row, "id");
            var eventName = TryGetProperty(row, "Event") ?? TryGetProperty(row, "event");
            var currency = TryGetProperty(row, "Currency") ?? TryGetProperty(row, "currency");
            var impact = TryGetProperty(row, "Impact") ?? TryGetProperty(row, "impact");
            var time = TryGetProperty(row, "Time") ?? TryGetProperty(row, "time");
            if (externalId is null || eventName is null || currency is null || impact is null || time is null)
            {
                unreadableRows++;
                continue;
            }

            if (!TryParsePublishTime(time, out var publishTime))
            {
                // A row whose instant is missing, malformed, or inside a daylight-saving transition cannot be placed
                // on a timeline. It is dropped rather than guessed, which means no market is ever created from it.
                unreadableRows++;
                continue;
            }

            // The scraper occasionally leaks a neighbouring row into a requested page. Page identity is the New
            // York calendar date, not the UTC date (late New York rows are legitimately on the next UTC day).
            if (EconomicCalendarClock.ToProviderDate(publishTime) != calendarDate)
            {
                unreadableRows++;
                continue;
            }

            // Do this after validating the row so an out-of-day or malformed duplicate cannot mask the valid row.
            if (!seen.Add(externalId)) continue;

            entries.Add(new EconomicCalendarEntry(
                externalId,
                eventName,
                currency,
                impact,
                publishTime,
                Optional(TryGetProperty(row, "Forecast") ?? TryGetProperty(row, "forecast")),
                Optional(TryGetProperty(row, "Previous") ?? TryGetProperty(row, "previous")),
                Optional(TryGetProperty(row, "Actual") ?? TryGetProperty(row, "actual"))));
        }

        return EconomicCalendarFetchResult.Available(entries, null, null, unreadableRows);
    }

    /// <summary>
    /// The provider renders <c>dd/MM/yyyy HH:mm</c> in America/New_York with no offset attached, so the reading is
    /// localised explicitly. Anything else is unusable.
    /// </summary>
    internal static bool TryParsePublishTime(string value, out DateTimeOffset publishTime)
    {
        publishTime = default;
        if (!DateTime.TryParseExact(value.Trim(), "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var providerLocal))
            return false;
        return EconomicCalendarClock.TryToUtc(providerLocal, out publishTime);
    }

    private static string? TryGetProperty(JsonElement row, string name) =>
        row.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim() is { Length: > 0 } text ? text : null
            : null;

    private static string? Optional(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("n/a", StringComparison.OrdinalIgnoreCase) ? null : value.Trim();
}

/// <summary>
/// Deterministic calendar for development and tests. Valid only when the configured mode and the stored release
/// provider are both <c>mock</c>; it can never be mistaken for real evidence.
/// </summary>
public sealed class MockEconomicCalendarProvider(TimeProvider clock) : IEconomicCalendarProvider
{
    public string Name => "mock";

    public Task<EconomicCalendarFetchResult> FetchDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default) =>
        Task.FromResult(Build(calendarDate));

    public Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default) =>
        Task.FromResult(Build(calendarDate));

    private EconomicCalendarFetchResult Build(DateOnly calendarDate)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var entries = new List<EconomicCalendarEntry>(2);
        foreach (var seed in Templates(calendarDate))
        {
            if (!EconomicCalendarClock.TryToUtc(
                    calendarDate.ToDateTime(new TimeOnly(seed.LocalHour, seed.LocalMinute)), out var publishTime))
                continue;
            var actual = now >= publishTime ? seed.Actual : null;
            entries.Add(new EconomicCalendarEntry(seed.ExternalId, seed.EventName, seed.Currency, "high",
                publishTime, seed.Forecast, seed.Previous, actual));
        }

        return EconomicCalendarFetchResult.Available(entries, $"mock://economic-calendar/{calendarDate:yyyy-MM-dd}",
            $"mock://economic-calendar/{calendarDate:yyyy-MM-dd}#verification");
    }

    private static IEnumerable<MockRelease> Templates(DateOnly calendarDate)
    {
        var key = calendarDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var drift = Drift(key);
        yield return new MockRelease($"mock{key}01", "CPI y/y", "USD", 8, 30, "2.6%", "2.4%",
            FormatPercent(2.4m + drift));
        yield return new MockRelease($"mock{key}02", "Unemployment Rate", "EUR", 5, 0, "6.2%", "6.2%",
            FormatPercent(6.2m + drift));
    }

    /// <summary>Deterministic per-day drift in {-0.2, -0.1, 0.0, +0.1} so all three directions occur.</summary>
    private static decimal Drift(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"economic-calendar:{key}"));
        return (hash[0] % 4 - 2) / 10m;
    }

    private static string FormatPercent(decimal value) =>
        value.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private sealed record MockRelease(
        string ExternalId,
        string EventName,
        string Currency,
        int LocalHour,
        int LocalMinute,
        string Forecast,
        string Previous,
        string Actual);
}
