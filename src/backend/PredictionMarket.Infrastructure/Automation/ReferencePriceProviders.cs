using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Infrastructure.Automation;

public sealed class BinanceReferencePriceProvider(HttpClient primaryClient, HttpClient verificationClient) : IReferencePriceProvider
{
    private const int MaximumResponseCharacters = 1_000_000;
    public string Name => "binance";

    public async Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        var apiSymbol = BinanceSpotSymbol.ToApiSymbol(symbol);
        ValidateWindow(windowStart, windowEnd);
        var startMilliseconds = windowStart.ToUniversalTime().ToUnixTimeMilliseconds();
        var endMilliseconds = checked(windowEnd.ToUniversalTime().ToUnixTimeMilliseconds() - 1);
        var relativeUrl = $"api/v3/klines?symbol={Uri.EscapeDataString(apiSymbol)}&interval=1h&startTime={startMilliseconds.ToString(CultureInfo.InvariantCulture)}&endTime={endMilliseconds.ToString(CultureInfo.InvariantCulture)}&timeZone=0&limit=1";

        var primaryTask = FetchSingleAsync(primaryClient, "primary", relativeUrl, symbol, windowStart, windowEnd, cancellationToken);
        var verificationTask = FetchSingleAsync(verificationClient, "verification", relativeUrl, symbol, windowStart, windowEnd, cancellationToken);
        await Task.WhenAll(primaryTask, verificationTask);
        var primary = await primaryTask;
        var verification = await verificationTask;
        if (!primary.IsAvailable || !verification.IsAvailable)
        {
            var errors = new[] { primary.RetryableError, verification.RetryableError }.Where(x => !string.IsNullOrWhiteSpace(x));
            return ReferencePriceFetchResult.Retryable($"Binance confirmations are unavailable: {string.Join(" ", errors)}");
        }

        if (!CandlesMatch(primary.Candle!, verification.Candle!))
            return ReferencePriceFetchResult.Retryable("Binance primary and verification klines do not match; resolution must be retried.");

        return ReferencePriceFetchResult.Available(primary.Candle! with
        {
            VerificationSourceUrl = verification.Candle!.SourceUrl
        });
    }

    public async Task<ReferenceSpotPriceFetchResult> FetchSpotAsync(string productId, CancellationToken cancellationToken = default)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        var apiSymbol = BinanceSpotSymbol.ToApiSymbol(symbol);
        var relativeUrl = $"api/v3/ticker/price?symbol={Uri.EscapeDataString(apiSymbol)}";
        var primaryTask = FetchSpotSingleAsync(primaryClient, "primary", relativeUrl, symbol, cancellationToken);
        var verificationTask = FetchSpotSingleAsync(verificationClient, "verification", relativeUrl, symbol, cancellationToken);
        await Task.WhenAll(primaryTask, verificationTask);
        var primary = await primaryTask;
        var verification = await verificationTask;
        if (!primary.IsAvailable || !verification.IsAvailable)
        {
            var errors = new[] { primary.RetryableError, verification.RetryableError }.Where(x => !string.IsNullOrWhiteSpace(x));
            return ReferenceSpotPriceFetchResult.Retryable($"Binance spot confirmations are unavailable: {string.Join(" ", errors)}");
        }

        if (!SpotQuotesMatch(primary.Quote!, verification.Quote!))
            return ReferenceSpotPriceFetchResult.Retryable("Binance primary and verification spot prices do not match; market creation must be retried.");

        return ReferenceSpotPriceFetchResult.Available(primary.Quote! with
        {
            VerificationSourceUrl = verification.Quote!.SourceUrl
        });
    }

    private static async Task<ReferenceSpotPriceFetchResult> FetchSpotSingleAsync(HttpClient client, string confirmationName,
        string relativeUrl, string symbol, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} returned retryable HTTP {(int)response.StatusCode}.");
            if (!response.IsSuccessStatusCode)
                return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} returned HTTP {(int)response.StatusCode} for the spot price.");
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (json.Length > MaximumResponseCharacters)
                return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} spot response exceeded the safety limit.");
            var sourceUrl = client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();
            return BinanceSpotPriceParser.Parse(json, symbol, sourceUrl);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} spot request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} spot request failed: {exception.Message}");
        }
        catch (JsonException exception)
        {
            return ReferenceSpotPriceFetchResult.Retryable($"Binance {confirmationName} returned invalid spot JSON: {exception.Message}");
        }
    }

    private static bool SpotQuotesMatch(ReferenceSpotPriceData primary, ReferenceSpotPriceData verification) =>
        primary.Provider == verification.Provider && primary.Symbol == verification.Symbol && primary.Price == verification.Price;

    private static async Task<ReferencePriceFetchResult> FetchSingleAsync(HttpClient client, string confirmationName,
        string relativeUrl, string symbol, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} returned retryable HTTP {(int)response.StatusCode}.");
            if (!response.IsSuccessStatusCode)
                return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} returned HTTP {(int)response.StatusCode} for the exact kline window.");
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (json.Length > MaximumResponseCharacters)
                return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} kline response exceeded the safety limit.");
            var sourceUrl = client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();
            var parsed = BinanceKlineParser.ParseExact(json, symbol, windowStart, windowEnd, sourceUrl);
            return parsed.IsAvailable
                ? parsed
                : ReferencePriceFetchResult.Retryable($"Binance {confirmationName}: {parsed.RetryableError}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} kline request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} kline request failed: {exception.Message}");
        }
        catch (JsonException exception)
        {
            return ReferencePriceFetchResult.Retryable($"Binance {confirmationName} returned invalid kline JSON: {exception.Message}");
        }
    }

    private static bool CandlesMatch(ReferenceCandleData primary, ReferenceCandleData verification) =>
        primary.Provider == verification.Provider && primary.Symbol == verification.Symbol &&
        primary.WindowStart == verification.WindowStart && primary.WindowEnd == verification.WindowEnd &&
        primary.Low == verification.Low && primary.High == verification.High && primary.Open == verification.Open &&
        primary.Close == verification.Close && primary.Volume == verification.Volume;

    internal static void ValidateWindow(DateTimeOffset windowStart, DateTimeOffset windowEnd)
    {
        var start = windowStart.ToUniversalTime();
        var end = windowEnd.ToUniversalTime();
        if (end - start != TimeSpan.FromHours(1) || start.TimeOfDay.Ticks % TimeSpan.TicksPerHour != 0)
            throw new DomainException("Reference price request must cover one exact UTC hour.");
    }
}

