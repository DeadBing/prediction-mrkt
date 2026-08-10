using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Markets;

public sealed record OutcomeWeight(Guid OutcomeId, decimal Weight, int SortOrder);
public sealed record NormalizedProbability(Guid OutcomeId, int ProbabilityBps);

public static class ProbabilityNormalizer
{
    public static IReadOnlyList<NormalizedProbability> Normalize(IEnumerable<OutcomeWeight> weights)
    {
        var values = weights.ToArray();
        if (values.Length is < MarketConstants.MinOutcomes or > MarketConstants.MaxOutcomes || values.Any(x => x.Weight <= 0))
            throw new DomainException("Probability weights must be positive and contain 2 to 10 outcomes.");

        var total = values.Sum(x => x.Weight);
        var parts = values.Select(x =>
        {
            var exact = MarketConstants.ProbabilityBasisPoints * x.Weight / total;
            var floor = decimal.ToInt32(decimal.Floor(exact));
            return new { x.OutcomeId, x.SortOrder, Value = floor, Remainder = exact - floor };
        }).ToArray();

        var missing = MarketConstants.ProbabilityBasisPoints - parts.Sum(x => x.Value);
        var winners = parts.OrderByDescending(x => x.Remainder).ThenBy(x => x.SortOrder).ThenBy(x => x.OutcomeId).Take(missing).Select(x => x.OutcomeId).ToHashSet();
        return parts.OrderBy(x => x.SortOrder).Select(x => new NormalizedProbability(x.OutcomeId, x.Value + (winners.Contains(x.OutcomeId) ? 1 : 0))).ToArray();
    }
}
