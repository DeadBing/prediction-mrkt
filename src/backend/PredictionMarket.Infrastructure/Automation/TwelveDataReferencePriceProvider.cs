using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

public sealed class TwelveDataRestOptions
{
    public const string SectionName = "TwelveData";

    private TwelveDataRestOptions(string? apiKey, Uri restBaseAddress, TimeSpan timeout,
        TimeSpan stabilityDelay, int creditsPerMinute, int creditsPerDay)
    {
        ApiKey = apiKey;
        RestBaseAddress = restBaseAddress;
        Timeout = timeout;
        StabilityDelay = stabilityDelay;
        CreditsPerMinute = creditsPerMinute;
        CreditsPerDay = creditsPerDay;
    }

    internal string? ApiKey { get; }
    public Uri RestBaseAddress { get; }
    public TimeSpan Timeout { get; }
    public TimeSpan StabilityDelay { get; }
    public int CreditsPerMinute { get; }
    public int CreditsPerDay { get; }

    public static TwelveDataRestOptions Read(IConfiguration configuration, bool apiKeyRequired)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var apiKey = configuration[$"{SectionName}:ApiKey"]?.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            if (apiKeyRequired)
                throw new InvalidOperationException(
                    "TwelveData:ApiKey is required when ForexAutomation:Enabled is true. Configure it as a secret, not in tracked appsettings.");
            apiKey = null;
        }
        else if (apiKey.Length is < 8 or > 256 || apiKey.Any(character => !char.IsAsciiLetterOrDigit(character)))
        {
            throw new InvalidOperationException("TwelveData:ApiKey must be an 8-256 character alphanumeric secret.");
        }

        var rawBaseAddress = configuration[$"{SectionName}:RestBaseUrl"]?.Trim() ?? "https://api.twelvedata.com/";
        if (!Uri.TryCreate(rawBaseAddress.TrimEnd('/') + "/", UriKind.Absolute, out var parsedBaseAddress))
            throw new InvalidOperationException("TwelveData:RestBaseUrl must be the official Twelve Data HTTPS API origin.");
        Uri restBaseAddress;
        try
        {
            restBaseAddress = TwelveDataEndpoints.ValidateRestBaseAddress(parsedBaseAddress);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                "TwelveData:RestBaseUrl must be the credential-free https://api.twelvedata.com/ origin.", exception);
        }

        return new TwelveDataRestOptions(
            apiKey,
            restBaseAddress,
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue($"{SectionName}:TimeoutSeconds", 15), 2, 60)),
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue($"{SectionName}:StabilityDelaySeconds", 2), 0, 30)),
            Math.Clamp(configuration.GetValue($"{SectionName}:CreditsPerMinute", 8), 1, 10_000),
            Math.Clamp(configuration.GetValue($"{SectionName}:CreditsPerDay", 800), 1, 1_000_000));
    }
}

public sealed record TwelveDataRestFetchResult(TwelveDataTimeSeriesResult Data, string EvidenceSource);

