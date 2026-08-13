using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;
using System.Text;
using System.Text.Json;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>Keeps a bounded, process-local tick history for markets that start before a candle closes.</summary>
public sealed class TwelveDataLiveQuoteStore
{
    private const int MaximumTicksPerSymbol = 4_096;
    private readonly object sync = new();
    private readonly Dictionary<string, SortedDictionary<DateTimeOffset, TwelveDataPriceEvent>> ticks =
        new(StringComparer.Ordinal);

    public bool Record(TwelveDataPriceEvent price)
    {
        ArgumentNullException.ThrowIfNull(price);
        Validate(price.Symbol, price.Timestamp);

        lock (sync)
        {
            if (!ticks.TryGetValue(price.Symbol, out var symbolTicks))
                ticks[price.Symbol] = symbolTicks = new();
            if (!symbolTicks.TryAdd(price.Timestamp, price))
                return false;

            while (symbolTicks.Count > MaximumTicksPerSymbol)
                symbolTicks.Remove(symbolTicks.First().Key);
            return true;
        }
    }

    public bool TryGetAtOrAfter(string symbol, DateTimeOffset boundary, DateTimeOffset exclusiveEnd,
        out TwelveDataPriceEvent price)
    {
        Validate(symbol, boundary);
        if (exclusiveEnd.Offset != TimeSpan.Zero || exclusiveEnd <= boundary)
            throw new ArgumentException("Live quote lookup must use a positive UTC half-open window.", nameof(exclusiveEnd));

        lock (sync)
        {
            if (ticks.TryGetValue(symbol, out var symbolTicks))
            {
                foreach (var candidate in symbolTicks)
                {
                    if (candidate.Key < boundary) continue;
                    if (candidate.Key >= exclusiveEnd) break;
                    price = candidate.Value;
                    return true;
                }
            }
        }

        price = default!;
        return false;
    }

    public bool TryGetLatest(string symbol, out TwelveDataPriceEvent price)
    {
        TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        lock (sync)
        {
            if (ticks.TryGetValue(symbol, out var symbolTicks) && symbolTicks.Count > 0)
            {
                price = symbolTicks.Last().Value;
                return true;
            }
        }

        price = default!;
        return false;
    }

    private static void Validate(string symbol, DateTimeOffset timestamp)
    {
        TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        if (timestamp.Offset != TimeSpan.Zero)
            throw new ArgumentException("Twelve Data live quote timestamps must be UTC.", nameof(timestamp));
    }
}

public sealed record TwelveDataSubscriptionSnapshot(
    bool Connected,
    IReadOnlySet<string> ActiveSymbols,
    IReadOnlySet<string> FailedSymbols,
    IReadOnlySet<string> PendingSymbols,
    IReadOnlyDictionary<string, DateTimeOffset>? ActiveSince = null)
{
    public bool HasContinuousCoverage(string symbol, DateTimeOffset boundary) =>
        Connected && ActiveSymbols.Contains(symbol) && ActiveSince is not null &&
        ActiveSince.TryGetValue(symbol, out var activeSince) && activeSince <= boundary;
}

/// <summary>Shared subscription state used to select REST fallback without duplicating WS symbols.</summary>
public sealed class TwelveDataSubscriptionState
{
    private readonly object sync = new();
    private readonly HashSet<string> desired = new(StringComparer.Ordinal);
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private readonly HashSet<string> failed = new(StringComparer.Ordinal);
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> activeSince = new(StringComparer.Ordinal);
    private bool connected;

    public void BeginConnection(IEnumerable<string> symbols)
    {
        var requested = symbols.Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            throw new ArgumentException("At least one Twelve Data subscription symbol is required.", nameof(symbols));
        foreach (var symbol in requested) TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        lock (sync)
        {
            desired.Clear();
            desired.UnionWith(requested);
            active.Clear();
            activeSince.Clear();
            failed.Clear();
            pending.Clear();
            pending.UnionWith(requested);
            connected = true;
        }
    }

