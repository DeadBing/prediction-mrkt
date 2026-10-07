using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakerQuoteSafetyTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("future")]
    [InlineData("expired")]
    [InlineData("too-long")]
    [InlineData("after-cutoff")]
    [InlineData("wrong-outcome")]
    [InlineData("sum")]
    [InlineData("source")]
    public void Valuation_requires_exact_outcomes_independent_evidence_and_bounded_time(string scenario)
    {
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "mm", "MM", "Rules", MarketTemplate.ManualBinary,
            now.AddMinutes(-1), now.AddMinutes(10), now);
        var yes = market.AddOutcome("yes", "Yes", 5000, 0); var no = market.AddOutcome("no", "No", 5000, 1);
        MarketMakerFairValue? value = new("Independent evidence", now, now.AddMinutes(5), new Dictionary<Guid, int> { [yes.Id] = 6000, [no.Id] = 4000 });
        value = scenario switch
        {
            "missing" => null,
            "future" => value with { ObservedAt = now.AddTicks(1) },
            "expired" => value with { ObservedAt = now.AddMinutes(-5), ValidUntil = now },
            "too-long" => value with { ValidUntil = now.AddMinutes(16) },
            "after-cutoff" => value with { ValidUntil = now.AddMinutes(11) },
            "wrong-outcome" => value with { ProbabilitiesBps = new Dictionary<Guid, int> { [yes.Id] = 6000, [Guid.NewGuid()] = 4000 } },
            "sum" => value with { ProbabilitiesBps = new Dictionary<Guid, int> { [yes.Id] = 6000, [no.Id] = 6000 } },
            "source" => value with { Source = " " },
            _ => value
        };
        if (scenario == "valid") MarketMakerQuoteSafety.ValidateFairValue(market, [yes.Id, no.Id], value, now);
        else Assert.Throws<DomainException>(() => MarketMakerQuoteSafety.ValidateFairValue(market, [yes.Id, no.Id], value, now));
    }

    [Theory]
    [InlineData(MarketTemplate.ManualBinary, 2)]
    [InlineData(MarketTemplate.PriceDirection, 2)]
    [InlineData(MarketTemplate.MutuallyExclusive, 2)]
    [InlineData(MarketTemplate.MutuallyExclusive, 3)]
    [InlineData(MarketTemplate.MutuallyExclusive, 10)]
    [InlineData(MarketTemplate.EconomicRelease, 2)]
    [InlineData(MarketTemplate.NaturalEarthquake, 2)]
    [InlineData(MarketTemplate.NaturalWeather, 2)]
    [InlineData(MarketTemplate.FootballMatch, 2)]
    public void Every_market_template_accepts_independently_sourced_exact_outcomes(MarketTemplate template, int count)
    {
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "mm", "MM", "Rules", template, now, now.AddHours(1), now);
        var probabilities = Enumerable.Range(0, count).ToDictionary(_ => Guid.NewGuid(), _ => 10_000 / count);
        probabilities[probabilities.Keys.First()] += 10_000 - probabilities.Values.Sum();
        var value = new MarketMakerFairValue("Independent evidence", now, now.AddMinutes(5), probabilities);
        MarketMakerQuoteSafety.ValidateFairValue(market, probabilities.Keys.ToArray(), value, now);
        Assert.Equal("mm_fair_value_required", Assert.Throws<DomainException>(() =>
            MarketMakerQuoteSafety.ValidateFairValue(market, probabilities.Keys.ToArray(), null, now)).Message);
        Assert.Equal("mm_fair_value_expired", Assert.Throws<DomainException>(() =>
            MarketMakerQuoteSafety.ValidateFairValue(market, probabilities.Keys.ToArray(), value, value.ValidUntil)).Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    public void Valuation_rejects_outcome_counts_outside_the_market_contract(int count)
    {
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "mm", "MM", "Rules", MarketTemplate.MutuallyExclusive, now, now.AddHours(1), now);
        var probabilities = Enumerable.Range(0, count).ToDictionary(_ => Guid.NewGuid(), _ => 10_000 / count);
        probabilities[probabilities.Keys.First()] += 10_000 - probabilities.Values.Sum();
        var value = new MarketMakerFairValue("Independent evidence", now, now.AddMinutes(5), probabilities);
        Assert.Equal("mm_fair_value_required", Assert.Throws<DomainException>(() =>
            MarketMakerQuoteSafety.ValidateFairValue(market, probabilities.Keys.ToArray(), value, now)).Message);
    }
}
