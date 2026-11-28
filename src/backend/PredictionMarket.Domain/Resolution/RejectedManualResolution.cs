using System.Text.Json;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Resolution;

public sealed class RejectedManualResolution
{
    private RejectedManualResolution() { }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public int Revision { get; private set; }
    public ResolutionMethod Method { get; private set; }
    public Guid? WinningOutcomeId { get; private set; }
    public Guid ProposedByAdminId { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public string EvidenceJson { get; private set; } = "{}";
    public string? SourceUrl { get; private set; }
    public string PayoutsJson { get; private set; } = "[]";
    public Guid RejectedByAdminId { get; private set; }
    public DateTimeOffset RejectedAt { get; private set; }
    public string Reason { get; private set; } = "";

    public static RejectedManualResolution Archive(MarketResolution proposal, int revision, Guid actor, string reason, DateTimeOffset now)
    {
        if (proposal.Status != ResolutionStatus.Proposed || proposal.Method is not (ResolutionMethod.Manual or ResolutionMethod.Void) ||
            proposal.ConfirmedAt.HasValue || revision < 1 || proposal.Payouts.Count < 2)
            throw new DomainException("resolution_proposal_changed");
        return new()
        {
            Id = proposal.Id, MarketId = proposal.MarketId, Revision = revision, Method = proposal.Method,
            WinningOutcomeId = proposal.WinningOutcomeId, ProposedByAdminId = proposal.ProposedByUserId,
            ProposedAt = proposal.ProposedAt, EvidenceJson = proposal.EvidenceJson, SourceUrl = proposal.SourceUrl,
            PayoutsJson = JsonSerializer.Serialize(proposal.Payouts.OrderBy(p => p.OutcomeId)
                .Select(p => new { p.Id, p.ResolutionId, p.OutcomeId, p.PayoutAtoms }), JsonSerializerOptions.Web),
            RejectedByAdminId = actor, RejectedAt = now, Reason = reason
        };
    }
}