    public void Apply(TwelveDataSubscribeStatusEvent status, DateTimeOffset? acknowledgedAt = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        var acknowledged = (acknowledgedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (sync)
        {
            foreach (var success in status.Successes)
            {
                if (!desired.Contains(success.Symbol)) continue;
                pending.Remove(success.Symbol);
                failed.Remove(success.Symbol);
                active.Add(success.Symbol);
                activeSince[success.Symbol] = acknowledged;
            }

            foreach (var failure in status.Failures)
            {
                if (failure.Symbol is null || !desired.Contains(failure.Symbol)) continue;
                pending.Remove(failure.Symbol);
                active.Remove(failure.Symbol);
                activeSince.Remove(failure.Symbol);
                failed.Add(failure.Symbol);
            }

            // subscribe-status is the authoritative response for the submitted set. Anything omitted must
            // fail closed to REST instead of being treated as a live subscription.
            failed.UnionWith(pending);
            pending.Clear();
        }
    }

    public void MarkDisconnected()
    {
        lock (sync)
        {
            connected = false;
            active.Clear();
            activeSince.Clear();
            pending.Clear();
            failed.Clear();
            failed.UnionWith(desired);
        }
    }

    public TwelveDataSubscriptionSnapshot Snapshot()
    {
        lock (sync)
            return new TwelveDataSubscriptionSnapshot(connected,
                new HashSet<string>(active, StringComparer.Ordinal),
                new HashSet<string>(failed, StringComparer.Ordinal),
                new HashSet<string>(pending, StringComparer.Ordinal),
                new Dictionary<string, DateTimeOffset>(activeSince, StringComparer.Ordinal));
    }
}

public sealed class TwelveDataReconnectBackoff
{
    private readonly TimeSpan maximum;
    private int attempts;

    public TwelveDataReconnectBackoff(TimeSpan maximum)
    {
        if (maximum < TimeSpan.FromSeconds(1))
            throw new ArgumentOutOfRangeException(nameof(maximum));
        this.maximum = maximum;
    }

    public TimeSpan NextDelay()
    {
        var seconds = Math.Min(maximum.TotalSeconds, Math.Pow(2, Math.Min(attempts++, 30)));
        return TimeSpan.FromSeconds(seconds);
    }

    public void Reset() => attempts = 0;
}

public static class TwelveDataRecoveryPlanner
{
    public static bool CanRunBackgroundRecovery(bool provisioningGrace, bool pendingForexResolution) =>
        !provisioningGrace && !pendingForexResolution;

    public static bool IsProvisioningGrace(DateTimeOffset now, TimeSpan grace)
    {
        if (now.Offset != TimeSpan.Zero)
            throw new ArgumentException("Recovery scheduling must use UTC.", nameof(now));
        if (grace <= TimeSpan.Zero || grace > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(grace));
        var interval = TwelveDataTimeSeriesParser.Interval;
        var boundary = new DateTimeOffset(now.Ticks - now.Ticks % interval.Ticks, TimeSpan.Zero);
        return now < boundary + grace;
    }

    /// <summary>While connected, only explicit/omitted subscription failures use REST; a disconnect fails all desired symbols over.</summary>
    public static IReadOnlySet<string> SelectSymbols(IEnumerable<string> desired,
        TwelveDataSubscriptionSnapshot snapshot) => snapshot.Connected
        ? new HashSet<string>(snapshot.FailedSymbols, StringComparer.Ordinal)
        : new HashSet<string>(desired, StringComparer.Ordinal);

    /// <summary>Closed DB gaps are repaired for every desired symbol, including a symbol active on the current WS session.</summary>
    public static IReadOnlySet<string> SelectClosedGapSymbols(IEnumerable<string> desired) =>
        new HashSet<string>(desired, StringComparer.Ordinal);

    public static DateTimeOffset? SelectNextWindow(IEnumerable<DateTimeOffset> starts, DateTimeOffset? after)
    {
        var ordered = starts.Distinct().Order().ToArray();
        if (ordered.Length == 0) return null;
        return after is null ? ordered[0] : ordered.FirstOrDefault(start => start > after, ordered[0]);
    }