public sealed class TwelveDataRestClient(
    HttpClient client,
    TwelveDataRestOptions options,
    TwelveDataCreditLimiter creditLimiter)
{
    // Twelve Data documents a maximum of 5,000 points in one time_series response.
    internal const int MaximumPointsPerRequest = 5_000;

    public Task<TwelveDataRestFetchResult> FetchExact15MinutesAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: false, background: false, allowExistingMarketSymbols: false,
            cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchAvailable15MinutesAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: true, background: false, allowExistingMarketSymbols: false,
            cancellationToken);

    internal Task<TwelveDataRestFetchResult> FetchAvailable15MinutesForExistingMarketAsync(
        IEnumerable<string> internalSymbols, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: true, background: false, allowExistingMarketSymbols: true,
            cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchBackgroundAvailable15MinutesAsync(
        IEnumerable<string> internalSymbols, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: true, background: true, allowExistingMarketSymbols: false,
            cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchExactMinuteAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, start + TwelveDataTimeSeriesParser.MinuteInterval,
            TwelveDataTimeSeriesParser.MinuteInterval, minute: true, allowSparse: false,
            background: false, allowExistingMarketSymbols: false, cancellationToken);

    internal Task<TwelveDataRestFetchResult> FetchPeriodStartMinuteAsync(string[] symbols, DateTimeOffset start, CancellationToken cancellationToken) =>
        FetchExactAsync(symbols, start, start + TwelveDataTimeSeriesParser.MinuteInterval, TwelveDataTimeSeriesParser.MinuteInterval,
            minute: true, allowSparse: true, background: false, allowExistingMarketSymbols: false, cancellationToken);

    private async Task<TwelveDataRestFetchResult> FetchExactAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, TimeSpan interval, bool minute, bool allowSparse, bool background,
        bool allowExistingMarketSymbols, CancellationToken cancellationToken)
    {
        TwelveDataTimeSeriesParser.ValidateRange(start, end, interval);
        var symbols = internalSymbols.Distinct(StringComparer.Ordinal).ToArray();
        if (symbols.Length == 0)
            throw new ArgumentException("At least one Twelve Data symbol is required.", nameof(internalSymbols));
        foreach (var symbol in symbols)
        {
            if (!allowExistingMarketSymbols)
                TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
            _ = TwelveDataSymbols.ToProvider(symbol);
        }

        var evidenceSource = (allowExistingMarketSymbols
            ? TwelveDataEndpoints.CreateTimeSeriesUriForExistingMarket(options.RestBaseAddress, symbols, start, end)
            : minute
                ? TwelveDataEndpoints.CreateMinuteTimeSeriesUri(options.RestBaseAddress, symbols, start, end)
                : TwelveDataEndpoints.CreateTimeSeriesUri(options.RestBaseAddress, symbols, start, end)).ToString();
        if (string.IsNullOrEmpty(options.ApiKey))
            return FailureForAll(symbols, "Twelve Data REST recovery is not configured.", evidenceSource);

        if (symbols.Length > options.CreditsPerMinute || symbols.Length > options.CreditsPerDay)
            return FailureForAll(symbols,
                "Twelve Data REST range exceeds the configured atomic credit budget; split the symbols or time range.",
                evidenceSource);

        var collected = symbols.ToDictionary(symbol => symbol, _ => new List<TwelveDataBar>(), StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var cursor = start;
        while (cursor < end)
        {
            TwelveDataCreditReservation reservation;
            try
            {
                reservation = await creditLimiter.TryAcquireAsync(symbols.Length, background, cancellationToken);
            }
            catch (Exception exception) when (exception is DbException or DbUpdateException)
            {
                return FailureForAll(symbols,
                    "Twelve Data REST daily credit reservation is unavailable; retry after the database recovers.",
                    evidenceSource);
            }
            if (!reservation.Acquired)
                return FailureForAll(symbols,
                    $"Twelve Data REST credit limit is exhausted; retry after {Math.Max(1, (int)Math.Ceiling(reservation.RetryAfter.TotalSeconds))} seconds.",
                    evidenceSource);
            var maximumChunkEnd = cursor + TimeSpan.FromTicks(
                checked(interval.Ticks * MaximumPointsPerRequest));
            var chunkEnd = maximumChunkEnd < end ? maximumChunkEnd : end;
            var chunk = await FetchChunkAsync(symbols, cursor, chunkEnd, minute, allowSparse,
                allowExistingMarketSymbols, cancellationToken);
            foreach (var symbol in symbols)
            {
                if (chunk.Errors.TryGetValue(symbol, out var error))
                    errors.TryAdd(symbol, error);
                else if (chunk.Series.TryGetValue(symbol, out var bars))
                    collected[symbol].AddRange(bars);
                else
                    errors.TryAdd(symbol, "Twelve Data REST response omitted the requested symbol.");
            }
            if (errors.Count != 0) break;
            cursor = chunkEnd;
        }

        var complete = new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (!errors.ContainsKey(symbol))
                complete[symbol] = collected[symbol].AsReadOnly();
        }

        return new TwelveDataRestFetchResult(
            new TwelveDataTimeSeriesResult(
                new ReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>>(complete),
                new ReadOnlyDictionary<string, string>(errors)),
            evidenceSource);
    }

    private async Task<TwelveDataTimeSeriesResult> FetchChunkAsync(string[] symbols, DateTimeOffset start,
        DateTimeOffset end, bool minute, bool allowSparse, bool allowExistingMarketSymbols,
        CancellationToken cancellationToken)
    {
        var requestUri = allowExistingMarketSymbols
            ? TwelveDataEndpoints.CreateTimeSeriesUriForExistingMarket(options.RestBaseAddress, symbols, start, end)
            : minute
                ? TwelveDataEndpoints.CreateMinuteTimeSeriesUri(options.RestBaseAddress, symbols, start, end)
                : TwelveDataEndpoints.CreateTimeSeriesUri(options.RestBaseAddress, symbols, start, end);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("apikey", options.ApiKey);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return FailureForAll(symbols, $"Twelve Data REST returned retryable HTTP {(int)response.StatusCode}.").Data;
            if (!response.IsSuccessStatusCode)
            {
                if (minute && response.StatusCode == HttpStatusCode.BadRequest)
                {
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    var errors = TwelveDataTimeSeriesParser.ParseMinutes(body, symbols, start, end, requireComplete: false);
                    if (errors.Errors.Count == symbols.Length && errors.Errors.Values.All(TwelveDataPeriodStartCache.IsMissingData))
                        return Sanitize(errors);
                }
                return FailureForAll(symbols, $"Twelve Data REST returned HTTP {(int)response.StatusCode}.").Data;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return Sanitize(minute
                ? TwelveDataTimeSeriesParser.ParseMinutes(json, symbols, start, end, requireComplete: !allowSparse)
                : allowSparse
                    ? allowExistingMarketSymbols
                        ? TwelveDataTimeSeriesParser.ParseAvailable15MinutesForExistingMarket(json, symbols, start, end)
                        : TwelveDataTimeSeriesParser.ParseAvailable15Minutes(json, symbols, start, end)
                    : TwelveDataTimeSeriesParser.ParseExact15Minutes(json, symbols, start, end));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FailureForAll(symbols, "Twelve Data REST request timed out.").Data;
        }
        catch (HttpRequestException exception)
        {
            return FailureForAll(symbols, $"Twelve Data REST request failed: {Redact(exception.Message)}").Data;
        }
    }

    private TwelveDataTimeSeriesResult Sanitize(TwelveDataTimeSeriesResult result)
    {
        if (result.Errors.Count == 0) return result;
        return new TwelveDataTimeSeriesResult(result.Series,
            new ReadOnlyDictionary<string, string>(result.Errors.ToDictionary(
                pair => pair.Key, pair => Redact(pair.Value), StringComparer.Ordinal)));
    }

    private string Redact(string value)
    {
        var redacted = string.IsNullOrEmpty(options.ApiKey)
            ? value
            : value.Replace(options.ApiKey, "[redacted]", StringComparison.Ordinal);
        return redacted.Length <= 500 ? redacted : redacted[..500];
    }

    private static TwelveDataRestFetchResult FailureForAll(IEnumerable<string> symbols, string error,
        string evidenceSource = "https://api.twelvedata.com/time_series") =>
        new(new TwelveDataTimeSeriesResult(
                new ReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>>(
                    new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal)),
                new ReadOnlyDictionary<string, string>(
                    symbols.ToDictionary(symbol => symbol, _ => error, StringComparer.Ordinal))),
            evidenceSource);
}

