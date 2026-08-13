using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace PredictionMarket.Infrastructure.Automation;

public static class TwelveDataSymbols
{
    private static readonly IReadOnlyList<string> SupportedSymbols =
        Array.AsReadOnly(["EUR-USD", "XAU-USD"]);

    private static readonly IReadOnlyDictionary<string, string> InternalToProvider =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["EUR-USD"] = "EUR/USD",
            ["GBP-USD"] = "GBP/USD",
            ["USD-JPY"] = "USD/JPY",
            ["AUD-USD"] = "AUD/USD",
            ["XAU-USD"] = "XAU/USD",
            ["XAG-USD"] = "XAG/USD",
            ["WTI-USD"] = "WTI/USD",
            ["XBR-USD"] = "XBR/USD"
        });

    private static readonly IReadOnlyDictionary<string, string> ProviderToInternal =
        new ReadOnlyDictionary<string, string>(InternalToProvider.ToDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal));

    public static IReadOnlyList<string> SupportedInternalSymbols => SupportedSymbols;

    public static bool IsSupportedInternalSymbol(string? internalSymbol) =>
        internalSymbol is not null && SupportedSymbols.Contains(internalSymbol, StringComparer.Ordinal);

    public static string ToProvider(string internalSymbol) =>
        InternalToProvider.TryGetValue(internalSymbol, out var providerSymbol)
            ? providerSymbol
            : throw new ArgumentException($"Unsupported Twelve Data symbol '{internalSymbol}'.", nameof(internalSymbol));

    public static string FromProvider(string providerSymbol) =>
        ProviderToInternal.TryGetValue(providerSymbol, out var internalSymbol)
            ? internalSymbol
            : throw new ArgumentException($"Unsupported Twelve Data provider symbol '{providerSymbol}'.", nameof(providerSymbol));

    public static bool TryFromProvider(string? providerSymbol, out string internalSymbol)
    {
        if (providerSymbol is not null && ProviderToInternal.TryGetValue(providerSymbol, out var mapped))
        {
            internalSymbol = mapped;
            return true;
        }

        internalSymbol = string.Empty;
        return false;
    }

    internal static void RequireSupportedInternalSymbol(string internalSymbol)
    {
        if (!IsSupportedInternalSymbol(internalSymbol))
            throw new ArgumentException($"Unsupported Twelve Data production symbol '{internalSymbol}'.",
                nameof(internalSymbol));
    }
}

public static class TwelveDataEndpoints
{
    private const string RestHost = "api.twelvedata.com";
    private const string WebSocketHost = "ws.twelvedata.com";
    private const string WebSocketPath = "/v1/quotes/price";

    public static Uri ValidateRestBaseAddress(Uri address) =>
        ValidateCredentialFreeAddress(address, Uri.UriSchemeHttps, RestHost, "/");

    public static Uri ValidateWebSocketBaseAddress(Uri address) =>
        ValidateCredentialFreeAddress(address, "wss", WebSocketHost, WebSocketPath);

    public static Uri CreateTimeSeriesUri(Uri restBaseAddress, IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end) =>
        CreateTimeSeriesUri(restBaseAddress, internalSymbols, start, end,
            TwelveDataTimeSeriesParser.Interval, "15min", allowExistingMarketSymbols: false);

    internal static Uri CreateTimeSeriesUriForExistingMarket(Uri restBaseAddress,
        IEnumerable<string> internalSymbols, DateTimeOffset start, DateTimeOffset end) =>
        CreateTimeSeriesUri(restBaseAddress, internalSymbols, start, end,
            TwelveDataTimeSeriesParser.Interval, "15min", allowExistingMarketSymbols: true);

    public static Uri CreateMinuteTimeSeriesUri(Uri restBaseAddress, IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end) =>
        CreateTimeSeriesUri(restBaseAddress, internalSymbols, start, end,
            TwelveDataTimeSeriesParser.MinuteInterval, "1min", allowExistingMarketSymbols: false);

