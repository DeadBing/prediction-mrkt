using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

public sealed class FootballProtocolRevision
{
    private FootballProtocolRevision() { }

    public Guid Id { get; private set; }
    public Guid MatchId { get; private set; }
    public Guid OriginalProtocolId { get; private set; }
    public Guid? PreviousRevisionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public int RevisionNumber { get; private set; }
    public int HomeScore { get; private set; }
    public int AwayScore { get; private set; }
    public string SourceUrl { get; private set; } = "";
    public Guid ProposedBy { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }

    public static FootballProtocolRevision Propose(FootballProtocol score, Guid originalProtocolId, Guid incidentId,
        FootballProtocolRevision? previous) => new()
    {
        Id = score.Id,
        MatchId = score.MatchId,
        OriginalProtocolId = originalProtocolId,
        PreviousRevisionId = previous?.Id,
        IncidentId = incidentId,
        RevisionNumber = checked((previous?.RevisionNumber ?? 0) + 1),
        HomeScore = score.HomeScore,
        AwayScore = score.AwayScore,
        SourceUrl = score.SourceUrl,
        ProposedBy = score.ProposedBy,
        ProposedAt = score.ProposedAt
    };

    public void Supersede(DateTimeOffset now)
    {
        if (ConfirmedAt.HasValue) throw new DomainException("football_protocol_closed");
        SupersededAt ??= now;
    }

    public void Confirm(Guid actor, DateTimeOffset now)
    {
        if (actor == ProposedBy) throw new DomainException("second_admin_required");
        if (SupersededAt.HasValue || ConfirmedAt.HasValue) throw new DomainException("football_protocol_closed");
        ConfirmedBy = actor;
        ConfirmedAt = now;
    }
}
