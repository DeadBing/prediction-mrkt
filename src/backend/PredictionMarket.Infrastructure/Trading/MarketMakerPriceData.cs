using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed record MarketMakerPriceHistory(IReadOnlyList<MarketMakerProbabilityModels.PricePoint> Points,
    TimeSpan Interval, decimal Spot, DateTimeOffset ObservedAt, string Source);

internal sealed class MarketMakerPriceData(IHttpClientFactory clients, TwelveDataRestClient twelveData,
    PredictionMarketDbContext db, TwelveDataLiveQuoteStore liveQuotes)
{
    private readonly Dictionary<string, MarketMakerPriceHistory> batch = new(StringComparer.Ordinal);
    public async Task<MarketMakerPriceHistory> FetchAsync(string provider, string symbol, DateTimeOffset now, CancellationToken ct)
    {
        var key = provider + ":" + symbol;
        if (batch.TryGetValue(key, out var previous) && previous.ObservedAt <= now &&
            now - previous.ObservedAt < TimeSpan.FromSeconds(30)) return previous;
        var reading = await FetchCoreAsync(provider, symbol, now, ct);
        batch[key] = reading;
        return reading;
    }

    private async Task<MarketMakerPriceHistory> FetchCoreAsync(string provider, string symbol, DateTimeOffset now, CancellationToken ct)
    {
        if (provider == "binance")
        {
            // Only completed one-minute candles; the in-progress final row never enters volatility or spot.
            var minute = new DateTimeOffset(now.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
            var apiSymbol = BinanceSpotSymbol.ToApiSymbol(symbol);
            var path = $"api/v3/klines?symbol={Uri.EscapeDataString(apiSymbol)}&interval=1m&endTime={minute.ToUnixTimeMilliseconds() - 1}&limit=121";
            var client = clients.CreateClient("BinancePrimary");
            using var response = await client.GetAsync(path, ct);
            if (!response.IsSuccessStatusCode) throw new DomainException("mm_model_source_unavailable");
            var json = await response.Content.ReadAsStringAsync(ct);
            if (json.Length > 100_000) throw new DomainException("mm_model_source_unavailable");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() != 121)
                throw new DomainException("mm_model_insufficient_data");
            var points = doc.RootElement.EnumerateArray().Select(row =>
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 7 ||
                    row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetInt64(out var start) || start < 0 || start > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() - 60_000 ||
                    start % 60_000 != 0 || row[6].ValueKind != JsonValueKind.Number || !row[6].TryGetInt64(out var close) || close != start + 59_999 ||
                    row[4].ValueKind != JsonValueKind.String || !decimal.TryParse(row[4].GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) || price <= 0)
                    throw new DomainException("mm_model_source_unavailable");
                return new MarketMakerProbabilityModels.PricePoint(DateTimeOffset.FromUnixTimeMilliseconds(start).AddMinutes(1), price);
            }).ToArray();
            return new(points, TimeSpan.FromMinutes(1), points[^1].Close, points[^1].At, new Uri(client.BaseAddress!, path).ToString());
        }
        if (provider == "twelvedata")
        {
            var hasTick = liveQuotes.TryGetLatest(symbol, out var tick, now) && tick.Timestamp >= now.AddSeconds(-30);
            var spotTime = hasTick ? tick.Timestamp : now;
            var end = new DateTimeOffset(spotTime.Ticks / TimeSpan.FromMinutes(15).Ticks * TimeSpan.FromMinutes(15).Ticks, TimeSpan.Zero);
            var stored = await db.QuoteCandles.AsNoTracking().Where(x => x.Provider == provider && x.Symbol == symbol &&
                x.Interval == "15m" && x.WindowEnd <= end).OrderByDescending(x => x.WindowEnd).Take(64)
                .Select(x => new MarketMakerProbabilityModels.PricePoint(x.WindowEnd, x.Close)).ToArrayAsync(ct);
            IReadOnlyList<MarketMakerProbabilityModels.PricePoint> history;
            string source;
            if (stored.Length == 64 && stored[0].At == end)
            {
                history = stored.Reverse().ToArray(); source = "twelvedata final persisted 15m candles";
            }
            else
            {
                var fetched = await twelveData.FetchAvailable15MinutesAsync([symbol], end.AddHours(-16), end, ct);
                if (fetched.Data.Errors.Count != 0 || !fetched.Data.Series.TryGetValue(symbol, out var bars))
                    throw new DomainException("mm_model_source_unavailable");
                history = bars.OrderBy(x => x.End).Select(x => new MarketMakerProbabilityModels.PricePoint(x.End, x.Close)).ToArray();
                source = fetched.EvidenceSource;
            }
            if (hasTick)
                return new(history, TimeSpan.FromMinutes(15), tick.Price, tick.Timestamp, source + "; Twelve Data provider WS timestamp");
            var start = new DateTimeOffset(now.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(-1);
            var latest = await twelveData.FetchExactMinuteAsync([symbol], start, ct);
            if (latest.Data.Errors.Count != 0 || !latest.Data.Series.TryGetValue(symbol, out var spot) || spot.Count != 1)
                throw new DomainException("mm_model_source_unavailable");
            return new(history, TimeSpan.FromMinutes(15), spot[0].Close, spot[0].End, source + "; " + latest.EvidenceSource);
        }
        throw new DomainException("mm_model_unsupported");
    }
}