    public static IReadOnlySet<string> ConfirmedAvailableSymbols(TwelveDataTimeSeriesResult result,
        DateTimeOffset windowStart, DateTimeOffset windowEnd)
    {
        TwelveDataTimeSeriesParser.ValidateRange(windowStart, windowEnd);
        var interval = TwelveDataTimeSeriesParser.Interval;
        var maximumBars = checked((int)((windowEnd - windowStart).Ticks / interval.Ticks));
        return result.Series.Where(series =>
                !result.Errors.ContainsKey(series.Key) &&
                series.Value.Count <= maximumBars &&
                series.Value.Select(bar => bar.Start).Distinct().Count() == series.Value.Count &&
                series.Value.All(bar => bar.Symbol == series.Key && bar.Start >= windowStart &&
                                        bar.End <= windowEnd && bar.End == bar.Start + interval &&
                                        bar.Start.Ticks % interval.Ticks == 0))
            .Select(series => series.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    public static IReadOnlySet<string> ConfirmIncompleteWindow(
        HashSet<TwelveDataCandleRecoveryWindow> pending,
        TwelveDataTimeSeriesResult result,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd)
    {
        var confirmed = ConfirmedAvailableSymbols(result, windowStart, windowEnd);
        pending.RemoveWhere(window => window.WindowStart == windowStart && window.WindowEnd == windowEnd &&
                                      confirmed.Contains(window.Symbol));
        return confirmed;
    }
}

public sealed class TwelveDataHistoricalSessionConfirmations
{
    private readonly int lookbackHours;
    private readonly HashSet<(string Symbol, DateTimeOffset WindowStart)> confirmed = new();

    public TwelveDataHistoricalSessionConfirmations(int lookbackHours)
    {
        if (lookbackHours <= 0)
            throw new ArgumentOutOfRangeException(nameof(lookbackHours));
        this.lookbackHours = lookbackHours;
    }

    public int Count => confirmed.Count;

    public bool IsConfirmed(string symbol, DateTimeOffset windowStart)
    {
        _ = TwelveDataSymbols.ToProvider(symbol);
        ValidateHour(windowStart, nameof(windowStart));
        return confirmed.Contains((symbol, windowStart));
    }

    public IReadOnlySet<string> ConfirmAvailable(TwelveDataTimeSeriesResult result,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, DateTimeOffset closedHourEnd)
    {
        ValidateHour(windowStart, nameof(windowStart));
        if (windowEnd != windowStart.AddHours(1))
            throw new ArgumentException("Historical confirmation must cover one exact UTC hour.", nameof(windowEnd));
        Prune(closedHourEnd);
        var symbols = TwelveDataRecoveryPlanner.ConfirmedAvailableSymbols(result, windowStart, windowEnd);
        if (windowStart >= closedHourEnd.AddHours(-lookbackHours) && windowStart < closedHourEnd)
            foreach (var symbol in symbols)
                confirmed.Add((symbol, windowStart));
        return symbols;
    }

    public void Prune(DateTimeOffset closedHourEnd)
    {
        ValidateHour(closedHourEnd, nameof(closedHourEnd));
        var oldest = closedHourEnd.AddHours(-lookbackHours);
        confirmed.RemoveWhere(item => item.WindowStart < oldest || item.WindowStart >= closedHourEnd);
    }

    private static void ValidateHour(DateTimeOffset value, string parameterName)
    {
        if (value.Offset != TimeSpan.Zero || value.Ticks % TimeSpan.TicksPerHour != 0)
            throw new ArgumentException("Historical confirmation boundaries must be exact UTC hours.", parameterName);
    }
}

public sealed class TwelveDataRecoveryCursor
{
    private readonly int lookbackHours;
    private int nextOffset = 1;

    public TwelveDataRecoveryCursor(int lookbackHours)
    {
        if (lookbackHours <= 0)
            throw new ArgumentOutOfRangeException(nameof(lookbackHours));
        this.lookbackHours = lookbackHours;
    }

    /// <summary>Newest-first fair rotation; every attempted gap advances even when REST returns empty or fails.</summary>
    public int NextOffset()
    {
        var result = nextOffset;
        nextOffset = nextOffset == lookbackHours ? 1 : nextOffset + 1;
        return result;
    }
}

public static class TwelveDataWebSocketActions
{
    public static string Subscribe(IEnumerable<string> internalSymbols)
    {
        var requested = internalSymbols.Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            throw new ArgumentException("At least one Twelve Data subscription symbol is required.", nameof(internalSymbols));
        foreach (var symbol in requested)
            TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        var symbols = requested.Select(TwelveDataSymbols.ToProvider).ToArray();
        return JsonSerializer.Serialize(new
        {
            action = "subscribe",
            @params = new { symbols = string.Join(',', symbols) }
        });
    }

    public static string Heartbeat() => JsonSerializer.Serialize(new { action = "heartbeat" });
}

public sealed record TwelveDataCandleRecoveryWindow(
    string Symbol,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd);

public sealed record TwelveDataCandleDrainResult(
    IReadOnlyList<QuoteCandle> Candles,
    IReadOnlyList<TwelveDataCandleRecoveryWindow> RecoveryWindows);

/// <summary>Aggregates price ticks into immutable UTC [start,end) 15-minute candles.</summary>
public sealed class TwelveDataCandleAggregator
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private readonly object sync = new();
    private readonly Dictionary<CandleKey, Accumulator> pending = new();
    private readonly Dictionary<CandleKey, DateTimeOffset> finalized = new();
    private readonly HashSet<string> desiredSymbols = new(StringComparer.Ordinal);
    private bool coverageTracking;
    private bool connected;
    private DateTimeOffset connectionStartedAt;
    private DateTimeOffset nextTrackedWindow;

    public void BeginSession(DateTimeOffset requestedAt, IEnumerable<string> symbols)
    {
        ValidateUtc(requestedAt, nameof(requestedAt));
        var requested = symbols.Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            throw new ArgumentException("At least one Twelve Data session symbol is required.", nameof(symbols));
        foreach (var symbol in requested) TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);

        lock (sync)
        {
            desiredSymbols.Clear();
            desiredSymbols.UnionWith(requested);
            if (!coverageTracking)
            {
                coverageTracking = true;
                nextTrackedWindow = Floor(requestedAt);
            }
            connected = false;
        }
    }