public sealed class TwelveDataPeriodStartCache
{
    private readonly object sync = new();
    private readonly Dictionary<(DateTimeOffset Start, string Symbols), (DateTimeOffset Until, TwelveDataRestFetchResult Result)> entries = [];

    internal TwelveDataRestFetchResult? Find((DateTimeOffset Start, string Symbols) key, DateTimeOffset now)
    {
        lock (sync)
        {
            foreach (var expired in entries.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToArray())
                entries.Remove(expired);
            return entries.TryGetValue(key, out var hit) ? hit.Result : null;
        }
    }

    internal void Store((DateTimeOffset Start, string Symbols) key, DateTimeOffset now, TwelveDataRestFetchResult result)
    {
        if (!result.Data.Errors.Values.All(IsMissingData)) return;
        var complete = result.Data.Errors.Count == 0 && result.Data.Series.Values.All(rows => rows.Count == 1);
        var until = complete ? key.Start.AddMinutes(5) : now.AddMinutes(1);
        lock (sync) entries[key] = (until, result);
    }

    internal static bool IsMissingData(string message) =>
        message.Contains("no data is available", StringComparison.OrdinalIgnoreCase);

}

public sealed class TwelveDataReferencePriceProvider(
    PredictionMarketDbContext db,
    TwelveDataRestClient rest,
    TwelveDataRestOptions options,
    TimeProvider clock,
    TwelveDataLiveQuoteStore liveQuotes,
    TwelveDataSubscriptionState subscriptions,
    TwelveDataPeriodStartCache? sharedMinuteCache = null) : IReferencePriceProvider
{
    internal const string RestObservationAdvisorySql =
        "SELECT pg_advisory_xact_lock(hashtextextended(@lock_name, 0))";
    private readonly TwelveDataPeriodStartCache minuteCache = sharedMinuteCache ?? new();

    public string Name => "twelvedata";

    public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        FetchFinalAsync(productId, "1h", windowStart, windowEnd, cancellationToken);

    public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        FetchPeriodStartAsync(productId, "1h", windowStart, windowEnd, cancellationToken);

    public async Task<ReferencePriceFetchResult> FetchFinalAsync(string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var symbol = NormalizeRequest(productId, interval, windowStart, windowEnd,
            allowExistingMarketSymbol: true);
        var priorObservations = await LoadRestObservationsAsync(
            symbol, interval, windowStart, windowEnd, cancellationToken);
        if (TryFindConfirmedPair(priorObservations, out var first, out var confirmation))
            return ReferencePriceFetchResult.Available(FromConfirmedObservations(first, confirmation));

        var previous = priorObservations.LastOrDefault();
        var now = clock.GetUtcNow().ToUniversalTime();
        if (previous is not null && now < previous.ObservedAt + options.StabilityDelay)
            return ReferencePriceFetchResult.Retryable(
                "The first Twelve Data REST observation is awaiting the configured stability delay.");

        var generation = previous?.Id ?? Guid.Empty;
        var verification = await FetchObservationSeriesAsync(symbol, interval, windowStart, windowEnd, generation,
            cancellationToken);
        if (verification.Data.Errors.TryGetValue(symbol, out var verificationError) ||
            !verification.Data.Series.TryGetValue(symbol, out var verificationBars))
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data delayed REST stability observation is unavailable: {verificationError ?? "series missing"}");

        if (verificationBars.Count == 0)
        {
            await ClearRestChunksAsync(symbol, windowStart, windowEnd, generation, cancellationToken);
            return ReferencePriceFetchResult.Retryable(
                "Twelve Data returned no session candles inside the market window; a final price cannot be determined.");
        }

        // Provider stability is measured between completed REST observations. Waiting for a database lock must
        // never manufacture the configured delay between two responses fetched at nearly the same time.
        var fetchedAt = clock.GetUtcNow().ToUniversalTime();
        var aggregate = Aggregate(symbol, windowStart, windowEnd, verificationBars);
        return await RecordRestObservationAsync(symbol, interval, windowStart, windowEnd,
            verificationBars, aggregate, Fingerprint(verificationBars), verification.EvidenceSource,
            fetchedAt, generation, cancellationToken);
    }

    public async Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var symbol = NormalizeRequest(productId, interval, windowStart, windowEnd,
            allowExistingMarketSymbol: false);
        var firstEnd = windowStart + TwelveDataTimeSeriesParser.Interval;
        var firstMinuteEnd = windowStart + TwelveDataTimeSeriesParser.MinuteInterval;
        var now = clock.GetUtcNow().ToUniversalTime();
        var subscription = subscriptions.Snapshot();
        if (now >= windowStart && now < firstEnd && subscription.HasContinuousCoverage(symbol, windowStart) &&
            liveQuotes.TryGetAtOrAfter(symbol, windowStart, now.AddTicks(1), out var live))
            return ReferencePriceFetchResult.Available(ToPeriodStart(symbol, windowStart, windowEnd,
                live.Price, live.Price, live.Price, live.Price, null,
                LiveEvidence(symbol, windowStart, live.Timestamp)));

        var stored = await db.QuoteCandles.AsNoTracking()
            .SingleOrDefaultAsync(candle => candle.Provider == Name && candle.Symbol == symbol &&
                candle.Interval == "15m" && candle.WindowStart == windowStart && candle.WindowEnd == firstEnd,
                cancellationToken);
        if (stored is not null)
            return ReferencePriceFetchResult.Available(ToPeriodStart(symbol, windowStart, windowEnd,
                stored.Open, stored.High, stored.Low, stored.Close, stored.Volume,
                StoreEvidence(symbol, windowStart, firstEnd)));

        var state = subscription.ActiveSymbols.Contains(symbol) ? "active"
            : subscription.PendingSymbols.Contains(symbol) ? "pending"
            : subscription.FailedSymbols.Contains(symbol) ? "failed"
            : subscription.Connected ? "unavailable" : "disconnected";
        if (now < firstMinuteEnd)
        {
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start tick is not available yet (WebSocket subscription {state}); exact REST fallback starts only after the first 1m candle closes.");
        }

        var fallbackSymbols = (subscription.Connected
                ? subscription.FailedSymbols
                    .Concat(subscription.PendingSymbols)
                    .Concat(!subscription.ActiveSymbols.Contains(symbol) &&
                            !subscription.PendingSymbols.Contains(symbol) &&
                            !subscription.FailedSymbols.Contains(symbol)
                        ? [symbol]
                        : [])
                    .Concat(subscription.ActiveSymbols.Where(active =>
                        !subscription.HasContinuousCoverage(active, windowStart) ||
                        !liveQuotes.TryGetAtOrAfter(active, windowStart, now.AddTicks(1), out _)))
                : TwelveDataSymbols.SupportedInternalSymbols.ToHashSet(StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (!fallbackSymbols.Contains(symbol, StringComparer.Ordinal))
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start quote is unavailable (WebSocket subscription {state}).");

        if (fallbackSymbols.Length > Math.Min(options.CreditsPerMinute, options.CreditsPerDay))
            fallbackSymbols = [symbol];
        var batchKey = (windowStart, string.Join(',', fallbackSymbols));
        var recovery = minuteCache.Find(batchKey, now);
        if (recovery is null)
        {
            recovery = await rest.FetchPeriodStartMinuteAsync(fallbackSymbols, windowStart, cancellationToken);
            minuteCache.Store(batchKey, clock.GetUtcNow(), recovery);
        }
        if (recovery.Data.Errors.TryGetValue(symbol, out var error) ||
            !recovery.Data.Series.TryGetValue(symbol, out var bars) || bars.Count != 1)
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start 1m fallback is unavailable: {error ?? "series missing"}");
        var first = bars[0];
        return ReferencePriceFetchResult.Available(ToPeriodStart(symbol, windowStart, windowEnd,
            first.Open, first.High, first.Low, first.Close, first.Volume, recovery.EvidenceSource));
    }

    private async Task<int> PersistMissingBarsAsync(IReadOnlyList<TwelveDataBar> bars,
        CancellationToken cancellationToken)
    {
        var additions = QuoteCandlePersistence.FromBars(bars, clock.GetUtcNow().ToUniversalTime(), "rest");
        try
        {
            return await QuoteCandlePersistence.PersistAsync(db, additions, cancellationToken);
        }
        catch (DbUpdateException)
        {
            foreach (var addition in additions)
                db.Entry(addition).State = EntityState.Detached;
            return 0;
        }
    }

    private async Task PersistVerifiedRollupAsync(string symbol, string interval, DateTimeOffset start,
        DateTimeOffset end, IReadOnlyList<TwelveDataBar> bars, CancellationToken cancellationToken)
    {
        if (interval == "1y") return;
        var volume = bars.All(bar => bar.Volume.HasValue) ? bars.Sum(bar => bar.Volume!.Value) : (decimal?)null;
        var rollup = QuoteCandle.Create(Name, symbol, interval, start, end,
            bars[0].Open, bars.Max(bar => bar.High), bars.Min(bar => bar.Low), bars[^1].Close,
            volume, "verified-session-15m", clock.GetUtcNow().ToUniversalTime());
        await QuoteCandlePersistence.PersistAsync(db, [rollup], cancellationToken);
    }

    private async Task<TwelveDataRestFetchResult> FetchObservationSeriesAsync(string symbol, string interval,
        DateTimeOffset start, DateTimeOffset end, Guid generation, CancellationToken cancellationToken)
    {
        var chunkLength = TwelveDataTimeSeriesParser.Interval * TwelveDataRestClient.MaximumPointsPerRequest;
        if (end - start <= chunkLength)
            return await rest.FetchAvailable15MinutesForExistingMarketAsync([symbol], start, end, cancellationToken);

        var bars = new List<TwelveDataBar>();
        var chunks = db.Set<TwelveDataRestChunk>().Where(x => x.Symbol == symbol && x.WindowStart == start &&
            x.WindowEnd == end && x.Generation == generation);
        var existing = await chunks.AsNoTracking().ToDictionaryAsync(x => x.ChunkStart, cancellationToken);
        for (var cursor = start; cursor < end; cursor += chunkLength)
        {
            if (existing.TryGetValue(cursor, out var cached))
            {
                bars.AddRange(JsonSerializer.Deserialize<TwelveDataBar[]>(cached.Bars)!);
                continue;
            }

            var chunkEnd = cursor + chunkLength < end ? cursor + chunkLength : end;
            var reading = await rest.FetchAvailable15MinutesForExistingMarketAsync([symbol], cursor, chunkEnd, cancellationToken);
            if (!reading.Data.Series.TryGetValue(symbol, out var fetched)) return reading;

            // No connection or transaction spans the provider request. Under the same per-window lock as the
            // confirmation writer, the first worker to return supplies this generation's copy of the chunk.
            await using var transaction = db.Database.IsNpgsql()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
            await AcquireRestObservationLockAsync(db, symbol, interval, start, cancellationToken);
            var prior = await LoadRestObservationsAsync(symbol, interval, start, end, cancellationToken);
            if ((prior.LastOrDefault()?.Id ?? Guid.Empty) != generation)
                return new TwelveDataRestFetchResult(new TwelveDataTimeSeriesResult(
                    new Dictionary<string, IReadOnlyList<TwelveDataBar>>(),
                    new Dictionary<string, string> { [symbol] = "Another worker advanced the observation; retry the current generation." }),
                    reading.EvidenceSource);
            var stored = await chunks.AsNoTracking().SingleOrDefaultAsync(x => x.ChunkStart == cursor, cancellationToken);
            if (stored is null)
            {
                var row = new TwelveDataRestChunk { Symbol = symbol, WindowStart = start, WindowEnd = end,
                    Generation = generation, ChunkStart = cursor, Bars = JsonSerializer.Serialize(fetched) };
                db.Add(row);
                await db.SaveChangesAsync(cancellationToken);
                db.Entry(row).State = EntityState.Detached;
                bars.AddRange(fetched);
            }
            else bars.AddRange(JsonSerializer.Deserialize<TwelveDataBar[]>(stored.Bars)!);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        var evidence = TwelveDataEndpoints.CreateTimeSeriesUriForExistingMarket(options.RestBaseAddress, [symbol], start, end);
        return new TwelveDataRestFetchResult(new TwelveDataTimeSeriesResult(
            new Dictionary<string, IReadOnlyList<TwelveDataBar>> { [symbol] = bars }, new Dictionary<string, string>()),
            evidence.ToString());
    }

    private async Task<ReferencePriceFetchResult> RecordRestObservationAsync(
        string symbol,
        string interval,
        DateTimeOffset start,
        DateTimeOffset end,
        IReadOnlyList<TwelveDataBar> bars,
        ReferenceCandleData aggregate,
        string fingerprint,
        string evidenceSource,
        DateTimeOffset fetchedAt,
        Guid generation,
        CancellationToken cancellationToken)
    {
        // REST I/O has completed before this short transaction. The versioned per-window lock makes the
        // candidate/confirmation decision deterministic across worker processes without widening a market lock.
        await using var transaction = db.Database.IsNpgsql()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await AcquireRestObservationLockAsync(db, symbol, interval, start, cancellationToken);

        var observations = await LoadRestObservationsAsync(
            symbol, interval, start, end, cancellationToken, tracking: true);
        if (TryFindConfirmedPair(observations, out var first, out var confirmation))
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ReferencePriceFetchResult.Available(FromConfirmedObservations(first, confirmation));
        }

        var previous = observations.LastOrDefault();
        if (end - start > TwelveDataTimeSeriesParser.Interval * TwelveDataRestClient.MaximumPointsPerRequest &&
            (previous?.Id ?? Guid.Empty) != generation)
            return ReferencePriceFetchResult.Retryable("Another worker advanced the observation; retry the current generation.");
        await ClearRestChunksAsync(symbol, start, end, generation, cancellationToken);
        var observation = TwelveDataRestObservation.Create(symbol, interval, start, end,
            fingerprint, bars.Count, aggregate.Open, aggregate.High, aggregate.Low, aggregate.Close,
            aggregate.Volume, evidenceSource, fetchedAt);
        if (previous is not null && fetchedAt <= previous.ObservedAt)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ReferencePriceFetchResult.Retryable(
                "The delayed Twelve Data REST observation is stale or out of order.");
        }
        if (previous is not null && SameSeries(previous, observation))
        {
            if (fetchedAt < previous.ObservedAt + options.StabilityDelay)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return ReferencePriceFetchResult.Retryable(
                    "The first Twelve Data REST observation is awaiting the configured stability delay.");
            }
            // The quote history and confirming pair commit atomically. Once committed, this pair is terminal
            // evidence for the window and is never pruned or replaced by a later in-flight REST response.
            await PersistMissingBarsAsync(bars, cancellationToken);
            await PersistVerifiedRollupAsync(symbol, interval, start, end, bars, cancellationToken);
            db.TwelveDataRestObservations.RemoveRange(
                observations.Where(candidate => candidate.Id != previous.Id));
            db.TwelveDataRestObservations.Add(observation);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ReferencePriceFetchResult.Available(aggregate with
            {
                SourceUrl = ObservationEvidence(previous),
                VerificationSourceUrl = ObservationEvidence(observation)
            });
        }

        // No observation is confirmed yet, so older candidates are not audit evidence. Keep only the fetched
        // candidate; the next stable observation either confirms it or replaces it again.
        db.TwelveDataRestObservations.RemoveRange(observations);
        db.TwelveDataRestObservations.Add(observation);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ReferencePriceFetchResult.Retryable(previous is null
            ? "The first Twelve Data REST observation was stored; a later matching observation is required."
            : "The delayed Twelve Data REST observation changed; a later matching observation is required.");
    }

    private async Task ClearRestChunksAsync(string symbol, DateTimeOffset start, DateTimeOffset end, Guid generation,
        CancellationToken cancellationToken)
    {
        if (end - start <= TwelveDataTimeSeriesParser.Interval * TwelveDataRestClient.MaximumPointsPerRequest) return;
        var chunks = db.Set<TwelveDataRestChunk>().Where(row => row.Symbol == symbol && row.WindowStart == start &&
            row.WindowEnd == end && row.Generation == generation);
        if (db.Database.IsRelational()) await chunks.ExecuteDeleteAsync(cancellationToken);
        else
        {
            db.RemoveRange(await chunks.ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private Task<List<TwelveDataRestObservation>> LoadRestObservationsAsync(
        string symbol,
        string interval,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken,
        bool tracking = false)
    {
        IQueryable<TwelveDataRestObservation> query = db.TwelveDataRestObservations;
        if (!tracking) query = query.AsNoTracking();
        return query
            .Where(observation => observation.Symbol == symbol && observation.Interval == interval &&
                observation.WindowStart == start && observation.WindowEnd == end)
            .OrderBy(observation => observation.ObservedAt)
            .ThenBy(observation => observation.Id)
            .ToListAsync(cancellationToken);
    }

    private bool TryFindConfirmedPair(
        IReadOnlyList<TwelveDataRestObservation> observations,
        out TwelveDataRestObservation first,
        out TwelveDataRestObservation confirmation)
    {
        if (observations.Count >= 2)
        {
            var candidate = observations[^2];
            var next = observations[^1];
            if (next.ObservedAt >= candidate.ObservedAt + options.StabilityDelay && SameSeries(candidate, next))
            {
                first = candidate;
                confirmation = next;
                return true;
            }
        }

        first = null!;
        confirmation = null!;
        return false;
    }

    internal static string RestObservationLockName(
        string symbol,
        string interval,
        DateTimeOffset windowStart) =>
        $"prediction-market:twelvedata-rest-observation:v1:{symbol}:{interval}:{windowStart.ToUnixTimeSeconds()}";

    private static async Task AcquireRestObservationLockAsync(
        PredictionMarketDbContext db,
        string symbol,
        string interval,
        DateTimeOffset windowStart,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql()) return;
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
            ?? throw new InvalidOperationException(
                "A PostgreSQL transaction is required before taking a Twelve Data REST observation lock.");
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = RestObservationAdvisorySql;
        command.Parameters.AddWithValue("lock_name", RestObservationLockName(symbol, interval, windowStart));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static ReferenceCandleData Aggregate(string symbol, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<TwelveDataBar> bars)
    {
        if (bars.Count == 0)
            throw new DomainException("Twelve Data aggregate requires at least one session candle.");
        for (var index = 0; index < bars.Count; index++)
        {
            var bar = bars[index];
            if (bar.Symbol != symbol || bar.Start < start || bar.End > end ||
                bar.Start.Ticks % TwelveDataTimeSeriesParser.Interval.Ticks != 0 ||
                bar.End != bar.Start + TwelveDataTimeSeriesParser.Interval ||
                (index > 0 && bars[index - 1].Start >= bar.Start))
                throw new DomainException("Twelve Data aggregate contains a symbol mismatch or invalid session candle.");
        }

        return new ReferenceCandleData("twelvedata", symbol, start, end,
            bars.Min(bar => bar.Low), bars.Max(bar => bar.High), bars[0].Open, bars[^1].Close,
            bars.Sum(bar => bar.Volume ?? 0m), null);
    }

    private static ReferenceCandleData ToPeriodStart(string symbol, DateTimeOffset start, DateTimeOffset end,
        decimal open, decimal high, decimal low, decimal close, decimal? volume, string source) =>
        new("twelvedata", symbol, start, end, low, high, open, close, volume ?? 0m, source);

    private static string Fingerprint(IReadOnlyList<TwelveDataBar> bars)
    {
        var canonical = new StringBuilder("twelvedata-ohlc-v1\n");
        foreach (var bar in bars)
        {
            canonical.Append(bar.Symbol).Append('|')
                .Append(bar.Start.ToUnixTimeSeconds()).Append('|')
                .Append(bar.End.ToUnixTimeSeconds()).Append('|')
                .Append(bar.Open.ToString("G29", CultureInfo.InvariantCulture)).Append('|')
                .Append(bar.High.ToString("G29", CultureInfo.InvariantCulture)).Append('|')
                .Append(bar.Low.ToString("G29", CultureInfo.InvariantCulture)).Append('|')
                .Append(bar.Close.ToString("G29", CultureInfo.InvariantCulture)).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())))
            .ToLowerInvariant();
    }

    private static bool SameSeries(TwelveDataRestObservation first, TwelveDataRestObservation second) =>
        first.SeriesFingerprint == second.SeriesFingerprint && first.CandleCount == second.CandleCount &&
        first.Open == second.Open && first.High == second.High && first.Low == second.Low &&
        first.Close == second.Close;

    private static string ObservationEvidence(TwelveDataRestObservation observation) =>
        $"https://api.twelvedata.com/time_series#observation={observation.Id:N}" +
        $"&observedAt={observation.ObservedAt.ToUnixTimeMilliseconds()}&fingerprint={observation.SeriesFingerprint}";

    private static ReferenceCandleData FromConfirmedObservations(
        TwelveDataRestObservation first, TwelveDataRestObservation confirmation) =>
        new("twelvedata", confirmation.Symbol, confirmation.WindowStart, confirmation.WindowEnd,
            confirmation.Low, confirmation.High, confirmation.Open, confirmation.Close, confirmation.Volume,
            ObservationEvidence(first), ObservationEvidence(confirmation));

    private static string NormalizeRequest(string productId, string interval, DateTimeOffset start,
        DateTimeOffset end, bool allowExistingMarketSymbol)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        if (!allowExistingMarketSymbol)
            TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        _ = TwelveDataSymbols.ToProvider(symbol);
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || end <= start)
            throw new DomainException("Twelve Data reference window must be a positive exact UTC period.");
        var exact = interval switch
        {
            "1h" => start.Ticks % TimeSpan.TicksPerHour == 0 && end == start.AddHours(1),
            "1d" => start.TimeOfDay == TimeSpan.Zero && end == start.AddDays(1),
            "1mo" => start.Day == 1 && start.TimeOfDay == TimeSpan.Zero && end == start.AddMonths(1),
            "1y" => start.Month == 1 && start.Day == 1 && start.TimeOfDay == TimeSpan.Zero && end == start.AddYears(1),
            _ => false
        };
        if (!exact)
            throw new DomainException("Twelve Data reference provider supports exact UTC 1h, 1d, 1mo, and 1y periods.");
        return symbol;
    }

    private static string StoreEvidence(string symbol, DateTimeOffset start, DateTimeOffset end) =>
        $"quote-store://twelvedata/{symbol}/15m?start={start.ToUnixTimeSeconds()}&end={end.ToUnixTimeSeconds()}";

    private static string LiveEvidence(string symbol, DateTimeOffset start, DateTimeOffset tick) =>
        $"quote-live://twelvedata/{symbol}?periodStart={start.ToUnixTimeSeconds()}&tick={tick.ToUnixTimeMilliseconds()}";

}

