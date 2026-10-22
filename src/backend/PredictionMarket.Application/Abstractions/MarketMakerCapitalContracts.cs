using PredictionMarket.Application.Trading;
using System.Text.Json.Serialization;

namespace PredictionMarket.Application.Abstractions;

public sealed record MarketMakerCapitalRequest(Guid Id, long CapitalAtoms, long MaxLossAtoms, long CompleteSets,
    int SpreadAtoms, int Levels, int LevelSpacingAtoms, long QuoteSize, long MaxCashBudgetAtoms,
    long MaxInventoryPerOutcome, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MarketMakerFairValue? FairValue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AutomaticModel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ValuationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ReplacesProposalId = null);
public sealed record MarketMakerFairValue(string Source, DateTimeOffset ObservedAt, DateTimeOffset ValidUntil,
    IReadOnlyDictionary<Guid, int> ProbabilitiesBps);
public sealed record MarketMakerCapitalProposalView(Guid Id, Guid ProposedBy, Guid? ConfirmedBy, long ExpectedRevision,
    DateTimeOffset CreatedAt, DateTimeOffset? ConfirmedAt, DateTimeOffset? CancelledAt, MarketMakerCapitalRequest Request);
public sealed record MarketMakerCapitalView(Guid AccountId, long FundedAtoms, long MaxLossAtoms, long ReservedRiskAtoms,
    long Revision, Guid ApprovedProposalId, long AvailableAtoms, long ReservedAtoms, long ReturnedAtoms,
    long FinalLossAtoms, DateTimeOffset? ReturnedAt, MarketMakerRisk Risk, MarketMakerFairValue? FairValue = null,
    MarketMakerValuationView? Valuation = null);
public sealed record MarketMakerCapitalSnapshot(MarketMakerCapitalView? Capital, MarketMakerCapitalProposalView? PendingProposal,
    long PilotMaxLossAtoms, long PilotUsedRiskAtoms, bool RuntimeEnabled);
public interface IMarketMakerCapitalService
{
    Task<MarketMakerCapitalSnapshot> GetAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task<MarketMakerCapitalProposalView> ProposeAsync(Guid marketId, Guid adminId, MarketMakerCapitalRequest request, CancellationToken cancellationToken = default);
    Task<MarketMakerCapitalProposalView> ConfirmAsync(Guid marketId, Guid proposalId, Guid adminId, CancellationToken cancellationToken = default);
    Task ReturnSettledAsync(int maxMarkets, CancellationToken cancellationToken = default);
}
