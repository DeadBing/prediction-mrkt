using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

internal sealed class OddsApiFootballOddsProvider(
    HttpClient http,
    OddsApiCreditLedger credits,
    PredictionMarketDbContext db,
    TimeProvider clock,
    IConfiguration configuration) : IFootballOddsProvider
{
    public const int EventsCreditCost = 0;
    public const int OddsCreditCost = 1;
    public const int ScoresWithDaysFromCreditCost = 2;

    public string Name => "oddsapi";

    public Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default) =>
        SendAsync(sportKey, "events", $"sports/{sportKey}/events?dateFormat=iso", EstimatedCreditCost("events", Regions),
            ParseEvents,
            (fixtures, url, used, remaining, total) => FootballEventsFetchResult.Available(fixtures, url, used, remaining, total),
            FootballEventsFetchResult.Retryable, cancellationToken);

    public Task<FootballOddsFetchResult> FetchOddsAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        CancellationToken cancellationToken = default)
    {
        if (eventIds.Count == 0)
            return Task.FromResult(FootballOddsFetchResult.Available([], RedactedUrl($"sports/{sportKey}/odds"), 0, null, null));
        var ids = string.Join(',', eventIds);
        var regions = Regions;
        return SendAsync(sportKey, "odds",
            $"sports/{sportKey}/odds?regions={Uri.EscapeDataString(regions)}&markets=h2h&oddsFormat=decimal&dateFormat=iso&eventIds={Uri.EscapeDataString(ids)}",
            EstimatedCreditCost("odds", regions), ParseOdds,
            (quotes, url, used, remaining, total) => FootballOddsFetchResult.Available(quotes, url, used, remaining, total),
            FootballOddsFetchResult.Retryable, cancellationToken);
    }

    public async Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        int daysFrom,
        CancellationToken cancellationToken = default)
    {
        if (eventIds.Count == 0)
            return FootballScoresFetchResult.Available([], RedactedUrl($"sports/{sportKey}/scores"), null, 0, null, null);

        var first = await FetchScoresOnceAsync(sportKey, eventIds, daysFrom, cancellationToken);
        if (!first.IsAvailable)
            return first;
        var second = await FetchScoresOnceAsync(sportKey, eventIds, daysFrom, cancellationToken);
        if (!second.IsAvailable)
            return second;

        var confirmed = IntersectScores(first.Scores!, second.Scores!);
        var credits = (first.CreditsUsed ?? 0) + (second.CreditsUsed ?? 0);
        var remaining = second.CreditsRemaining ?? first.CreditsRemaining;
        var usedTotal = second.CreditsUsedTotal ?? first.CreditsUsedTotal;
        return FootballScoresFetchResult.Available(confirmed, first.SourceUrl, second.SourceUrl, credits, remaining, usedTotal);
    }

    private Task<FootballScoresFetchResult> FetchScoresOnceAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        int daysFrom,
        CancellationToken cancellationToken)
    {
        var clamped = Math.Clamp(daysFrom, 1, 3);
        var ids = string.Join(',', eventIds);
        return SendAsync(sportKey, "scores",
            $"sports/{sportKey}/scores?daysFrom={clamped}&dateFormat=iso&eventIds={Uri.EscapeDataString(ids)}",
            EstimatedCreditCost("scores", Regions), ParseScores,
            (scores, url, used, remaining, total) => FootballScoresFetchResult.Available(scores, url, null, used, remaining, total),
            FootballScoresFetchResult.Retryable, cancellationToken);
    }

    private async Task<TResult> SendAsync<TPayload, TResult>(
        string sportKey,
        string requestType,
        string relativeUrl,
        int creditCost,
        Func<JsonElement, string, IReadOnlyList<TPayload>?> parse,
        Func<IReadOnlyList<TPayload>, string, int?, int?, int?, TResult> available,
        Func<string, int?, int?, int?, TResult> retryable,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var key = ApiKey;
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            return retryable("Odds API key is missing or invalid.", 0, null, null);
        var reservation = await credits.TryReserveAsync(creditCost, MonthlyLimit, cancellationToken);
        if (!reservation.Acquired)
            return retryable("Odds API monthly credit budget is exhausted.", 0, null, null);

        using var request = new HttpRequestMessage(HttpMethod.Get, ResolveRequestUri(http.BaseAddress, relativeUrl));
        request.Headers.Add("x-api-key", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
        {
            const string error = "Odds API request or response transfer failed.";
            await PersistLogAsync(now, RedactedUrl(relativeUrl), requestType, sportKey, creditCost, null, null, false,
                error, null, cancellationToken);
            return retryable(error, creditCost, null, null);
        }

        using (response)
        {
            var remaining = ReadIntHeader(response, "x-requests-remaining");
            var usedTotal = ReadIntHeader(response, "x-requests-used");
            var lastCost = await ReconcileCreditsAsync(creditCost, ReadIntHeader(response, "x-requests-last"),
                reservation.PeriodUtc, cancellationToken);
            var redacted = RedactedUrl(relativeUrl);
            if (!response.IsSuccessStatusCode)
            {
                await PersistLogAsync(now, redacted, requestType, sportKey, lastCost, remaining, usedTotal, false,
                    $"HTTP {(int)response.StatusCode}", (int)response.StatusCode, cancellationToken);
                return retryable($"Odds API returned HTTP {(int)response.StatusCode}.", lastCost, remaining, usedTotal);
            }

            JsonElement root;
            try
            {
                // SendAsync has already buffered this body within the configured size and time limits.
                using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                root = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                await PersistLogAsync(now, redacted, requestType, sportKey, lastCost, remaining, usedTotal, false,
                    "Odds API returned a malformed JSON payload.", (int)response.StatusCode, cancellationToken);
                return retryable("Odds API returned a malformed JSON payload.", lastCost, remaining, usedTotal);
            }

            var payload = parse(root, sportKey);
            if (payload is null)
            {
                await PersistLogAsync(now, redacted, requestType, sportKey, lastCost, remaining, usedTotal, false,
                    "Odds API payload shape is invalid.", (int)response.StatusCode, cancellationToken);
                return retryable("Odds API payload shape is invalid.", lastCost, remaining, usedTotal);
            }

            await PersistLogAsync(now, redacted, requestType, sportKey, lastCost, remaining, usedTotal, true, null,
                (int)response.StatusCode, cancellationToken);
            return available(payload, redacted, lastCost, remaining, usedTotal);
        }
    }

    private async Task PersistLogAsync(DateTimeOffset timestamp, string endpoint, string requestType, string sportKey,
        int creditsUsed, int? creditsRemaining, int? creditsUsedTotal, bool success, string? error, int? httpStatus,
        CancellationToken cancellationToken)
    {
        if (endpoint.Length > FootballOddsApiRequestLog.MaximumEndpointLength)
            endpoint = endpoint[..(FootballOddsApiRequestLog.MaximumEndpointLength - 3)] + "...";
        db.FootballOddsApiRequestLogs.Add(FootballOddsApiRequestLog.Create(timestamp, endpoint, requestType, sportKey,
            creditsUsed, creditsRemaining, creditsUsedTotal, success, error, httpStatus));
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static IReadOnlyList<FootballFixtureEntry>? ParseEvents(JsonElement root, string sportKey)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        var fixtures = new List<FootballFixtureEntry>();
        foreach (var item in UniqueEvents(root))
        {
            if (!TryReadRequired(item, "id", out var id) ||
                !TryReadRequired(item, "home_team", out var home) ||
                !TryReadRequired(item, "away_team", out var away) ||
                !TryReadTime(item, "commence_time", out var commence))
                continue;
            var key = item.TryGetProperty("sport_key", out var sport) && sport.ValueKind == JsonValueKind.String
                ? sport.GetString()
                : sportKey;
            var title = item.TryGetProperty("sport_title", out var sportTitle) && sportTitle.ValueKind == JsonValueKind.String
                ? sportTitle.GetString()
                : key;
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(title)) continue;
            if (!key.StartsWith("soccer_", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key, sportKey, StringComparison.OrdinalIgnoreCase)) continue;
            fixtures.Add(new FootballFixtureEntry(id, key.Trim().ToLowerInvariant(), title.Trim(), home, away, commence));
        }

        return fixtures;
    }

    internal static IReadOnlyList<FootballOddsQuoteEntry>? ParseOdds(JsonElement root, string sportKey)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        var quotes = new List<FootballOddsQuoteEntry>();
        foreach (var item in UniqueEvents(root))
        {
            if (!TryReadRequired(item, "id", out var id) ||
                !item.TryGetProperty("bookmakers", out var bookmakers) ||
                bookmakers.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var bookmaker in bookmakers.EnumerateArray())
            {
                if (!TryReadRequired(bookmaker, "key", out var bookmakerKey) &&
                    !TryReadRequired(bookmaker, "title", out bookmakerKey))
                    continue;
                if (!bookmaker.TryGetProperty("markets", out var markets) || markets.ValueKind != JsonValueKind.Array)
                    continue;
                var lastUpdate = TryReadTime(bookmaker, "last_update", out var bookmakerUpdate)
                    ? bookmakerUpdate
                    : DateTimeOffset.UnixEpoch;
                foreach (var market in markets.EnumerateArray())
                {
                    if (market.ValueKind != JsonValueKind.Object || !market.TryGetProperty("key", out var marketKey) ||
                        marketKey.ValueKind != JsonValueKind.String ||
                        !string.Equals(marketKey.GetString(), "h2h", StringComparison.OrdinalIgnoreCase))
                        continue;
                    DateTimeOffset? marketObservedAt = TryReadTime(market, "last_update", out var marketUpdate) ? marketUpdate : null;
                    var quoteUpdate = marketObservedAt ?? lastUpdate;
                    if (!market.TryGetProperty("outcomes", out var outcomes) || outcomes.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var outcome in outcomes.EnumerateArray())
                    {
                        if (!TryReadRequired(outcome, "name", out var name) ||
                            !outcome.TryGetProperty("price", out var priceElement) ||
                            !TryReadDecimal(priceElement, out var price) ||
                            price <= 0)
                            continue;
                        quotes.Add(new FootballOddsQuoteEntry(id, bookmakerKey, name, price, quoteUpdate, marketObservedAt));
                    }
                }
            }
        }

        return quotes;
    }

    internal static IReadOnlyList<FootballScoreEntry>? ParseScores(JsonElement root, string sportKey)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        var scores = new List<FootballScoreEntry>();
        foreach (var item in UniqueEvents(root))
        {
            if (!TryReadRequired(item, "id", out var id) ||
                !TryReadRequired(item, "home_team", out var home) ||
                !TryReadRequired(item, "away_team", out var away))
                continue;
            var key = item.TryGetProperty("sport_key", out var sport) && sport.ValueKind == JsonValueKind.String
                ? sport.GetString()?.Trim().ToLowerInvariant()
                : sportKey;
            if (string.IsNullOrWhiteSpace(key)) continue;
            var completed = item.TryGetProperty("completed", out var completedElement) &&
                            completedElement.ValueKind == JsonValueKind.True;
            DateTimeOffset? lastUpdate = TryReadTime(item, "last_update", out var updated) ? updated : null;
            int? homeScore = null;
            int? awayScore = null;
            if (item.TryGetProperty("scores", out var scoreArray) && scoreArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var score in scoreArray.EnumerateArray())
                {
                    if (!TryReadRequired(score, "name", out var name) ||
                        !score.TryGetProperty("score", out var value) ||
                        !TryReadScore(value, out var goals))
                        continue;
                    if (string.Equals(name, home, StringComparison.OrdinalIgnoreCase) && homeScore is null) homeScore = goals;
                    else if (string.Equals(name, away, StringComparison.OrdinalIgnoreCase) && awayScore is null) awayScore = goals;
                    else
                    {
                        homeScore = awayScore = null;
                        break;
                    }
                }
            }

            scores.Add(new FootballScoreEntry(id, key, home, away, completed, homeScore, awayScore, lastUpdate,
                TryReadTime(item, "commence_time", out var kickoff) ? kickoff : null));
        }

        return scores;
    }

    internal static IReadOnlyList<FootballScoreEntry> IntersectScores(
        IReadOnlyList<FootballScoreEntry> first,
        IReadOnlyList<FootballScoreEntry> second)
    {
        var confirmed = new List<FootballScoreEntry>();
        var rightById = second.ToLookup(entry => entry.ExternalEventId, StringComparer.OrdinalIgnoreCase);
        foreach (var readings in first.GroupBy(entry => entry.ExternalEventId, StringComparer.OrdinalIgnoreCase))
        {
            if (readings.Count() != 1 || rightById[readings.Key].Count() != 1) continue;
            var left = readings.Single();
            var right = rightById[readings.Key].Single();
            if (!string.Equals(left.SportKey, right.SportKey, StringComparison.OrdinalIgnoreCase) ||
                left.Kickoff != right.Kickoff ||
                !string.Equals(left.HomeTeam, right.HomeTeam, StringComparison.Ordinal) ||
                !string.Equals(left.AwayTeam, right.AwayTeam, StringComparison.Ordinal) ||
                left.Completed != right.Completed ||
                left.HomeScore != right.HomeScore ||
                left.AwayScore != right.AwayScore)
                continue;
            confirmed.Add(left);
        }

        return confirmed;
    }

    private async Task<int> ReconcileCreditsAsync(
        int reserved,
        int? headerLast,
        DateTimeOffset reservedAt,
        CancellationToken cancellationToken)
    {
        var actual = headerLast ?? reserved;
        if (actual != reserved)
            await credits.ReconcileAsync(reserved, actual, MonthlyLimit, reservedAt, cancellationToken);
        return actual;
    }

    internal static Uri ResolveRequestUri(Uri? baseAddress, string relativeUrl)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeUrl);
        if (relativeUrl.StartsWith('/'))
            throw new ArgumentException(
                "Odds API request paths must stay relative to /v4 and must not start with '/'.", nameof(relativeUrl));
        var resolved = new Uri(baseAddress, relativeUrl);
        if (!resolved.AbsolutePath.StartsWith("/v4/", StringComparison.Ordinal))
            throw new InvalidOperationException($"Odds API request left the /v4 prefix: {resolved.GetLeftPart(UriPartial.Path)}");
        return resolved;
    }

    internal static int EstimatedCreditCost(string requestType, string regions) => requestType switch
    {
        "events" => EventsCreditCost,
        "odds" => OddsCreditCost * CountRegions(regions),
        "scores" => ScoresWithDaysFromCreditCost,
        _ => throw new ArgumentOutOfRangeException(nameof(requestType), requestType, "Unknown Odds API request type.")
    };

    internal static int CountRegions(string regions)
    {
        var count = regions.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(region => region.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Count();
        return count == 0 ? 1 : count;
    }

    private static string RedactedUrl(string relativeUrl) => relativeUrl;

    private static int? ReadIntHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) &&
        int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? parsed
            : null;

    private static IEnumerable<JsonElement> UniqueEvents(JsonElement array) =>
        array.EnumerateArray().Where(item => TryReadRequired(item, "id", out _))
            .GroupBy(item => item.GetProperty("id").GetString()!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single());

    private static bool TryReadRequired(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var property) ||
            property.ValueKind != JsonValueKind.String) return false;
        var text = property.GetString()?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        value = text;
        return true;
    }

    private static bool TryReadTime(JsonElement element, string name, out DateTimeOffset value)
    {
        value = default;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        return DateTimeOffset.TryParse(property.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }

    private static bool TryReadDecimal(JsonElement element, out decimal value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number) return element.TryGetDecimal(out value);
        return element.ValueKind == JsonValueKind.String &&
               decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryReadScore(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number) return element.TryGetInt32(out value) && value >= 0;
        return element.ValueKind == JsonValueKind.String &&
               int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) &&
               value >= 0;
    }

    private string ApiKey => configuration["FootballOdds:ApiKey"]?.Trim() ?? string.Empty;
    private string Regions => string.IsNullOrWhiteSpace(configuration["FootballOdds:Regions"])
        ? "eu"
        : configuration["FootballOdds:Regions"]!.Trim();
    private int MonthlyLimit => Math.Clamp(configuration.GetValue("FootballOdds:MonthlyCreditLimit", 500), 1, 10_000);
}