    public void ActivateSession(DateTimeOffset subscribedAt)
    {
        ValidateUtc(subscribedAt, nameof(subscribedAt));
        lock (sync)
        {
            if (!coverageTracking)
                throw new InvalidOperationException("BeginSession must be called before activating a Twelve Data session.");
            if (connected) return;
            connected = true;
            connectionStartedAt = subscribedAt;
            foreach (var item in pending)
            {
                if (item.Key.Start < subscribedAt && subscribedAt <= item.Key.Start + Interval)
                    item.Value.MarkIncomplete();
            }
        }
    }

    public void StartSession(DateTimeOffset connectedAt, IEnumerable<string> symbols)
    {
        BeginSession(connectedAt, symbols);
        ActivateSession(connectedAt);
    }

    public void EndSession(DateTimeOffset disconnectedAt)
    {
        ValidateUtc(disconnectedAt, nameof(disconnectedAt));
        lock (sync)
        {
            if (!coverageTracking) return;
            connected = false;
            foreach (var item in pending)
            {
                if (item.Key.Start < disconnectedAt && disconnectedAt < item.Key.Start + Interval)
                    item.Value.MarkIncomplete();
            }
        }
    }

    public bool Add(TwelveDataPriceEvent price)
    {
        ArgumentNullException.ThrowIfNull(price);
        TwelveDataSymbols.RequireSupportedInternalSymbol(price.Symbol);
        if (price.Timestamp.Offset != TimeSpan.Zero || price.Price <= 0)
            throw new ArgumentException("Twelve Data candle ticks must contain a positive price and UTC timestamp.", nameof(price));

        var key = new CandleKey(price.Symbol, Floor(price.Timestamp));
        lock (sync)
        {
            if (finalized.ContainsKey(key)) return false;
            if (!pending.TryGetValue(key, out var candle)) pending[key] = candle = new();
            if (coverageTracking && (!connected || connectionStartedAt > key.Start))
                candle.MarkIncomplete();
            return candle.Add(price.Timestamp, price.Price);
        }
    }