public sealed class ReferencePriceProviderRouter(
    IReferencePriceProvider defaultProvider,
    BinanceReferencePriceProvider binance,
    TwelveDataReferencePriceProvider twelveData,
    MockReferencePriceProvider mock) : IReferencePriceProvider, IReferencePriceProviderRouter
{
    public string Name => defaultProvider.Name;

    public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        defaultProvider.FetchHourlyAsync(productId, windowStart, windowEnd, cancellationToken);

    public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        defaultProvider.FetchPeriodStartAsync(productId, windowStart, windowEnd, cancellationToken);

    public Task<ReferencePriceFetchResult> FetchFinalAsync(string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        defaultProvider.FetchFinalAsync(productId, interval, windowStart, windowEnd, cancellationToken);

    public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
        defaultProvider.FetchPeriodStartAsync(productId, interval, windowStart, windowEnd, cancellationToken);

    public Task<ReferencePriceFetchResult> FetchFinalAsync(string provider, string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var selected = Select(provider);
        return selected is null
            ? Task.FromResult(ReferencePriceFetchResult.Retryable($"Unknown reference price provider '{provider}'."))
            : selected.FetchFinalAsync(productId, interval, windowStart, windowEnd, cancellationToken);
    }

    public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string provider, string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var selected = Select(provider);
        return selected is null
            ? Task.FromResult(ReferencePriceFetchResult.Retryable($"Unknown reference price provider '{provider}'."))
            : selected.FetchPeriodStartAsync(productId, interval, windowStart, windowEnd, cancellationToken);
    }

    private IReferencePriceProvider? Select(string provider) => provider?.Trim().ToLowerInvariant() switch
    {
        "binance" when defaultProvider.Name == "binance" => binance,
        "twelvedata" => twelveData,
        "mock" when defaultProvider.Name == "mock" => mock,
        _ => null
    };
}