    private static Uri CreateTimeSeriesUri(Uri restBaseAddress, IEnumerable<string> internalSymbols,
        DateTimeOffset start, DateTimeOffset end, TimeSpan interval, string providerInterval,
        bool allowExistingMarketSymbols)
    {
        var baseAddress = ValidateRestBaseAddress(restBaseAddress);
        TwelveDataTimeSeriesParser.ValidateRange(start, end, interval);
        var symbols = internalSymbols.ToArray();
        if (!allowExistingMarketSymbols)
            foreach (var symbol in symbols)
                TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        var providerSymbols = symbols
            .Select(TwelveDataSymbols.ToProvider)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (providerSymbols.Length == 0)
            throw new ArgumentException("At least one Twelve Data symbol is required.", nameof(internalSymbols));

        var lastCandleStart = end - interval;
        var outputSize = Math.Min(5_000, checked((int)((end - start).Ticks / interval.Ticks)));
        var query = string.Join('&',
            $"symbol={Uri.EscapeDataString(string.Join(',', providerSymbols))}",
            $"interval={providerInterval}",
            $"start_date={Uri.EscapeDataString(start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}",
            $"end_date={Uri.EscapeDataString(lastCandleStart.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}",
            "timezone=UTC",
            "order=ASC",
            $"outputsize={outputSize}");
        return new Uri(baseAddress, $"time_series?{query}");
    }

    private static Uri ValidateCredentialFreeAddress(Uri address, string scheme, string host, string path)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || !string.Equals(address.Scheme, scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(address.IdnHost, host, StringComparison.OrdinalIgnoreCase) || !address.IsDefaultPort ||
            !string.Equals(address.AbsolutePath, path, StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(address.UserInfo) || !string.IsNullOrEmpty(address.Query) ||
            !string.IsNullOrEmpty(address.Fragment))
            throw new ArgumentException($"Expected a credential-free {scheme}://{host}{path} address.", nameof(address));

        return address;
    }
}

public abstract record TwelveDataWebSocketEvent;

public sealed record TwelveDataSubscriptionSuccess(string Symbol, string ProviderSymbol);

public sealed record TwelveDataSubscriptionFailure(string? Symbol, string? ProviderSymbol, string? Code, string Message);

public sealed record TwelveDataSubscribeStatusEvent(
    string Status,
    IReadOnlyList<TwelveDataSubscriptionSuccess> Successes,
    IReadOnlyList<TwelveDataSubscriptionFailure> Failures) : TwelveDataWebSocketEvent;

public sealed record TwelveDataPriceEvent(
    string Symbol,
    string ProviderSymbol,
    DateTimeOffset Timestamp,
    decimal Price,
    decimal? Bid,
    decimal? Ask,
    decimal? DayVolume,
    string? Exchange,
    string? MicCode,
    string? InstrumentType,
    string? Currency,
    string? BaseCurrency,
    string? QuoteCurrency) : TwelveDataWebSocketEvent;

public sealed record TwelveDataHeartbeatEvent(string? Status, DateTimeOffset? Timestamp) : TwelveDataWebSocketEvent;

public sealed record TwelveDataErrorEvent(string? Code, string Message) : TwelveDataWebSocketEvent;

public sealed record TwelveDataWebSocketParseResult(
    TwelveDataWebSocketEvent? Message,
    string? Error,
    string? MalformedPriceSymbol = null)
{
    public bool IsSuccess => Message is not null;

    public static TwelveDataWebSocketParseResult Success(TwelveDataWebSocketEvent message) =>
        new(message, null);

    public static TwelveDataWebSocketParseResult Invalid(string error) => new(null, error);

    public static TwelveDataWebSocketParseResult InvalidPrice(string error, string symbol)
    {
        TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
        return new TwelveDataWebSocketParseResult(null, error, symbol);
    }
}