    public void MarkInvalidTick(string symbol, DateTimeOffset receivedAt)
    {
        TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        ValidateUtc(receivedAt, nameof(receivedAt));
        var key = new CandleKey(symbol, Floor(receivedAt));
        lock (sync)
        {
            if (!coverageTracking || finalized.ContainsKey(key)) return;
            if (!pending.TryGetValue(key, out var candle)) pending[key] = candle = new();
            candle.MarkIncomplete();
        }
    }

    public IReadOnlyList<QuoteCandle> DrainClosed(DateTimeOffset now) =>
        DrainClosedWithCompleteness(now).Candles;

    public TwelveDataCandleDrainResult DrainClosedWithCompleteness(DateTimeOffset now)
    {
        ValidateUtc(now, nameof(now));

        lock (sync)
        {
            if (coverageTracking)
                return DrainTracked(now);

            var ready = pending.Where(x => x.Key.Start + Interval <= now)
                .OrderBy(x => x.Key.Symbol, StringComparer.Ordinal)
                .ThenBy(x => x.Key.Start)
                .ToArray();
            var candles = new List<QuoteCandle>(ready.Length);
            foreach (var item in ready)
            {
                candles.Add(item.Value.Build(item.Key.Symbol, item.Key.Start, now));
                pending.Remove(item.Key);
                finalized[item.Key] = item.Key.Start + Interval;
            }

            var retentionStart = now - TimeSpan.FromDays(2);
            foreach (var expired in finalized.Where(x => x.Value < retentionStart).Select(x => x.Key).ToArray())
                finalized.Remove(expired);
            return new TwelveDataCandleDrainResult(candles, Array.Empty<TwelveDataCandleRecoveryWindow>());
        }
    }

    private TwelveDataCandleDrainResult DrainTracked(DateTimeOffset now)
    {
        var candles = new List<QuoteCandle>();
        var recovery = new List<TwelveDataCandleRecoveryWindow>();
        while (nextTrackedWindow + Interval <= now)
        {
            foreach (var symbol in desiredSymbols.Order(StringComparer.Ordinal))
            {
                var key = new CandleKey(symbol, nextTrackedWindow);
                if (!pending.Remove(key, out var candle) || candle.IsIncomplete ||
                    !candle.HasEveryMinute(key.Start, key.Start + Interval))
                    recovery.Add(new TwelveDataCandleRecoveryWindow(symbol, key.Start, key.Start + Interval));
                else
                    candles.Add(candle.Build(symbol, key.Start, now));
                finalized[key] = key.Start + Interval;
            }
            nextTrackedWindow += Interval;
        }

        var retentionStart = now - TimeSpan.FromDays(2);
        foreach (var expired in finalized.Where(x => x.Value < retentionStart).Select(x => x.Key).ToArray())
            finalized.Remove(expired);
        return new TwelveDataCandleDrainResult(candles, recovery);
    }

    private static DateTimeOffset Floor(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % Interval.Ticks, TimeSpan.Zero);

    private static void ValidateUtc(DateTimeOffset value, string parameterName)
    {
        if (value.Offset != TimeSpan.Zero)
            throw new ArgumentException("Twelve Data candle session times must be UTC.", parameterName);
    }

    private readonly record struct CandleKey(string Symbol, DateTimeOffset Start);

    private sealed class Accumulator
    {
        private readonly HashSet<(DateTimeOffset Timestamp, decimal Price)> seen = new();
        private readonly List<(DateTimeOffset Timestamp, decimal Price)> prices = new();
        private readonly HashSet<DateTimeOffset> coveredMinutes = new();
        private decimal high;
        private decimal low;
        public bool IsIncomplete { get; private set; }

        public void MarkIncomplete() => IsIncomplete = true;

        public bool Add(DateTimeOffset timestamp, decimal price)
        {
            if (!seen.Add((timestamp, price))) return false;
            prices.Add((timestamp, price));
            coveredMinutes.Add(new DateTimeOffset(
                timestamp.Year, timestamp.Month, timestamp.Day, timestamp.Hour, timestamp.Minute, 0,
                TimeSpan.Zero));
            if (prices.Count == 1) high = low = price;
            else
            {
                high = Math.Max(high, price);
                low = Math.Min(low, price);
            }
            return true;
        }

