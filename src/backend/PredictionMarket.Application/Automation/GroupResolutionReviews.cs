namespace PredictionMarket.Application.Automation;

public sealed record GroupReviewRequest(string Reason, string? Actual = null, string? SourceUrl = null, Guid? IncidentId = null);
public sealed record GroupReviewProposal(Guid Id, Guid ProposedBy, DateTimeOffset ProposedAt, Guid? ConfirmedBy,
    DateTimeOffset? ConfirmedAt, string Reason, string SourceUrl, string FactsJson);
public sealed record GroupReviewView(string Family, bool CanPropose, Guid? IncidentId, GroupReviewProposal? Proposal);

public interface IGroupResolutionReviewService
{
    Task<GroupReviewView?> GetAsync(Guid marketId, CancellationToken ct);
    Task<Guid> ProposeAsync(Guid marketId, GroupReviewRequest request, Guid actor, CancellationToken ct);
    Task ConfirmAsync(Guid marketId, Guid proposalId, Guid actor, CancellationToken ct);
}