internal sealed class MockFootballOddsProvider(TimeProvider clock) : IFootballOddsProvider
{
    public string Name => "mock";
    public bool SuppliesRegulationTimeScores => true;

    public Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default)
    {
        var fixtures = CatalogAround(clock.GetUtcNow(), 1).Where(fixture =>
            string.Equals(fixture.SportKey, sportKey, StringComparison.OrdinalIgnoreCase)).ToArray();
        return Task.FromResult(FootballEventsFetchResult.Available(fixtures, $"mock://football/events/{sportKey}", 0, 500, 0));
    }

    public Task<FootballOddsFetchResult> FetchOddsAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        CancellationToken cancellationToken = default)
    {
        var wanted = eventIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var quotes = CatalogAround(clock.GetUtcNow(), 1)
            .Where(fixture => wanted.Contains(fixture.ExternalEventId))
            .SelectMany(fixture => new[]
            {
                new FootballOddsQuoteEntry(fixture.ExternalEventId, "mockbook", fixture.HomeTeam, 2.10m, clock.GetUtcNow()),
                new FootballOddsQuoteEntry(fixture.ExternalEventId, "mockbook", "Draw", 3.40m, clock.GetUtcNow()),
                new FootballOddsQuoteEntry(fixture.ExternalEventId, "mockbook", fixture.AwayTeam, 3.60m, clock.GetUtcNow())
            })
            .ToArray();
        return Task.FromResult(FootballOddsFetchResult.Available(quotes, $"mock://football/odds/{sportKey}", 0, 500, 0));
    }

    public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        int daysFrom,
        CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var wanted = eventIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scores = CatalogAround(now, Math.Clamp(daysFrom, 1, 3))
            .Where(fixture => wanted.Contains(fixture.ExternalEventId))
            .Select(fixture =>
            {
                var completed = now >= fixture.CommenceTime.Add(FootballMatchPlanner.DefaultObservationDelay);
                return new FootballScoreEntry(fixture.ExternalEventId, fixture.SportKey, fixture.HomeTeam, fixture.AwayTeam,
                    completed, completed ? ScoreFor(fixture.ExternalEventId, true) : null,
                    completed ? ScoreFor(fixture.ExternalEventId, false) : null,
                    completed ? now : null);
            })
            .ToArray();
        return Task.FromResult(FootballScoresFetchResult.Available(scores, $"mock://football/scores/{sportKey}",
            $"mock://football/scores/{sportKey}", 0, 500, 0));
    }

    internal static IReadOnlyList<FootballFixtureEntry> Catalog(DateTimeOffset now) => DayCatalog(UtcDay(now));

    internal static IReadOnlyList<FootballFixtureEntry> CatalogAround(DateTimeOffset now, int lookbackDays)
    {
        var day = UtcDay(now);
        var fixtures = new List<FootballFixtureEntry>();
        for (var offset = 0; offset <= Math.Max(0, lookbackDays); offset++)
            fixtures.AddRange(DayCatalog(day.AddDays(-offset)));
        return fixtures;
    }

    internal static string CatalogId(DateTimeOffset day, string suffix)
    {
        var utc = UtcDay(day);
        return $"aaaaaaaaaaaaaaaaaaaaaa{utc:yyyyMMdd}{suffix}";
    }

    private static IReadOnlyList<FootballFixtureEntry> DayCatalog(DateTimeOffset day)
    {
        // Identity includes the UTC calendar day so an overnight fixture keeps the kickoff it was
        // published with after midnight. A stable 32-character id reused every day would slide
        // forward and would never become eligible to resolve.
        return
        [
            new(CatalogId(day, "01"), "soccer_germany_bundesliga", "Bundesliga",
                "Bayern Munich", "Borussia Dortmund", day.AddHours(15)),
            new(CatalogId(day, "02"), "soccer_germany_bundesliga", "Bundesliga",
                "RB Leipzig", "Bayer Leverkusen", day.AddHours(18)),
            new(CatalogId(day, "03"), "soccer_germany_bundesliga", "Bundesliga",
                "Eintracht Frankfurt", "VfB Stuttgart", day.AddHours(26)),
            new(CatalogId(day, "04"), "soccer_uefa_champs_league", "UEFA Champions League",
                "Real Madrid", "Manchester City", day.AddHours(20)),
            new(CatalogId(day, "05"), "soccer_uefa_champs_league", "UEFA Champions League",
                "Barcelona", "Paris Saint Germain", day.AddHours(30))
        ];
    }

    private static DateTimeOffset UtcDay(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
    }

    private static int ScoreFor(string externalEventId, bool home) =>
        home ? externalEventId[^1] % 3 : (externalEventId[^1] + 1) % 3;
}