        public bool HasEveryMinute(DateTimeOffset start, DateTimeOffset end)
        {
            for (var minute = start; minute < end; minute = minute.AddMinutes(1))
                if (!coveredMinutes.Contains(minute)) return false;
            return true;
        }

        public QuoteCandle Build(string symbol, DateTimeOffset start, DateTimeOffset retrievedAt)
        {
            var firstTimestamp = prices.Min(x => x.Timestamp);
            var lastTimestamp = prices.Max(x => x.Timestamp);
            var open = prices.First(x => x.Timestamp == firstTimestamp).Price;
            var close = prices.Last(x => x.Timestamp == lastTimestamp).Price;
            return QuoteCandle.Create("twelvedata", symbol, "15m", start, start + Interval,
                open, high, low, close, null, "websocket", retrievedAt);
        }
    }
}

public static class QuoteCandleRollup
{
    public static DateTimeOffset WindowStartFor(string interval, DateTimeOffset instant)
    {
        if (instant.Offset != TimeSpan.Zero)
            throw new ArgumentException("Quote rollup boundaries must be UTC.", nameof(instant));
        return QuoteCandle.NormalizeInterval(interval) switch
        {
            "1h" => new DateTimeOffset(instant.Year, instant.Month, instant.Day, instant.Hour, 0, 0, TimeSpan.Zero),
            "4h" => new DateTimeOffset(instant.Year, instant.Month, instant.Day, instant.Hour / 4 * 4, 0, 0, TimeSpan.Zero),
            "1d" => new DateTimeOffset(instant.Year, instant.Month, instant.Day, 0, 0, 0, TimeSpan.Zero),
            "1mo" => new DateTimeOffset(instant.Year, instant.Month, 1, 0, 0, 0, TimeSpan.Zero),
            _ => throw new ArgumentException("Only 1h, 4h, 1d, and 1mo rollups are supported.", nameof(interval))
        };
    }

    public static QuoteCandle? Build(string interval, DateTimeOffset windowStart,
        IEnumerable<QuoteCandle> exact15Minutes, DateTimeOffset retrievedAt)
    {
        var normalizedInterval = QuoteCandle.NormalizeInterval(interval);
        if (normalizedInterval == "15m" || !QuoteCandle.IsExactUtcWindow(normalizedInterval, windowStart,
                QuoteCandle.WindowEndFor(normalizedInterval, windowStart)))
            throw new ArgumentException("Quote rollup target must be an exact UTC 1h, 4h, 1d, or 1mo window.", nameof(interval));

        var targetEnd = QuoteCandle.WindowEndFor(normalizedInterval, windowStart);
        var candles = exact15Minutes.OrderBy(x => x.WindowStart).ToArray();
        if (candles.Length == 0) return null;
        var first = candles[0];
        if (candles.Any(x => x.Provider != first.Provider || x.Symbol != first.Symbol || x.Interval != "15m" ||
                             x.WindowStart < windowStart || x.WindowEnd > targetEnd ||
                             !QuoteCandle.IsExactUtcWindow("15m", x.WindowStart, x.WindowEnd)) ||
            candles.Select(x => x.WindowStart).Distinct().Count() != candles.Length)
            throw new ArgumentException("Rollups require unique exact 15-minute candles from one provider and symbol.", nameof(exact15Minutes));

        var expectedCount = checked((int)((targetEnd - windowStart).Ticks / TimeSpan.FromMinutes(15).Ticks));
        if (candles.Length != expectedCount ||
            candles.Where((candle, index) => candle.WindowStart != windowStart.AddMinutes(index * 15)).Any())
            return null;

        decimal? volume = candles.All(x => x.Volume.HasValue) ? candles.Sum(x => x.Volume!.Value) : null;
        return QuoteCandle.Create(first.Provider, first.Symbol, normalizedInterval, windowStart, targetEnd,
            first.Open, candles.Max(x => x.High), candles.Min(x => x.Low), candles[^1].Close,
            volume, "derived-15m", retrievedAt);
    }
}

public static class QuoteCandlePersistence
{
    private const int PostgreSqlBatchSize = 500;
    private const int ColumnCount = 13;