public static class TwelveDataWebSocketParser
{
    private const int MaximumMessageCharacters = 128_000;

    public static TwelveDataWebSocketParseResult Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumMessageCharacters)
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data WebSocket message is empty or exceeds the safety limit.");

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryRequiredString(root, "event", out var eventName))
                return TwelveDataWebSocketParseResult.Invalid("Twelve Data WebSocket message has no event name.");

            return eventName switch
            {
                "subscribe-status" => ParseSubscribeStatus(root),
                "price" => ParsePrice(root),
                "heartbeat" => ParseHeartbeat(root),
                "error" => ParseError(root),
                _ => TwelveDataWebSocketParseResult.Invalid($"Unsupported Twelve Data WebSocket event '{eventName}'.")
            };
        }
        catch (JsonException)
        {
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data WebSocket message is not valid JSON.");
        }
    }

    private static TwelveDataWebSocketParseResult ParseSubscribeStatus(JsonElement root)
    {
        if (!TryRequiredString(root, "status", out var status) || status is not ("ok" or "warning" or "failed" or "error"))
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data subscription status is missing or invalid.");
        if (!TryOptionalArray(root, "success", out var successEntries) ||
            !TryOptionalArray(root, "fails", out var failureEntries))
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data subscription entries must be arrays.");

        // The provider echoes the whole subscription set of the session. An entry for a symbol this platform does not
        // track is ignored rather than treated as a malformed message: discarding the entire acknowledgement would
        // also discard the REST-fallback bookkeeping for the symbols that were asked about. A structurally broken
        // entry is still invalid.
        var successes = new List<TwelveDataSubscriptionSuccess>();
        foreach (var entry in successEntries)
        {
            if (!TryEntrySymbol(entry, out var providerSymbol))
                return TwelveDataWebSocketParseResult.Invalid("Twelve Data subscription success entry is malformed.");
            if (!TwelveDataSymbols.TryFromProvider(providerSymbol, out var symbol) ||
                !TwelveDataSymbols.IsSupportedInternalSymbol(symbol))
                continue;
            successes.Add(new TwelveDataSubscriptionSuccess(symbol, providerSymbol));
        }

        var failures = new List<TwelveDataSubscriptionFailure>();
        foreach (var entry in failureEntries)
        {
            if (!TryFailure(entry, out var failure))
            {
                if (DescribesAnUntrackedSymbol(entry)) continue;
                return TwelveDataWebSocketParseResult.Invalid("Twelve Data subscription failure entry is malformed.");
            }

            failures.Add(failure);
        }

        if (status == "error" && failures.Count == 0 && TryRequiredString(root, "message", out var message))
            failures.Add(new TwelveDataSubscriptionFailure(null, null, ReadScalar(root, "code"), message));

        return TwelveDataWebSocketParseResult.Success(new TwelveDataSubscribeStatusEvent(status, successes, failures));
    }

    private static TwelveDataWebSocketParseResult ParsePrice(JsonElement root)
    {
        if (!TryRequiredString(root, "symbol", out var providerSymbol) ||
            !TwelveDataSymbols.TryFromProvider(providerSymbol, out var symbol) ||
            !TwelveDataSymbols.IsSupportedInternalSymbol(symbol))
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data price event contains an unsupported symbol.");
        if (!TryTimestamp(root, "timestamp", required: true, out var timestamp))
            return TwelveDataWebSocketParseResult.InvalidPrice(
                "Twelve Data price event contains an invalid Unix timestamp.", symbol);
        if (!TryRequiredPositiveDecimal(root, "price", out var price) ||
            !TryOptionalDecimal(root, "bid", positive: true, out var bid) ||
            !TryOptionalDecimal(root, "ask", positive: true, out var ask) ||
            !TryOptionalDecimal(root, "day_volume", positive: false, out var dayVolume))
            return TwelveDataWebSocketParseResult.InvalidPrice(
                "Twelve Data price event contains an invalid price or volume.", symbol);
        if (!TryOptionalString(root, "exchange", out var exchange) || !TryOptionalString(root, "mic_code", out var micCode) ||
            !TryOptionalString(root, "type", out var instrumentType) || !TryOptionalString(root, "currency", out var currency) ||
            !TryOptionalString(root, "base", out var baseCurrency) || !TryOptionalString(root, "quote", out var quoteCurrency))
            return TwelveDataWebSocketParseResult.InvalidPrice(
                "Twelve Data price event contains invalid metadata.", symbol);

        return TwelveDataWebSocketParseResult.Success(new TwelveDataPriceEvent(symbol, providerSymbol, timestamp!.Value,
            price, bid, ask, dayVolume, exchange, micCode, instrumentType, currency, baseCurrency, quoteCurrency));
    }

    private static TwelveDataWebSocketParseResult ParseHeartbeat(JsonElement root)
    {
        if (!TryOptionalString(root, "status", out var status) ||
            !TryTimestamp(root, "timestamp", required: false, out var timestamp))
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data heartbeat is malformed.");
        return TwelveDataWebSocketParseResult.Success(new TwelveDataHeartbeatEvent(status, timestamp));
    }

    private static TwelveDataWebSocketParseResult ParseError(JsonElement root)
    {
        if (!TryRequiredString(root, "message", out var message))
            return TwelveDataWebSocketParseResult.Invalid("Twelve Data error event has no message.");
        return TwelveDataWebSocketParseResult.Success(new TwelveDataErrorEvent(ReadScalar(root, "code"), message));
    }

    /// <summary>
    /// True when the entry is well formed but names a symbol outside this platform's allowlist, which the provider may
    /// echo from the wider session.
    /// </summary>
    private static bool DescribesAnUntrackedSymbol(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object &&
        TryEntrySymbol(entry, out var providerSymbol) &&
        (!TwelveDataSymbols.TryFromProvider(providerSymbol, out var symbol) ||
         !TwelveDataSymbols.IsSupportedInternalSymbol(symbol));

    private static bool TryFailure(JsonElement entry, out TwelveDataSubscriptionFailure failure)
    {
        failure = default!;
        if (entry.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.GetString()))
        {
            failure = new TwelveDataSubscriptionFailure(null, null, null, entry.GetString()!);
            return true;
        }

        if (entry.ValueKind != JsonValueKind.Object)
            return false;
        var providerSymbol = TryEntrySymbol(entry, out var parsedSymbol) ? parsedSymbol : null;
        string? symbol = null;
        if (providerSymbol is not null)
        {
            if (!TwelveDataSymbols.TryFromProvider(providerSymbol, out var mappedSymbol) ||
                !TwelveDataSymbols.IsSupportedInternalSymbol(mappedSymbol))
                return false;
            symbol = mappedSymbol;
        }
        var code = ReadScalar(entry, "code");
        var message = ReadScalar(entry, "message") ?? ReadScalar(entry, "error") ?? "Subscription failed.";
        if (providerSymbol is null && code is null && message == "Subscription failed.")
            return false;
        failure = new TwelveDataSubscriptionFailure(symbol, providerSymbol, code, message);
        return true;
    }

    private static bool TryEntrySymbol(JsonElement entry, out string symbol)
    {
        symbol = string.Empty;
        if (entry.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.GetString()))
        {
            symbol = entry.GetString()!;
            return true;
        }

        return entry.ValueKind == JsonValueKind.Object && TryRequiredString(entry, "symbol", out symbol);
    }

    private static bool TryTimestamp(JsonElement root, string property, bool required, out DateTimeOffset? timestamp)
    {
        timestamp = null;
        if (!root.TryGetProperty(property, out var value))
            return !required;
        if (!TryInt64(value, out var seconds) || seconds <= 0)
            return false;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryRequiredPositiveDecimal(JsonElement root, string property, out decimal value)
    {
        value = default;
        return root.TryGetProperty(property, out var element) && TryDecimal(element, out value) && value > 0;
    }

    private static bool TryOptionalDecimal(JsonElement root, string property, bool positive, out decimal? value)
    {
        value = null;
        if (!root.TryGetProperty(property, out var element) || element.ValueKind == JsonValueKind.Null)
            return true;
        if (!TryDecimal(element, out var parsed) || (positive ? parsed <= 0 : parsed < 0))
            return false;
        value = parsed;
        return true;
    }

    internal static bool TryDecimal(JsonElement element, out decimal value)
    {
        value = default;
        return element.ValueKind switch
        {
            JsonValueKind.Number => decimal.TryParse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            JsonValueKind.String => decimal.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static bool TryInt64(JsonElement element, out long value)
    {
        value = default;
        return element.ValueKind switch
        {
            JsonValueKind.Number => long.TryParse(element.GetRawText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            JsonValueKind.String => long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static bool TryRequiredString(JsonElement root, string property, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
            return false;
        value = element.GetString()!;
        return true;
    }

    private static bool TryOptionalString(JsonElement root, string property, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(property, out var element) || element.ValueKind == JsonValueKind.Null)
            return true;
        if (element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString();
        return true;
    }

    private static bool TryOptionalArray(JsonElement root, string property, out IReadOnlyList<JsonElement> values)
    {
        if (!root.TryGetProperty(property, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            values = Array.Empty<JsonElement>();
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            values = Array.Empty<JsonElement>();
            return false;
        }

        values = element.EnumerateArray().ToArray();
        return true;
    }

    private static string? ReadScalar(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element))
            return null;
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null
        };
    }
}

public sealed record TwelveDataBar(
    string Symbol,
    DateTimeOffset Start,
    DateTimeOffset End,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal? Volume);

public sealed record TwelveDataTimeSeriesResult(
    IReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>> Series,
    IReadOnlyDictionary<string, string> Errors)
{
    public bool IsComplete => Errors.Count == 0;
}

public static class TwelveDataTimeSeriesParser
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinuteInterval = TimeSpan.FromMinutes(1);
    private const int MaximumResponseCharacters = 2_000_000;

    public static TwelveDataTimeSeriesResult ParseExact15Minutes(string json, IEnumerable<string> requestedInternalSymbols,
        DateTimeOffset start, DateTimeOffset end) =>
        Parse(json, requestedInternalSymbols, start, end, Interval, "15min", requireComplete: true,
            allowExistingMarketSymbols: false);

    public static TwelveDataTimeSeriesResult ParseAvailable15Minutes(string json,
        IEnumerable<string> requestedInternalSymbols, DateTimeOffset start, DateTimeOffset end) =>
        Parse(json, requestedInternalSymbols, start, end, Interval, "15min", requireComplete: false,
            allowExistingMarketSymbols: false);

    internal static TwelveDataTimeSeriesResult ParseAvailable15MinutesForExistingMarket(string json,
        IEnumerable<string> requestedInternalSymbols, DateTimeOffset start, DateTimeOffset end) =>
        Parse(json, requestedInternalSymbols, start, end, Interval, "15min", requireComplete: false,
            allowExistingMarketSymbols: true);

    public static TwelveDataTimeSeriesResult ParseExactMinutes(string json, IEnumerable<string> requestedInternalSymbols,
        DateTimeOffset start, DateTimeOffset end) =>
        Parse(json, requestedInternalSymbols, start, end, MinuteInterval, "1min", requireComplete: true,
            allowExistingMarketSymbols: false);

    private static TwelveDataTimeSeriesResult Parse(string json, IEnumerable<string> requestedInternalSymbols,
        DateTimeOffset start, DateTimeOffset end, TimeSpan interval, string providerInterval, bool requireComplete,
        bool allowExistingMarketSymbols)
    {
        ValidateRange(start, end, interval);
        var requested = requestedInternalSymbols.Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            throw new ArgumentException("At least one Twelve Data symbol is required.", nameof(requestedInternalSymbols));
        foreach (var symbol in requested)
        {
            if (!allowExistingMarketSymbols)
                TwelveDataSymbols.RequireSupportedInternalSymbol(symbol);
            _ = TwelveDataSymbols.ToProvider(symbol);
        }

        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumResponseCharacters)
            return FailureForAll(requested, "Twelve Data time_series response is empty or exceeds the safety limit.");

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return FailureForAll(requested, "Twelve Data time_series response is not an object.");
            if (IsErrorEnvelope(root))
                return FailureForAll(requested, ReadError(root));

            var series = new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal);
            var errors = new Dictionary<string, string>(StringComparer.Ordinal);
            var isSingleEnvelope = root.TryGetProperty("meta", out _) || root.TryGetProperty("values", out _);
            if (isSingleEnvelope && requested.Length != 1)
                return FailureForAll(requested, "Twelve Data returned a single-series envelope for a batch request.");

            foreach (var symbol in requested)
            {
                var providerSymbol = TwelveDataSymbols.ToProvider(symbol);
                JsonElement envelope;
                if (isSingleEnvelope)
                    envelope = root;
                else if (!root.TryGetProperty(providerSymbol, out envelope))
                {
                    errors[symbol] = "Twelve Data batch response omitted the requested symbol.";
                    continue;
                }

                if (IsErrorEnvelope(envelope))
                {
                    errors[symbol] = ReadError(envelope);
                    continue;
                }

                if (TryParseEnvelope(envelope, symbol, providerSymbol, start, end, interval, providerInterval,
                        requireComplete, out var bars, out var error))
                    series[symbol] = bars;
                else
                    errors[symbol] = error;
            }

            return new TwelveDataTimeSeriesResult(
                new ReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>>(series),
                new ReadOnlyDictionary<string, string>(errors));
        }
        catch (JsonException)
        {
            return FailureForAll(requested, "Twelve Data time_series response is not valid JSON.");
        }
    }

    public static void ValidateRange(DateTimeOffset start, DateTimeOffset end) =>
        ValidateRange(start, end, Interval);

    public static void ValidateRange(DateTimeOffset start, DateTimeOffset end, TimeSpan interval)
    {
        if (interval != Interval && interval != MinuteInterval)
            throw new ArgumentOutOfRangeException(nameof(interval));
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || end <= start ||
            start.Ticks % interval.Ticks != 0 || end.Ticks % interval.Ticks != 0)
            throw new ArgumentException(
                $"Twelve Data time_series range must be a positive, {interval.TotalMinutes:g}-minute-aligned UTC interval.");
    }

    private static bool TryParseEnvelope(JsonElement envelope, string symbol, string providerSymbol,
        DateTimeOffset start, DateTimeOffset end, TimeSpan duration, string providerInterval,
        bool requireComplete, out IReadOnlyList<TwelveDataBar> bars, out string error)
    {
        bars = Array.Empty<TwelveDataBar>();
        error = string.Empty;
        if (!envelope.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object ||
            !TryString(meta, "symbol", out var responseSymbol) || responseSymbol != providerSymbol ||
            !TryString(meta, "interval", out var interval) || interval != providerInterval ||
            (meta.TryGetProperty("timezone", out _) &&
             (!TryString(meta, "timezone", out var timezone) || timezone != "UTC")))
            return Fail($"Twelve Data metadata does not match the requested symbol, {providerInterval} interval, and UTC timezone.", out error);
        if (!envelope.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
            return Fail("Twelve Data time_series values are missing.", out error);

        var parsed = new List<TwelveDataBar>();
        var starts = new HashSet<DateTimeOffset>();
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object || !TryUtcDateTime(value, out var candleStart) ||
                candleStart < start || candleStart >= end || candleStart.Ticks % duration.Ticks != 0 ||
                !starts.Add(candleStart) || !TryPositiveDecimal(value, "open", out var open) ||
                !TryPositiveDecimal(value, "high", out var high) || !TryPositiveDecimal(value, "low", out var low) ||
                !TryPositiveDecimal(value, "close", out var close) ||
                high < Math.Max(open, close) || low > Math.Min(open, close) || low > high ||
                !TryVolume(value, out var volume))
                return Fail($"Twelve Data returned a malformed, duplicate, out-of-range, or inconsistent {providerInterval} candle.", out error);
            parsed.Add(new TwelveDataBar(symbol, candleStart, candleStart + duration, open, high, low, close, volume));
        }

        var expectedCount = checked((int)((end - start).Ticks / duration.Ticks));
        if (requireComplete && parsed.Count != expectedCount)
            return Fail($"Twelve Data did not return every exact requested {providerInterval} candle.", out error);
        parsed.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        if (requireComplete)
        {
            for (var index = 0; index < parsed.Count; index++)
            {
                if (parsed[index].Start != start + duration * index)
                    return Fail($"Twelve Data did not return every exact requested {providerInterval} candle.", out error);
            }
        }

        bars = parsed.AsReadOnly();
        return true;
    }

    private static bool TryUtcDateTime(JsonElement value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (!TryString(value, "datetime", out var text))
            return false;
        return DateTimeOffset.TryParseExact(text,
            ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp) &&
            timestamp.Offset == TimeSpan.Zero;
    }

    private static bool TryPositiveDecimal(JsonElement root, string property, out decimal value)
    {
        value = default;
        return root.TryGetProperty(property, out var element) && TwelveDataWebSocketParser.TryDecimal(element, out value) && value > 0;
    }

    private static bool TryVolume(JsonElement root, out decimal? volume)
    {
        volume = null;
        if (!root.TryGetProperty("volume", out var value) || value.ValueKind == JsonValueKind.Null)
            return true;
        if (!TwelveDataWebSocketParser.TryDecimal(value, out var parsed) || parsed < 0)
            return false;
        volume = parsed;
        return true;
    }

    private static bool TryString(JsonElement root, string property, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
            return false;
        value = element.GetString()!;
        return true;
    }

    private static bool IsErrorEnvelope(JsonElement envelope) =>
        envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("status", out var status) &&
        status.ValueKind == JsonValueKind.String && status.GetString() == "error";

    private static string ReadError(JsonElement envelope)
    {
        var message = envelope.TryGetProperty("message", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        return string.IsNullOrWhiteSpace(message) ? "Twelve Data returned an error for the requested symbol." : message;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static TwelveDataTimeSeriesResult FailureForAll(IEnumerable<string> symbols, string error)
    {
        var errors = symbols.ToDictionary(x => x, _ => error, StringComparer.Ordinal);
        return new TwelveDataTimeSeriesResult(
            new ReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>>(new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal)),
            new ReadOnlyDictionary<string, string>(errors));
    }
}

