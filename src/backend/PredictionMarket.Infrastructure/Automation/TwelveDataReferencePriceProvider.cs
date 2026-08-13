using System.Collections.ObjectModel;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
    private const int MaximumPointsPerRequest = 5_000;

    public Task<TwelveDataRestFetchResult> FetchExact15MinutesAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: false, background: false, cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchAvailable15MinutesAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: true, background: false, cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchBackgroundAvailable15MinutesAsync(
        IEnumerable<string> internalSymbols, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, end, TwelveDataTimeSeriesParser.Interval,
            minute: false, allowSparse: true, background: true, cancellationToken);

    public Task<TwelveDataRestFetchResult> FetchExactMinuteAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, CancellationToken cancellationToken = default) =>
        FetchExactAsync(internalSymbols, start, start + TwelveDataTimeSeriesParser.MinuteInterval,
            TwelveDataTimeSeriesParser.MinuteInterval, minute: true, allowSparse: false,
            background: false, cancellationToken);

    private async Task<TwelveDataRestFetchResult> FetchExactAsync(IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, TimeSpan interval, bool minute, bool allowSparse, bool background,
        CancellationToken cancellationToken)
    {
        TwelveDataTimeSeriesParser.ValidateRange(start, end, interval);
        var symbols = internalSymbols.Distinct(StringComparer.Ordinal).ToArray();
        if (symbols.Length == 0)
            throw new ArgumentException("At least one Twelve Data symbol is required.", nameof(internalSymbols));
        foreach (var symbol in symbols)
            _ = TwelveDataSymbols.ToProvider(symbol);

        var evidenceSource = (minute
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
            var chunk = await FetchChunkAsync(symbols, cursor, chunkEnd, minute, allowSparse, cancellationToken);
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
        DateTimeOffset end, bool minute, bool allowSparse, CancellationToken cancellationToken)
    {
        var requestUri = minute
            ? TwelveDataEndpoints.CreateMinuteTimeSeriesUri(options.RestBaseAddress, symbols, start, end)
            : TwelveDataEndpoints.CreateTimeSeriesUri(options.RestBaseAddress, symbols, start, end);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("apikey", options.ApiKey);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return FailureForAll(symbols, $"Twelve Data REST returned retryable HTTP {(int)response.StatusCode}.").Data;
            if (!response.IsSuccessStatusCode)
                return FailureForAll(symbols, $"Twelve Data REST returned HTTP {(int)response.StatusCode}.").Data;

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return Sanitize(minute
                ? TwelveDataTimeSeriesParser.ParseExactMinutes(json, symbols, start, end)
                : allowSparse
                    ? TwelveDataTimeSeriesParser.ParseAvailable15Minutes(json, symbols, start, end)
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

public sealed class TwelveDataReferencePriceProvider(
    PredictionMarketDbContext db,
    TwelveDataRestClient rest,
    TwelveDataRestOptions options,
    TimeProvider clock,
    TwelveDataLiveQuoteStore liveQuotes,
    TwelveDataSubscriptionState subscriptions) : IReferencePriceProvider
{
    private readonly Dictionary<(DateTimeOffset Start, string Symbols), TwelveDataRestFetchResult>
        periodStartMinuteBatches = [];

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
        var symbol = NormalizeRequest(productId, interval, windowStart, windowEnd);
        var stored = await ReadAvailableStoredSeriesAsync(symbol, windowStart, windowEnd, cancellationToken);
        if (!stored.IsAvailable)
        {
            var recovery = await RecoverAvailableStoredCandlesAsync(symbol, windowStart, windowEnd, cancellationToken);
            return ReferencePriceFetchResult.Retryable($"{stored.Result.RetryableError} {recovery}");
        }
        if (clock.GetUtcNow() < stored.LatestRetrievedAt + options.StabilityDelay)
            return ReferencePriceFetchResult.Retryable(
                "Stored Twelve Data candles are awaiting the delayed REST stability observation.");

        var verification = await rest.FetchAvailable15MinutesAsync([symbol], windowStart, windowEnd, cancellationToken);
        if (verification.Data.Errors.TryGetValue(symbol, out var verificationError) ||
            !verification.Data.Series.TryGetValue(symbol, out var verificationBars))
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data delayed REST stability observation is unavailable: {verificationError ?? "series missing"}");

        if (verificationBars.Count == 0)
            return ReferencePriceFetchResult.Retryable(
                "Twelve Data returned no session candles inside the market window; a final price cannot be determined.");

        if (!BarsMatch(stored.Bars, verificationBars))
        {
            var inserted = await PersistMissingBarsAsync(verificationBars, cancellationToken);
            return ReferencePriceFetchResult.Retryable(
                inserted > 0
                    ? $"Recovered {inserted} missing Twelve Data session candle(s); delayed stability verification must be retried."
                    : "Stored and delayed REST Twelve Data candle timestamps or OHLC values do not match.");
        }

        await PersistVerifiedRollupAsync(symbol, interval, windowStart, windowEnd, verificationBars,
            cancellationToken);

        return ReferencePriceFetchResult.Available(stored.Result.Candle! with
        {
            VerificationSourceUrl = verification.EvidenceSource
        });
    }

    public async Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, string interval,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var symbol = NormalizeRequest(productId, interval, windowStart, windowEnd);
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

        if (subscription.PendingSymbols.Contains(symbol) ||
            subscription.Connected && !subscription.ActiveSymbols.Contains(symbol) &&
            !subscription.FailedSymbols.Contains(symbol))
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start tick is not available yet (WebSocket subscription {state}); REST fallback is disabled for non-failed live subscriptions.");

        var fallbackSymbols = (subscription.Connected
                ? subscription.FailedSymbols.Concat(subscription.ActiveSymbols.Where(active =>
                    !subscription.HasContinuousCoverage(active, windowStart) ||
                    !liveQuotes.TryGetAtOrAfter(active, windowStart, now.AddTicks(1), out _)))
                : TwelveDataSymbols.SupportedInternalSymbols.ToHashSet(StringComparer.Ordinal))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (!fallbackSymbols.Contains(symbol, StringComparer.Ordinal))
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start quote is unavailable (WebSocket subscription {state}).");

        var batchKey = (windowStart, string.Join(',', fallbackSymbols));
        if (!periodStartMinuteBatches.TryGetValue(batchKey, out var recovery))
        {
            recovery = await rest.FetchExactMinuteAsync(fallbackSymbols, windowStart, cancellationToken);
            periodStartMinuteBatches.Add(batchKey, recovery);
        }
        if (recovery.Data.Errors.TryGetValue(symbol, out var error) ||
            !recovery.Data.Series.TryGetValue(symbol, out var bars) || bars.Count != 1)
            return ReferencePriceFetchResult.Retryable(
                $"Twelve Data period-start 1m fallback is unavailable: {error ?? "series missing"}");
        var first = bars[0];
        return ReferencePriceFetchResult.Available(ToPeriodStart(symbol, windowStart, windowEnd,
            first.Open, first.High, first.Low, first.Close, first.Volume, recovery.EvidenceSource));
    }

    private async Task<StoredSeriesResult> ReadAvailableStoredSeriesAsync(string symbol, DateTimeOffset start,
        DateTimeOffset end, CancellationToken cancellationToken)
    {
        var candles = await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Provider == Name && candle.Symbol == symbol && candle.Interval == "15m" &&
                candle.WindowStart >= start && candle.WindowEnd <= end)
            .OrderBy(candle => candle.WindowStart)
            .ToListAsync(cancellationToken);
        if (candles.Count == 0)
            return StoredSeriesResult.Retryable("Stored Twelve Data series has no available 15m session candles.");
        for (var index = 0; index < candles.Count; index++)
        {
            if (candles[index].WindowStart.Ticks % TwelveDataTimeSeriesParser.Interval.Ticks != 0 ||
                candles[index].WindowEnd != candles[index].WindowStart + TwelveDataTimeSeriesParser.Interval)
                return StoredSeriesResult.Retryable("Stored Twelve Data series contains a malformed 15m candle.");
            if (index > 0 && candles[index - 1].WindowStart >= candles[index].WindowStart)
                return StoredSeriesResult.Retryable("Stored Twelve Data series contains duplicate or unordered candles.");
        }

        var bars = candles.Select(candle => new TwelveDataBar(
            symbol, candle.WindowStart, candle.WindowEnd, candle.Open, candle.High, candle.Low,
            candle.Close, candle.Volume)).ToArray();
        var aggregate = Aggregate(symbol, start, end, bars) with
        {
            SourceUrl = StoreEvidence(symbol, start, end)
        };
        return StoredSeriesResult.Available(ReferencePriceFetchResult.Available(aggregate),
            candles.Max(candle => candle.RetrievedAt), bars);
    }

    private async Task<string> RecoverAvailableStoredCandlesAsync(string symbol, DateTimeOffset start,
        DateTimeOffset end, CancellationToken cancellationToken)
    {
        var recovery = await rest.FetchAvailable15MinutesAsync([symbol], start, end, cancellationToken);
        if (recovery.Data.Errors.TryGetValue(symbol, out var error) ||
            !recovery.Data.Series.TryGetValue(symbol, out var bars))
            return $"REST session recovery is unavailable: {error ?? "series missing"}";
        if (bars.Count == 0)
            return "Twelve Data confirmed no session candles in the market window; the final price remains unavailable.";

        var inserted = await PersistMissingBarsAsync(bars, cancellationToken);
        return inserted > 0
            ? $"Recovered {inserted} available 15m session candle(s); delayed stability verification remains pending."
            : "The stored series must be retried after concurrent quote persistence completes.";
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

    private static bool BarsMatch(IReadOnlyList<TwelveDataBar> stored, IReadOnlyList<TwelveDataBar> verification) =>
        stored.Count == verification.Count && stored.Zip(verification).All(pair =>
            pair.First.Symbol == pair.Second.Symbol && pair.First.Start == pair.Second.Start &&
            pair.First.End == pair.Second.End && pair.First.Open == pair.Second.Open &&
            pair.First.High == pair.Second.High && pair.First.Low == pair.Second.Low &&
            pair.First.Close == pair.Second.Close);

    private static string NormalizeRequest(string productId, string interval, DateTimeOffset start, DateTimeOffset end)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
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

    private sealed record StoredSeriesResult(ReferencePriceFetchResult Result, DateTimeOffset LatestRetrievedAt,
        IReadOnlyList<TwelveDataBar> Bars)
    {
        public bool IsAvailable => Result.IsAvailable;
        public static StoredSeriesResult Available(ReferencePriceFetchResult result, DateTimeOffset latestRetrievedAt,
            IReadOnlyList<TwelveDataBar> bars) => new(result, latestRetrievedAt, bars);
        public static StoredSeriesResult Retryable(string error) =>
            new(ReferencePriceFetchResult.Retryable(error), DateTimeOffset.MinValue, Array.Empty<TwelveDataBar>());
    }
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
        "binance" => binance,
        "twelvedata" => twelveData,
        "mock" => mock,
        _ => null
    };
}
