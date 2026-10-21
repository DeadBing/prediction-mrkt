using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfMarketMakerValuationService
{
    private async Task<Calculation> PriceAsync(Market market, CancellationToken ct)
    {
        if (market.SourceProvider is null || market.SourceSymbol is null || market.StrikePrice is not > 0)
            throw new DomainException("mm_model_unsupported");
        if (market.SourceProvider == "binance" && market.SourceSymbol is not ("BTC-USDT" or "ETH-USDT") ||
            market.SourceProvider == "twelvedata" && !Automation.TwelveDataSymbols.IsSupportedInternalSymbol(market.SourceSymbol))
            throw new DomainException("mm_model_unsupported");
        var data = await priceData.FetchAsync(market.SourceProvider, market.SourceSymbol, clock.GetUtcNow(), ct);
        var now = clock.GetUtcNow();
        if (data.ObservedAt > now || data.ObservedAt <= now.AddMinutes(-2) || data.Points.Count == 0 ||
            data.Points[^1].At > data.ObservedAt || data.ObservedAt - data.Points[^1].At > data.Interval)
            throw new DomainException("mm_model_stale_source");
        var probability = MarketMakerProbabilityModels.PriceAbove(data.Spot, market.StrikePrice.Value,
            market.ClosesAt - data.ObservedAt, data.Points, data.Interval);
        return new(probability, data.ObservedAt, TimeSpan.FromMinutes(2), new { market.SourceProvider, market.SourceSymbol,
            market.StrikePrice, observationEnd = market.ClosesAt, data.Spot, data.ObservedAt, data.Interval, data.Source, data.Points });
    }

    private async Task<Calculation> FootballAsync(FootballQuestion q, CancellationToken ct)
    {
        if (football is Automation.OddsApiFootballOddsProvider && string.IsNullOrWhiteSpace(configuration?["FootballOdds:ApiKey"]))
            throw new DomainException("mm_model_source_unavailable");
        if (football.Name != q.Match.Provider || football.GetType().Name.StartsWith("Mock", StringComparison.Ordinal))
            throw new DomainException("mm_model_source_unavailable");
        if (!oddsBatch.TryGetValue(q.Match.SportKey, out var fetch))
        {
            fixturesBatch[q.Match.SportKey] = await football.FetchEventsAsync(q.Match.SportKey, ct);
            var now = clock.GetUtcNow();
            var ids = await db.FootballMatches.AsNoTracking().Where(x => x.Provider == q.Match.Provider &&
                x.SportKey == q.Match.SportKey && x.CommenceTime > now && x.ResolvedAt == null &&
                db.FootballMatchMarkets.Any(link => link.MatchId == x.Id &&
                    db.MarketMakerCapitals.Any(c => c.MarketId == link.MarketId && c.ReturnedAt == null)))
                .OrderBy(x => x.CommenceTime).Select(x => x.ExternalEventId).ToListAsync(ct);
            if (!ids.Contains(q.Match.ExternalEventId)) ids.Add(q.Match.ExternalEventId);
            fetch = await football.FetchOddsAsync(q.Match.SportKey, ids, ct);
            oddsBatch[q.Match.SportKey] = fetch;
        }
        var fixtures = fixturesBatch[q.Match.SportKey];
        if (!fixtures.IsAvailable) throw new DomainException("mm_model_source_unavailable");
        var fixture = fixtures.Fixtures!.Where(x => x.ExternalEventId == q.Match.ExternalEventId).ToArray();
        if (fixture.Length != 1 || fixture[0].SportKey != q.Match.SportKey || fixture[0].HomeTeam != q.Match.HomeTeam ||
            fixture[0].AwayTeam != q.Match.AwayTeam || fixture[0].CommenceTime != q.Match.CommenceTime)
            throw new DomainException("mm_model_binding_changed");
        if (!fetch.IsAvailable) throw new DomainException("mm_model_source_unavailable");
        var observedNow = clock.GetUtcNow();
        var books = new List<MarketMakerProbabilityModels.Book>();
        var used = new List<FootballOddsQuoteEntry>();
        foreach (var group in fetch.Quotes!.Where(x => x.ExternalEventId == q.Match.ExternalEventId).GroupBy(x => x.Bookmaker, StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.ToArray();
            if (rows.Length != 3 || rows.Any(x => string.IsNullOrWhiteSpace(x.OutcomeName) || x.MarketLastUpdate != x.LastUpdate ||
                    x.LastUpdate > observedNow || x.LastUpdate <= observedNow.AddMinutes(-15)) ||
                rows.Select(x => x.OutcomeName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3 ||
                rows.Select(x => x.LastUpdate).Distinct().Count() != 1) continue;
            var home = rows.SingleOrDefault(x => x.OutcomeName.Equals(q.Match.HomeTeam, StringComparison.OrdinalIgnoreCase));
            var away = rows.SingleOrDefault(x => x.OutcomeName.Equals(q.Match.AwayTeam, StringComparison.OrdinalIgnoreCase));
            var draw = rows.SingleOrDefault(x => x.OutcomeName.Equals("Draw", StringComparison.OrdinalIgnoreCase));
            if (home is null || away is null || draw is null) continue;
            books.Add(new(group.Key, home.Price, draw.Price, away.Price)); used.AddRange(rows);
        }
        var probability = MarketMakerProbabilityModels.FootballYes(books, q.Link.Variant);
        return new(probability, used.Min(x => x.LastUpdate), TimeSpan.FromMinutes(15),
            new { q.Match.ExternalEventId, q.Match.SportKey, q.Match.HomeTeam, q.Match.AwayTeam, q.Match.CommenceTime,
                q.Link.Variant, fetch.SourceUrl, quotes = used.OrderBy(x => x.Bookmaker).ThenBy(x => x.OutcomeName).ToArray() });
    }

    private async Task<Calculation> WeatherAsync(WeatherQuestion q, CancellationToken ct)
    {
        var o = q.Occurrence;
        if (weather.Name != o.Provider || weather.GetType().Name.StartsWith("Mock", StringComparison.Ordinal))
            throw new DomainException("mm_model_source_unavailable");
        var location = new Application.Abstractions.NaturalWeatherLocation(o.Latitude, o.Longitude, o.Elevation, o.TimeZoneId, o.CellSelection);
        if (!weatherBatch.TryGetValue(o.Id, out var reading))
        {
            var at = clock.GetUtcNow();
            weatherBatch[o.Id] = reading = (at, await weather.FetchEnsembleAsync(location, o.TargetDate, o.EnsembleModel, ct));
        }
        var (retrievedAt, fetch) = reading;
        if (!fetch.IsAvailable || fetch.ResolvedLocation != location) throw new DomainException("mm_model_source_unavailable");
        var threshold = q.Link.Kind == NaturalWeatherMarketKind.MaximumTemperature ? o.MaximumThresholdCelsius : o.MinimumThresholdCelsius;
        var probability = MarketMakerProbabilityModels.WeatherYes(fetch.Members!, q.Link.Kind, threshold);
        return new(probability, retrievedAt, TimeSpan.FromMinutes(5), new { location, o.TargetDate, o.EnsembleModel, q.Link.Kind, threshold,
            fetch.SourceUrl, retrievedAt, modelIssueTime = (string?)null, members = fetch.Members!.OrderBy(x => x.Name).ToArray() });
    }

    private async Task<Calculation> EarthquakeAsync(EarthquakeQuestion q, CancellationToken ct)
    {
        var o = q.Occurrence;
        if (earthquakes.Name != o.Provider || earthquakes.GetType().Name.StartsWith("Mock", StringComparison.Ordinal) ||
            countries.GeoVersion != o.GeoVersion || !countries.Supports(o.CountryCode))
            throw new DomainException("mm_model_binding_changed");
        var maxima = JsonSerializer.Deserialize<decimal[]>(o.MonthlyMaximumMagnitudesJson);
        var counts = JsonSerializer.Deserialize<int[]>(o.MonthlyCountsJson);
        if (o.HistoryEnd > o.PeriodStart || o.HistoryMonths < 36 || maxima?.Length != o.HistoryMonths || counts?.Length != o.HistoryMonths)
            throw new DomainException("mm_model_insufficient_data");
        var key = (o.PeriodStart, o.MinimumMagnitude);
        if (!earthquakeBatch.TryGetValue(key, out var reading))
        {
            var at = clock.GetUtcNow();
            earthquakeBatch[key] = reading = (at, await earthquakes.FetchWindowAsync(o.PeriodStart, at, o.MinimumMagnitude, ct));
        }
        var (observedAt, fetch) = reading;
        if (!fetch.IsAvailable || fetch.UnreadableRows != 0) throw new DomainException("mm_model_source_unavailable");
        var readings = fetch.Readings!;
        if (readings.Any(x => x.OccurredAt < o.PeriodStart || x.OccurredAt >= observedAt || x.Magnitude < o.MinimumMagnitude ||
                x.SourceUpdatedAt > observedAt) || readings.Select(x => x.ExternalId).Distinct().Count() != readings.Count)
            throw new DomainException("mm_model_source_unavailable");
        var local = readings.Where(x => countries.Locate(x.Latitude, x.Longitude) == o.CountryCode).OrderBy(x => x.ExternalId).ToArray();
        var maximum = local.Length == 0 ? (decimal?)null : local.Max(x => x.Magnitude);
        var elapsed = (observedAt - o.PeriodStart).TotalSeconds / (o.PeriodEnd - o.PeriodStart).TotalSeconds;
        var probability = q.Link.Kind == NaturalEarthquakeMarketKind.EarthquakeCount
            ? MarketMakerProbabilityModels.EarthquakeCount(counts!, local.Length, o.CalculatedCount, elapsed)
            : MarketMakerProbabilityModels.EarthquakeMagnitude(maxima!, o.CalculatedMagnitude, maximum, elapsed);
        return new(probability, observedAt, TimeSpan.FromMinutes(5), new { o.Provider, o.CountryCode, o.GeoVersion, o.MinimumMagnitude,
            o.PeriodStart, o.PeriodEnd, o.HistoryStart, o.HistoryEnd, o.CalculatedCount, o.CalculatedMagnitude, q.Link.Kind,
            monthlyCounts = counts, monthlyMaximums = maxima, observedAt, elapsedFraction = elapsed, fetch.SourceUrl,
            readings = local.Select(x => new { x.ExternalId, x.OccurredAt, x.Magnitude, x.Latitude, x.Longitude, x.SourceUpdatedAt }).ToArray() });
    }

    private async Task<Calculation> EconomyAsync(EconomyQuestion q, CancellationToken ct)
    {
        var r = q.Release;
        if (economy.Name != r.Provider || economy.GetType().Name.StartsWith("Mock", StringComparison.Ordinal) ||
            r.PreviousValueNum is null || r.EpsilonUsed is null)
            throw new DomainException("mm_model_insufficient_data");
        var date = EconomicCalendarClock.ToProviderDate(r.PublishTime);
        if (!economyBatch.TryGetValue(date, out var reading))
        {
            var at = clock.GetUtcNow();
            economyBatch[date] = reading = (at, await economy.FetchDayAsync(date, ct));
        }
        var (retrievedAt, fetch) = reading;
        if (!fetch.IsAvailable || fetch.UnreadableRows != 0) throw new DomainException("mm_model_source_unavailable");
        var entries = fetch.Entries!.Where(x => x.ExternalId == r.ExternalId).ToArray();
        if (entries.Length != 1) throw new DomainException("mm_model_binding_changed");
        var entry = entries[0];
        if (entry.PublishTime != r.PublishTime || entry.EventName != r.EventName || entry.Currency != r.Currency ||
            !EconomicValueParser.TryParse(entry.PreviousRaw, out var previous) || previous != r.PreviousValueNum)
            throw new DomainException("mm_model_binding_changed");
        if (!string.IsNullOrWhiteSpace(entry.ActualRaw)) throw new DomainException("mm_model_result_known");
        if (!EconomicValueParser.TryParse(entry.ForecastRaw, out var forecast)) throw new DomainException("mm_model_insufficient_data");
        var rows = await db.EconomicReleases.AsNoTracking().Where(x => x.Provider == r.Provider && x.Country == r.Country &&
            x.Currency == r.Currency && x.EventType == r.EventType && x.EventName == r.EventName && x.PublishTime < r.PublishTime &&
            x.PublishTime < retrievedAt && x.ResolvedAt < retrievedAt && x.ActualObservedAt < retrievedAt &&
            x.MarketsCreatedAt < x.PublishTime && x.ActualObservedAt >= x.PublishTime && x.ResolvedAt >= x.PublishTime &&
            x.Status == EconomicReleaseStatus.Resolved && x.EvidenceJson != null && x.ForecastValueNum != null && x.ActualValueNum != null)
            .OrderByDescending(x => x.PublishTime).Take(120)
            .Select(x => new { x.Id, x.PublishTime, x.ForecastValueNum, x.ActualValueNum, x.EvidenceJson }).ToArrayAsync(ct);
        var history = rows.Select(x => new { x.Id, x.PublishTime, x.ForecastValueNum, x.ActualValueNum, evidenceHash = Hash(x.EvidenceJson!) }).ToArray();
        var errors = history.Select(x => x.ActualValueNum!.Value - x.ForecastValueNum!.Value).ToArray();
        var probability = MarketMakerProbabilityModels.EconomicYes(errors, forecast, r.PreviousValueNum.Value, r.EpsilonUsed.Value, q.Link.Variant);
        return new(probability, retrievedAt, TimeSpan.FromMinutes(5), new { r.Provider, r.ExternalId, r.EventName, r.Currency,
            r.PublishTime, r.PreviousValueNum, r.EpsilonUsed, q.Link.Variant, entry.ForecastRaw, forecast, retrievedAt, fetch.SourceUrl, history });
    }
}