public sealed class TwelveDataCreditLimiter
{
    private readonly object sync = new();
    private readonly TimeProvider clock;
    private readonly int creditsPerMinute;
    private readonly int creditsPerDay;
    private readonly IServiceScopeFactory? scopeFactory;
    private DateTimeOffset currentMinute;
    private DateOnly currentDay;
    private int minuteCredits;
    private int dailyCredits;

    public TwelveDataCreditLimiter(TimeProvider clock, int creditsPerMinute = 8, int creditsPerDay = 800,
        IServiceScopeFactory? scopeFactory = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (creditsPerMinute <= 0)
            throw new ArgumentOutOfRangeException(nameof(creditsPerMinute));
        if (creditsPerDay <= 0)
            throw new ArgumentOutOfRangeException(nameof(creditsPerDay));
        this.clock = clock;
        this.creditsPerMinute = creditsPerMinute;
        this.creditsPerDay = creditsPerDay;
        this.scopeFactory = scopeFactory;
        var now = clock.GetUtcNow();
        currentMinute = StartOfMinute(now);
        currentDay = DateOnly.FromDateTime(now.UtcDateTime);
    }

    public bool TryAcquire(int credits, out TimeSpan retryAfter)
        => TryAcquire(credits, reserveMinuteCredits: 0, reserveDailyCredits: 0, out retryAfter);