internal static class BinanceSpotSymbol
{
    public static string ToApiSymbol(string productId) => HourlyWindowPlanner.NormalizeProductId(productId) switch
    {
        "BTC-USDT" => "BTCUSDT",
        "ETH-USDT" => "ETHUSDT",
        _ => throw new DomainException("Binance hourly automation supports only BTC-USDT and ETH-USDT.")
    };
}

public static class BinanceKlineParser
{
    // Binance Spot klines: open time, open, high, low, close, volume, close time, ...
    public static ReferencePriceFetchResult ParseExact(string json, string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, string? sourceUrl = null)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        _ = BinanceSpotSymbol.ToApiSymbol(symbol);
        BinanceReferencePriceProvider.ValidateWindow(windowStart, windowEnd);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return ReferencePriceFetchResult.Retryable("Binance kline response was not an array.");

        var rows = document.RootElement.EnumerateArray().ToArray();
        if (rows.Length != 1)
            return ReferencePriceFetchResult.Retryable("Binance did not return exactly one kline for the requested window.");

        var candle = rows[0];
        if (candle.ValueKind != JsonValueKind.Array || candle.GetArrayLength() < 7 ||
            !TryReadInt64(candle[0], out var openTime) || !TryReadDecimal(candle[1], out var open) ||
            !TryReadDecimal(candle[2], out var high) || !TryReadDecimal(candle[3], out var low) ||
            !TryReadDecimal(candle[4], out var close) || !TryReadDecimal(candle[5], out var volume) ||
            !TryReadInt64(candle[6], out var closeTime))
            return ReferencePriceFetchResult.Retryable("Binance returned an incomplete exact-window kline.");

        var expectedOpenTime = windowStart.ToUniversalTime().ToUnixTimeMilliseconds();
        var expectedCloseTime = checked(windowEnd.ToUniversalTime().ToUnixTimeMilliseconds() - 1);
        if (openTime != expectedOpenTime || closeTime != expectedCloseTime)
            return ReferencePriceFetchResult.Retryable("Binance did not return the exact requested UTC kline window.");
        if (open <= 0 || close <= 0 || low <= 0 || high <= 0 || volume < 0 || high < Math.Max(open, close) || low > Math.Min(open, close) || low > high)
            return ReferencePriceFetchResult.Retryable("Binance returned inconsistent exact-window kline values.");

