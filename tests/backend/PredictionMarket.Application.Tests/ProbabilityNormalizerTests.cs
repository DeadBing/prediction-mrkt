using PredictionMarket.Application.Markets;

namespace PredictionMarket.Application.Tests;

public sealed class ProbabilityNormalizerTests
{
    [Fact]
    public void Largest_remainder_always_produces_exactly_ten_thousand_basis_points()
    {
        var outcomes = new[]
        {
            new OutcomeWeight(Guid.NewGuid(), 1m, 0),
            new OutcomeWeight(Guid.NewGuid(), 1m, 1),
            new OutcomeWeight(Guid.NewGuid(), 1m, 2)
        };

        var result = ProbabilityNormalizer.Normalize(outcomes);

        Assert.Equal(10_000, result.Sum(x => x.ProbabilityBps));
        Assert.Equal(new[] { 3_334, 3_333, 3_333 }, result.Select(x => x.ProbabilityBps));
    }
}