    public bool TryAcquireBackground(int credits, out TimeSpan retryAfter)
    {
        var reserveMinute = Math.Min(1, creditsPerMinute);
        var reserveDaily = Math.Min(creditsPerDay, Math.Max(1, creditsPerDay / 4));
        return TryAcquire(credits, reserveMinute, reserveDaily, out retryAfter);
    }

    public async Task<TwelveDataCreditReservation> TryAcquireAsync(int credits, bool background,
        CancellationToken cancellationToken = default)
    {
        ValidateCredits(credits);
        var reserveMinute = background ? Math.Min(1, creditsPerMinute) : 0;
        var reserveDaily = background ? Math.Min(creditsPerDay, Math.Max(1, creditsPerDay / 4)) : 0;
        if (!TryAcquireMinute(credits, reserveMinute, out var retryAfter))
            return new TwelveDataCreditReservation(false, retryAfter);

        if (scopeFactory is null)
            return TryAcquireDaily(credits, reserveDaily, out retryAfter)
                ? new TwelveDataCreditReservation(true, TimeSpan.Zero)
                : new TwelveDataCreditReservation(false, retryAfter);

        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TwelveDataDailyCreditLedger>()
            .TryReserveAsync(credits, creditsPerMinute, reserveMinute, creditsPerDay, reserveDaily,
                cancellationToken);
    }