        return ReferencePriceFetchResult.Available(new ReferenceCandleData("binance", symbol, windowStart.ToUniversalTime(), windowEnd.ToUniversalTime(),
            low, high, open, close, volume, sourceUrl));
    }

    private static bool TryReadDecimal(JsonElement value, out decimal result)
    {
        result = default;
        return value.ValueKind switch
        {
            JsonValueKind.Number => decimal.TryParse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out result),
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result),
            _ => false
        };
    }

    private static bool TryReadInt64(JsonElement value, out long result)
    {
        result = default;
        return value.ValueKind switch
        {
            JsonValueKind.Number => long.TryParse(value.GetRawText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result),
            JsonValueKind.String => long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result),
            _ => false
        };
    }
}

public static class BinanceSpotPriceParser
{
    public static ReferenceSpotPriceFetchResult Parse(string json, string productId, string? sourceUrl = null)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        var expectedApiSymbol = BinanceSpotSymbol.ToApiSymbol(symbol);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return ReferenceSpotPriceFetchResult.Retryable("Binance spot response was not an object.");
        if (!document.RootElement.TryGetProperty("symbol", out var symbolElement) ||
            !document.RootElement.TryGetProperty("price", out var priceElement))
            return ReferenceSpotPriceFetchResult.Retryable("Binance returned an incomplete spot price payload.");
        var returnedSymbol = symbolElement.GetString()?.Trim().ToUpperInvariant();
        if (returnedSymbol != expectedApiSymbol)
            return ReferenceSpotPriceFetchResult.Retryable("Binance spot symbol did not match the requested product.");
        if (!TryReadDecimal(priceElement, out var price) || price <= 0)
            return ReferenceSpotPriceFetchResult.Retryable("Binance returned an invalid spot price.");
        return ReferenceSpotPriceFetchResult.Available(new ReferenceSpotPriceData("binance", symbol, price, sourceUrl));
    }

    private static bool TryReadDecimal(JsonElement value, out decimal result)
    {
        result = default;
        return value.ValueKind switch
        {
            JsonValueKind.Number => decimal.TryParse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out result),
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result),
            _ => false
        };
    }
}

public sealed class MockReferencePriceProvider : IReferencePriceProvider
{
    public string Name => "mock";

    public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        _ = BinanceSpotSymbol.ToApiSymbol(symbol);
        BinanceReferencePriceProvider.ValidateWindow(windowStart, windowEnd);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{symbol}:{windowStart.ToUniversalTime():O}"));
        var seed = BinaryPrimitives.ReadUInt64LittleEndian(hash);
        var baseline = symbol.StartsWith("BTC-", StringComparison.Ordinal) ? 60_000m : symbol.StartsWith("ETH-", StringComparison.Ordinal) ? 3_000m : 100m;
        var open = baseline + seed % 10_000 / 100m;
        var magnitude = 1m + seed % 2_500 / 100m;
        var direction = seed % 11 == 0 ? 0 : seed % 2 == 0 ? 1 : -1;
        var close = open + direction * magnitude;
        var low = Math.Min(open, close) - 0.5m;
        var high = Math.Max(open, close) + 0.5m;
        var volume = 100m + seed % 100_000 / 100m;
        var sourceUrl = $"mock://primary/hourly/{symbol}/{windowStart.ToUniversalTime().ToUnixTimeSeconds()}";
        var verificationSourceUrl = $"mock://verification/hourly/{symbol}/{windowStart.ToUniversalTime().ToUnixTimeSeconds()}";
        return Task.FromResult(ReferencePriceFetchResult.Available(new ReferenceCandleData("mock", symbol,
            windowStart.ToUniversalTime(), windowEnd.ToUniversalTime(), low, high, open, close, volume, sourceUrl, verificationSourceUrl)));
    }

    public Task<ReferenceSpotPriceFetchResult> FetchSpotAsync(string productId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        _ = BinanceSpotSymbol.ToApiSymbol(symbol);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"spot:{symbol}"));
        var seed = BinaryPrimitives.ReadUInt64LittleEndian(hash);
        var baseline = symbol.StartsWith("BTC-", StringComparison.Ordinal) ? 118_500m : symbol.StartsWith("ETH-", StringComparison.Ordinal) ? 3_500m : 100m;
        var price = baseline + seed % 10_000 / 100m;
        var sourceUrl = $"mock://primary/spot/{symbol}";
        var verificationSourceUrl = $"mock://verification/spot/{symbol}";
        return Task.FromResult(ReferenceSpotPriceFetchResult.Available(new ReferenceSpotPriceData("mock", symbol, price, sourceUrl, verificationSourceUrl)));
    }
}
