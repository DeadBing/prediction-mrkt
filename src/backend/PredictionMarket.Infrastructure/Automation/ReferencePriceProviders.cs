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

public sealed class CoinbaseReferencePriceProvider(HttpClient client) : IReferencePriceProvider
{
    private const int MaximumResponseCharacters = 1_000_000;
    public string Name => "coinbase";

    public async Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        ValidateWindow(windowStart, windowEnd);
        var relativeUrl = $"products/{Uri.EscapeDataString(symbol)}/candles?granularity=3600&start={Uri.EscapeDataString(windowStart.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}&end={Uri.EscapeDataString(windowEnd.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))}";
        try
        {
            using var response = await client.GetAsync(relativeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return ReferencePriceFetchResult.Retryable($"Coinbase returned retryable HTTP {(int)response.StatusCode}.");
            if (!response.IsSuccessStatusCode)
                return ReferencePriceFetchResult.Retryable($"Coinbase returned HTTP {(int)response.StatusCode} for the exact candle window.");
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (json.Length > MaximumResponseCharacters) return ReferencePriceFetchResult.Retryable("Coinbase candle response exceeded the safety limit.");
            var sourceUrl = client.BaseAddress is null ? relativeUrl : new Uri(client.BaseAddress, relativeUrl).ToString();
            return CoinbaseCandleParser.ParseExact(json, symbol, windowStart, windowEnd, sourceUrl);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ReferencePriceFetchResult.Retryable("Coinbase candle request timed out.");
        }
        catch (HttpRequestException exception)
        {
            return ReferencePriceFetchResult.Retryable($"Coinbase candle request failed: {exception.Message}");
        }
        catch (JsonException exception)
        {
            return ReferencePriceFetchResult.Retryable($"Coinbase returned invalid candle JSON: {exception.Message}");
        }
    }

    internal static void ValidateWindow(DateTimeOffset windowStart, DateTimeOffset windowEnd)
    {
        var start = windowStart.ToUniversalTime();
        var end = windowEnd.ToUniversalTime();
        if (end - start != TimeSpan.FromHours(1) || start.TimeOfDay.Ticks % TimeSpan.TicksPerHour != 0)
            throw new DomainException("Reference price request must cover one exact UTC hour.");
    }
}

public static class CoinbaseCandleParser
{
    // Coinbase Exchange candles are arrays in the documented order: time, low, high, open, close, volume.
    public static ReferencePriceFetchResult ParseExact(string json, string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, string? sourceUrl = null)
    {
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        CoinbaseReferencePriceProvider.ValidateWindow(windowStart, windowEnd);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return ReferencePriceFetchResult.Retryable("Coinbase candle response was not an array.");

        var expectedTimestamp = windowStart.ToUniversalTime().ToUnixTimeSeconds();
        var exactRows = document.RootElement.EnumerateArray().Where(row =>
            row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > 0 && TryReadInt64(row[0], out var timestamp) && timestamp == expectedTimestamp).ToArray();
        if (exactRows.Length == 0) return ReferencePriceFetchResult.Retryable("Coinbase did not return the exact requested candle window.");
        if (exactRows.Length > 1) return ReferencePriceFetchResult.Retryable("Coinbase returned duplicate rows for the exact candle window.");

        var candle = exactRows[0];
        if (candle.GetArrayLength() < 6 || !TryReadDecimal(candle[1], out var low) || !TryReadDecimal(candle[2], out var high) ||
            !TryReadDecimal(candle[3], out var open) || !TryReadDecimal(candle[4], out var close) || !TryReadDecimal(candle[5], out var volume))
            return ReferencePriceFetchResult.Retryable("Coinbase returned an incomplete exact-window candle.");
        if (open <= 0 || close <= 0 || low <= 0 || high <= 0 || volume < 0 || high < Math.Max(open, close) || low > Math.Min(open, close) || low > high)
            return ReferencePriceFetchResult.Retryable("Coinbase returned inconsistent exact-window candle values.");

        return ReferencePriceFetchResult.Available(new ReferenceCandleData("coinbase", symbol, windowStart.ToUniversalTime(), windowEnd.ToUniversalTime(),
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

public sealed class MockReferencePriceProvider : IReferencePriceProvider
{
    public string Name => "mock";

    public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbol = HourlyWindowPlanner.NormalizeProductId(productId);
        CoinbaseReferencePriceProvider.ValidateWindow(windowStart, windowEnd);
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
        var sourceUrl = $"mock://hourly/{symbol}/{windowStart.ToUniversalTime().ToUnixTimeSeconds()}";
        return Task.FromResult(ReferencePriceFetchResult.Available(new ReferenceCandleData("mock", symbol,
            windowStart.ToUniversalTime(), windowEnd.ToUniversalTime(), low, high, open, close, volume, sourceUrl)));
    }
}
