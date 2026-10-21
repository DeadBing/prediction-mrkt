using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Tests;

public sealed class MarketMakerProbabilityModelsTests
{
    [Fact]
    public void Digital_probability_moves_with_spot_and_remaining_volatility_without_a_book()
    {
        var start = DateTimeOffset.UnixEpoch;
        var history = Enumerable.Range(0, 121).Select(i => new MarketMakerProbabilityModels.PricePoint(
            start.AddMinutes(i), i % 2 == 0 ? 100m : 101m)).ToArray();
        var atStrike = MarketMakerProbabilityModels.PriceAbove(100, 100, TimeSpan.FromHours(1), history, TimeSpan.FromMinutes(1));
        Assert.InRange(atStrike, .47, .5);
        var highSpot = MarketMakerProbabilityModels.PriceAbove(105, 100, TimeSpan.FromHours(1), history, TimeSpan.FromMinutes(1));
        Assert.True(highSpot > atStrike);
        Assert.True(highSpot < MarketMakerProbabilityModels.PriceAbove(105, 100, TimeSpan.FromMinutes(10), history, TimeSpan.FromMinutes(1)));
        history[60] = history[60] with { At = history[60].At.AddSeconds(1) };
        Assert.Equal("mm_model_insufficient_data", Assert.Throws<DomainException>(() =>
            MarketMakerProbabilityModels.PriceAbove(100, 100, TimeSpan.FromHours(1), history, TimeSpan.FromMinutes(1))).Message);
    }

    [Fact]
    public void Football_removes_margin_per_complete_book_and_preserves_the_three_way_sum()
    {
        MarketMakerProbabilityModels.Book[] books = [new("a", 2, 3, 4), new("b", 2.1m, 3.2m, 3.9m)];
        var probabilities = Enum.GetValues<FootballMatchWinner>().Select(v => MarketMakerProbabilityModels.FootballYes(books, v)).ToArray();
        Assert.Equal(1, probabilities.Sum(), 12);
        Assert.InRange(probabilities[0], .43, .49);
        Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.FootballYes([books[0]], FootballMatchWinner.Home));
        Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.FootballYes([books[0], books[0]], FootballMatchWinner.Home));
    }

    [Fact]
    public void Ensemble_threshold_equality_matches_settlement_and_missing_members_never_fall_back()
    {
        var members = Enumerable.Range(0, 20).Select(i => new NaturalEnsembleMember($"m{i}", i < 7 ? 30m : 29m, i < 11 ? 10m : 11m)).ToArray();
        Assert.Equal(.35, MarketMakerProbabilityModels.WeatherYes(members, NaturalWeatherMarketKind.MaximumTemperature, 30));
        Assert.Equal(.55, MarketMakerProbabilityModels.WeatherYes(members, NaturalWeatherMarketKind.MinimumTemperature, 10));
        members[0] = members[0] with { MinimumCelsius = null };
        Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.WeatherYes(members, NaturalWeatherMarketKind.MaximumTemperature, 30));
    }

    [Fact]
    public void Earthquake_predictions_condition_on_time_and_observed_count_and_reject_known_results()
    {
        var history = Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 4 : 12).ToArray();
        var start = MarketMakerProbabilityModels.EarthquakeCount(history, 0, 8, 0);
        var quietMonth = MarketMakerProbabilityModels.EarthquakeCount(history, 0, 8, .75);
        var activeMonth = MarketMakerProbabilityModels.EarthquakeCount(history, 6, 8, .75);
        Assert.True(quietMonth < start);
        Assert.True(activeMonth > quietMonth);
        Assert.Equal("mm_model_result_known", Assert.Throws<DomainException>(() =>
            MarketMakerProbabilityModels.EarthquakeCount(history, 8, 8, .75)).Message);
        var maxima = Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 6m : 7m).ToArray();
        Assert.Equal(.5, MarketMakerProbabilityModels.EarthquakeMagnitude(maxima, 7, null, 0));
        Assert.InRange(MarketMakerProbabilityModels.EarthquakeMagnitude(maxima, 7, 6, .5), .29, .30);
        Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.EarthquakeMagnitude(maxima, 7, 7, .5));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0)]
    public void Economic_empirical_distribution_uses_the_exact_resolution_epsilon_boundary(double epsilon)
    {
        var errors = Enumerable.Range(0, 30).Select(i => (i % 3 - 1) * .1m).ToArray();
        foreach (var variant in Enum.GetValues<EconomicReleaseVariant>())
        {
            Assert.Equal(1d / 3, MarketMakerProbabilityModels.EconomicYes(errors, 2m, 2m, (decimal)epsilon, variant));
        }
        Assert.Equal(1, MarketMakerProbabilityModels.EconomicYes(errors, 2, 2, .10001m, EconomicReleaseVariant.Unchanged));
        Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.EconomicYes(errors[..29], 2, 2, 0, EconomicReleaseVariant.Increase));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(0.009)] [InlineData(0.991)] [InlineData(double.NaN)]
    public void Extreme_or_nonfinite_probabilities_are_rejected_instead_of_clamped(double probability) =>
        Assert.Equal("mm_model_extreme_probability", Assert.Throws<DomainException>(() => MarketMakerProbabilityModels.BasisPoints(probability)).Message);
}
