using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

/// <summary>Versioned forecasting assumptions. These estimates are not a claim of empirical calibration.</summary>
public static class MarketMakerProbabilityModels
{
    public const string Price = "price-lognormal-v1";
    public const string Football = "football-no-vig-v1";
    public const string Weather = "weather-ensemble-v1";
    public const string Earthquake = "earthquake-predictive-v1";
    public const string Economy = "economy-errors-v1";
    public static bool IsSupported(string? model) => model is Price or Football or Weather or Earthquake or Economy;

    public static int BasisPoints(double probability)
    {
        if (!double.IsFinite(probability) || probability < .01 || probability > .99)
            throw new DomainException("mm_model_extreme_probability");
        return (int)Math.Round(probability * 10_000, MidpointRounding.AwayFromZero);
    }

    public sealed record PricePoint(DateTimeOffset At, decimal Close);

    public static double PriceAbove(decimal spot, decimal strike, TimeSpan remaining,
        IReadOnlyList<PricePoint> history, TimeSpan interval)
    {
        if (spot <= 0 || strike <= 0 || remaining <= TimeSpan.Zero || interval <= TimeSpan.Zero || history.Count < 61)
            throw new DomainException("mm_model_insufficient_data");
        var returns = new double[history.Count - 1];
        for (var i = 1; i < history.Count; i++)
        {
            if (history[i - 1].Close <= 0 || history[i].Close <= 0 || history[i].At - history[i - 1].At != interval)
                throw new DomainException("mm_model_insufficient_data");
            returns[i - 1] = Math.Log((double)(history[i].Close / history[i - 1].Close));
        }
        var mean = returns.Average();
        var variance = returns.Sum(x => (x - mean) * (x - mean)) / (returns.Length - 1);
        var horizonVariance = variance * remaining.TotalSeconds / interval.TotalSeconds;
        if (!double.IsFinite(horizonVariance) || horizonVariance <= 0)
            throw new DomainException("mm_model_insufficient_data");
        // Zero expected simple return => log drift -variance/2. No interest-rate or fitted-drift claim.
        return NormalCdf((Math.Log((double)(spot / strike)) - horizonVariance / 2) / Math.Sqrt(horizonVariance));
    }

    public sealed record Book(string Key, decimal Home, decimal Draw, decimal Away);

