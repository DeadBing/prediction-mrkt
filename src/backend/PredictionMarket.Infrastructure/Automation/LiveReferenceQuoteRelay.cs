using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace PredictionMarket.Infrastructure.Automation;

public sealed record LiveReferenceQuote(string Provider, string Symbol, DateTimeOffset At, decimal Price)
{
    public static LiveReferenceQuote FromTwelveData(TwelveDataPriceEvent price) =>
        new("twelvedata", price.Symbol, price.Timestamp.ToUniversalTime(), price.Price);
}

public sealed class LiveReferenceQuoteTransportOptions
{
    public const string ChannelName = "prediction_market_reference_price_v1";

    private LiveReferenceQuoteTransportOptions(string connectionString, bool enabled)
    {
        ConnectionString = connectionString;
        Enabled = enabled;
    }

    public bool Enabled { get; }

    public string ConnectionString { get; }

    public static LiveReferenceQuoteTransportOptions Read(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? "Host=localhost;Port=5432;Database=prediction_market;Username=postgres;Password=postgres";
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (!settings.ShouldSerialize("Keepalive")) settings.KeepAlive = 30;
        var enabled = configuration.GetValue<bool?>("ReferenceQuotes:Enabled") ?? configuration.GetValue("ForexAutomation:Enabled", false);
        return new LiveReferenceQuoteTransportOptions(settings.ConnectionString, enabled);
    }
}

public static class LiveReferenceQuoteProtocol
{
    private const int MaximumPayloadCharacters = 512;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool IsValid(LiveReferenceQuote? quote) =>
        quote is
        {
            Provider: "twelvedata",
            At.Offset: { } offset,
            Price: > 0
        } &&
        offset == TimeSpan.Zero &&
        TwelveDataSymbols.IsSupportedInternalSymbol(quote.Symbol);

    public static string Serialize(LiveReferenceQuote quote)
    {
        if (!IsValid(quote)) throw new ArgumentException("Live reference quote is invalid.", nameof(quote));
        return JsonSerializer.Serialize(new WireQuote(
            quote.Provider,
            quote.Symbol,
            quote.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            quote.Price), JsonOptions);
    }

    public static bool TryDeserialize(string? payload, out LiveReferenceQuote quote)
    {
        quote = null!;
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > MaximumPayloadCharacters) return false;

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("provider", out var providerElement) ||
                providerElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("symbol", out var symbolElement) ||
                symbolElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("at", out var atElement) ||
                atElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("price", out var priceElement) ||
                !priceElement.TryGetDecimal(out var price))
                return false;

            var provider = providerElement.GetString();
            var symbol = symbolElement.GetString();
            var atText = atElement.GetString();
            if (provider is null || symbol is null || atText is null ||
                !atText.EndsWith('Z') ||
                !DateTimeOffset.TryParse(atText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
                return false;

            var candidate = new LiveReferenceQuote(provider, symbol, at, price);
            if (!IsValid(candidate)) return false;
            quote = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record WireQuote(string Provider, string Symbol, string At, decimal Price);
}

public static class LiveReferenceQuoteFreshness
{
    public static readonly TimeSpan MaximumPastAge = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaximumFutureSkew = TimeSpan.FromSeconds(5);

    public static bool IsCurrent(LiveReferenceQuote quote, DateTimeOffset now)
    {
        if (!LiveReferenceQuoteProtocol.IsValid(quote)) return false;
        var utcNow = now.ToUniversalTime();
        return quote.At >= utcNow - MaximumPastAge && quote.At <= utcNow + MaximumFutureSkew;
    }
}

public static class TwelveDataLiveQuoteIngestion
{
    public static bool TryRecord(
        TwelveDataWebSocketParseResult parsed,
        DateTimeOffset receivedAt,
        TwelveDataLiveQuoteStore liveQuotes,
        TwelveDataCandleAggregator aggregator,
        LiveReferenceQuoteBuffer relayQuotes)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        if (parsed.Message is TwelveDataPriceEvent price)
            return TryRecord(price, receivedAt, liveQuotes, aggregator, relayQuotes);
        if (parsed.MalformedPriceSymbol is { } symbol)
            aggregator.MarkInvalidTick(symbol, receivedAt.ToUniversalTime());
        return false;
    }

    public static bool TryRecord(
        TwelveDataPriceEvent price,
        DateTimeOffset receivedAt,
        TwelveDataLiveQuoteStore liveQuotes,
        TwelveDataCandleAggregator aggregator,
        LiveReferenceQuoteBuffer relayQuotes)
    {
        var relayQuote = LiveReferenceQuote.FromTwelveData(price);
        if (!LiveReferenceQuoteFreshness.IsCurrent(relayQuote, receivedAt))
        {
            aggregator.MarkInvalidTick(price.Symbol, receivedAt.ToUniversalTime());
            return false;
        }

        liveQuotes.Record(price);
        aggregator.Add(price);
        relayQuotes.TryRecord(relayQuote);
        return true;
    }
}

/// <summary>Keeps one pending quote per symbol. Equal provider timestamps use the last received price.</summary>
public sealed class LiveReferenceQuoteBuffer
{
    private readonly object gate = new();
    private readonly Dictionary<string, LiveReferenceQuote> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> latestReceivedAt = new(StringComparer.Ordinal);

    public bool TryRecord(LiveReferenceQuote quote)
    {
        if (!LiveReferenceQuoteProtocol.IsValid(quote)) return false;
        lock (gate)
        {
            if (latestReceivedAt.TryGetValue(quote.Symbol, out var latest) && quote.At < latest) return false;
            latestReceivedAt[quote.Symbol] = quote.At;
            pending[quote.Symbol] = quote;
            return true;
        }
    }

    public IReadOnlyList<LiveReferenceQuote> Drain()
    {
        lock (gate)
        {
            if (pending.Count == 0) return [];
            var result = pending.Values.OrderBy(x => x.Symbol, StringComparer.Ordinal).ToArray();
            pending.Clear();
            return result;
        }
    }

    public void Restore(IReadOnlyList<LiveReferenceQuote> quotes, int startIndex = 0)
    {
        lock (gate)
        {
            for (var index = startIndex; index < quotes.Count; index++)
            {
                var quote = quotes[index];
                if (!pending.TryGetValue(quote.Symbol, out var current) || quote.At > current.At)
                    pending[quote.Symbol] = quote;
            }
        }
    }
}