    private bool TryAcquire(int credits, int reserveMinuteCredits, int reserveDailyCredits,
        out TimeSpan retryAfter)
    {
        ValidateCredits(credits);

        lock (sync)
        {
            var now = clock.GetUtcNow();
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            if (day != currentDay)
            {
                currentDay = day;
                dailyCredits = 0;
            }

            var minute = StartOfMinute(now);
            if (minute != currentMinute)
            {
                currentMinute = minute;
                minuteCredits = 0;
            }

            if (dailyCredits + credits > creditsPerDay - reserveDailyCredits)
            {
                retryAfter = new DateTimeOffset(currentDay.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) - now;
                return false;
            }

            if (minuteCredits + credits > creditsPerMinute - reserveMinuteCredits)
            {
                retryAfter = currentMinute + TimeSpan.FromMinutes(1) - now;
                return false;
            }

            minuteCredits += credits;
            dailyCredits += credits;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    private bool TryAcquireMinute(int credits, int reserveCredits, out TimeSpan retryAfter)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            var minute = StartOfMinute(now);
            if (minute != currentMinute)
            {
                currentMinute = minute;
                minuteCredits = 0;
            }

            if (minuteCredits + credits > creditsPerMinute - reserveCredits)
            {
                retryAfter = currentMinute + TimeSpan.FromMinutes(1) - now;
                return false;
            }

            minuteCredits += credits;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    private bool TryAcquireDaily(int credits, int reserveCredits, out TimeSpan retryAfter)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            if (day != currentDay)
            {
                currentDay = day;
                dailyCredits = 0;
            }

            if (dailyCredits + credits > creditsPerDay - reserveCredits)
            {
                retryAfter = UntilNextUtcDay(now);
                return false;
            }

            dailyCredits += credits;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    private void ValidateCredits(int credits)
    {
        if (credits is <= 0 || credits > creditsPerMinute || credits > creditsPerDay)
            throw new ArgumentOutOfRangeException(nameof(credits));
    }

    private static TimeSpan UntilNextUtcDay(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        return new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) - now;
    }

    private static DateTimeOffset StartOfMinute(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, TimeSpan.Zero);
}

public readonly record struct TwelveDataCreditReservation(bool Acquired, TimeSpan RetryAfter);