    public static double FootballYes(IReadOnlyList<Book> books, FootballMatchWinner variant)
    {
        if (books.Count < 2 || books.Select(x => x.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != books.Count ||
            books.Any(x => string.IsNullOrWhiteSpace(x.Key) || x.Home <= 1 || x.Draw <= 1 || x.Away <= 1))
            throw new DomainException("mm_model_insufficient_data");
        return books.Average(book =>
        {
            var total = 1m / book.Home + 1m / book.Draw + 1m / book.Away;
            if (total is < .9m or > 1.3m) throw new DomainException("mm_model_insufficient_data");
            var price = variant switch
            {
                FootballMatchWinner.Home => book.Home, FootballMatchWinner.Draw => book.Draw,
                FootballMatchWinner.Away => book.Away, _ => throw new DomainException("mm_model_unsupported")
            };
            return (double)(1m / price / total);
        });
    }

    public static double WeatherYes(IReadOnlyList<NaturalEnsembleMember> members, NaturalWeatherMarketKind kind, int threshold)
    {
        var valid = members.Where(x => x.IsValid).ToArray();
        if (valid.Length < 20 || members.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != members.Count)
            throw new DomainException("mm_model_insufficient_data");
        return valid.Count(x => kind switch
        {
            NaturalWeatherMarketKind.MaximumTemperature => x.MaximumCelsius >= threshold,
            NaturalWeatherMarketKind.MinimumTemperature => x.MinimumCelsius <= threshold,
            _ => throw new DomainException("mm_model_unsupported")
        }) / (double)valid.Length;
    }

    public static double EarthquakeCount(IReadOnlyList<int> monthlyCounts, int observedCount, int threshold, double elapsedFraction)
    {
        if (monthlyCounts.Count < 36 || monthlyCounts.Any(x => x < 0) || observedCount < 0 || threshold < 1 ||
            !double.IsFinite(elapsedFraction) || elapsedFraction is < 0 or >= 1)
            throw new DomainException("mm_model_insufficient_data");
        if (observedCount >= threshold) throw new DomainException("mm_model_result_known");
        var mean = monthlyCounts.Average();
        if (mean <= 0) throw new DomainException("mm_model_insufficient_data");
        var variance = monthlyCounts.Sum(x => (x - mean) * (x - mean)) / (monthlyCounts.Count - 1);
        // Gamma rate prior with empirical overdispersion. The finite cap approximates the Poisson limit.
        var shape = variance > mean ? Math.Clamp(mean * mean / (variance - mean), .1, 10_000) : 10_000;
        var rate = shape / mean;
        shape += observedCount; rate += elapsedFraction;
        var remaining = 1 - elapsedFraction;
        var p = rate / (rate + remaining);
        var needed = threshold - observedCount;
        if (needed > 100_000) throw new DomainException("mm_model_insufficient_data");
        // Recurrence in log space avoids underflow at large means/count thresholds.
        var logMass = shape * Math.Log(p);
        var cdf = 0d;
        for (var k = 0; k < needed; k++)
        {
            cdf += Math.Exp(logMass);
            logMass += Math.Log(shape + k) - Math.Log(k + 1) + Math.Log(1 - p);
        }
        return Math.Clamp(1 - cdf, 0, 1);
    }

    public static double EarthquakeMagnitude(IReadOnlyList<decimal> monthlyMaximums, int threshold,
        decimal? observedMaximum, double elapsedFraction)
    {
        if (monthlyMaximums.Count < 36 || monthlyMaximums.Any(x => x < 0 || x > 12) || threshold is < 1 or > 12 ||
            !double.IsFinite(elapsedFraction) || elapsedFraction is < 0 or >= 1)
            throw new DomainException("mm_model_insufficient_data");
        if (observedMaximum >= threshold) throw new DomainException("mm_model_result_known");
        var fullMonth = (monthlyMaximums.Count(x => x >= threshold) + 1d) / (monthlyMaximums.Count + 2d);
        return 1 - Math.Pow(1 - fullMonth, 1 - elapsedFraction);
    }

    public static double EconomicYes(IReadOnlyList<decimal> forecastErrors, decimal forecast, decimal previous,
        decimal epsilon, EconomicReleaseVariant variant)
    {
        if (forecastErrors.Count < 30 || epsilon < 0) throw new DomainException("mm_model_insufficient_data");
        return forecastErrors.Count(error => variant switch
        {
            EconomicReleaseVariant.Increase => EconomicReleaseResolver.WinningVariant(EconomicReleaseResolver.Decide(forecast + error, previous, epsilon)) == EconomicReleaseVariant.Increase,
            EconomicReleaseVariant.Decrease => EconomicReleaseResolver.WinningVariant(EconomicReleaseResolver.Decide(forecast + error, previous, epsilon)) == EconomicReleaseVariant.Decrease,
            EconomicReleaseVariant.Unchanged => EconomicReleaseResolver.WinningVariant(EconomicReleaseResolver.Decide(forecast + error, previous, epsilon)) == EconomicReleaseVariant.Unchanged,
            _ => throw new DomainException("mm_model_unsupported")
        }) / (double)forecastErrors.Count;
    }

    private static double NormalCdf(double x)
    {
        var z = Math.Abs(x);
        var t = 1 / (1 + .2316419 * z);
        var tail = Math.Exp(-z * z / 2) / Math.Sqrt(2 * Math.PI) * t *
            (.319381530 + t * (-.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return x >= 0 ? 1 - tail : tail;
    }
}