    public static IReadOnlyList<QuoteCandle> FromBars(IEnumerable<TwelveDataBar> bars, DateTimeOffset retrievedAt,
        string source = "rest") => bars.Select(x => QuoteCandle.Create("twelvedata", x.Symbol, "15m", x.Start, x.End,
        x.Open, x.High, x.Low, x.Close, x.Volume, source, retrievedAt)).ToArray();

    /// <summary>Inserts unseen candle identities only; existing provider evidence is never rewritten.</summary>
    public static async Task<int> PersistAsync(PredictionMarketDbContext db, IEnumerable<QuoteCandle> candles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var unique = candles.GroupBy(Identity.From).Select(x => x.First()).ToArray();
        if (unique.Length == 0) return 0;

        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            var inserted = 0;
            foreach (var batch in unique.Chunk(PostgreSqlBatchSize))
            {
                var sql = new StringBuilder("""
                    INSERT INTO quote_candles
                        ("Id", "Provider", "Symbol", "Interval", "WindowStart", "WindowEnd",
                         "Open", "High", "Low", "Close", "Volume", "Source", "RetrievedAt")
                    VALUES
                    """);
                var parameters = new object[batch.Length * ColumnCount];
                for (var row = 0; row < batch.Length; row++)
                {
                    if (row > 0) sql.Append(',');
                    sql.Append('(');
                    for (var column = 0; column < ColumnCount; column++)
                    {
                        if (column > 0) sql.Append(',');
                        sql.Append('{').Append(row * ColumnCount + column).Append('}');
                    }
                    sql.Append(')');

                    var candle = batch[row];
                    var offset = row * ColumnCount;
                    parameters[offset] = candle.Id;
                    parameters[offset + 1] = candle.Provider;
                    parameters[offset + 2] = candle.Symbol;
                    parameters[offset + 3] = candle.Interval;
                    parameters[offset + 4] = candle.WindowStart;
                    parameters[offset + 5] = candle.WindowEnd;
                    parameters[offset + 6] = candle.Open;
                    parameters[offset + 7] = candle.High;
                    parameters[offset + 8] = candle.Low;
                    parameters[offset + 9] = candle.Close;
                    parameters[offset + 10] = candle.Volume is { } volume
                        ? volume
                        : new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Numeric, Value = DBNull.Value };
                    parameters[offset + 11] = candle.Source;
                    parameters[offset + 12] = candle.RetrievedAt;
                }
                sql.Append(" ON CONFLICT (\"Provider\", \"Symbol\", \"Interval\", \"WindowStart\") DO NOTHING");
                inserted += await db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters, cancellationToken);
            }
            return inserted;
        }

        var providers = unique.Select(x => x.Provider).Distinct().ToArray();
        var symbols = unique.Select(x => x.Symbol).Distinct().ToArray();
        var intervals = unique.Select(x => x.Interval).Distinct().ToArray();
        var starts = unique.Select(x => x.WindowStart).Distinct().ToArray();
        var existingRows = await db.QuoteCandles.AsNoTracking()
            .Where(x => providers.Contains(x.Provider) && symbols.Contains(x.Symbol) &&
                        intervals.Contains(x.Interval) && starts.Contains(x.WindowStart))
            .Select(x => new { x.Provider, x.Symbol, x.Interval, x.WindowStart })
            .ToListAsync(cancellationToken);
        var existing = existingRows.Select(x => new Identity(x.Provider, x.Symbol, x.Interval, x.WindowStart)).ToHashSet();
        var missing = unique.Where(x => !existing.Contains(Identity.From(x))).ToArray();
        if (missing.Length == 0) return 0;

        db.QuoteCandles.AddRange(missing);
        await db.SaveChangesAsync(cancellationToken);
        return missing.Length;
    }

    private readonly record struct Identity(string Provider, string Symbol, string Interval, DateTimeOffset Start)
    {
        public static Identity From(QuoteCandle candle) =>
            new(candle.Provider, candle.Symbol, candle.Interval, candle.WindowStart);
    }
}
