using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Resolution;

public sealed class GroupResolutionReview
{
    private GroupResolutionReview() { }
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid? IncidentId { get; private set; }
    public Guid ProposedBy { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public string Reason { get; private set; } = "";
    public string SourceUrl { get; private set; } = "";
    public string FactsJson { get; private set; } = "";

    public static GroupResolutionReview Propose(Guid eventId, Guid? incidentId, Guid actor, DateTimeOffset now,
        string reason, string sourceUrl, string factsJson)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 ||
            string.IsNullOrWhiteSpace(sourceUrl) || sourceUrl.Length > 1000 ||
            !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !(incidentId == null && uri.Scheme == "mock")) ||
            uri.UserInfo.Length != 0) throw new DomainException("group_review_invalid");
        return new() { Id = Guid.NewGuid(), EventId = eventId, IncidentId = incidentId, ProposedBy = actor,
            ProposedAt = now, Reason = reason.Trim(), SourceUrl = sourceUrl, FactsJson = factsJson };
    }

    public void Supersede(DateTimeOffset now)
    {
        if (ConfirmedAt.HasValue || SupersededAt.HasValue) throw new DomainException("group_review_closed");
        SupersededAt = now;
    }

    public void Confirm(Guid actor, DateTimeOffset now)
    {
        if (actor == ProposedBy) throw new DomainException("second_admin_required");
        if (ConfirmedAt.HasValue || SupersededAt.HasValue) throw new DomainException("group_review_closed");
        ConfirmedBy = actor;
        ConfirmedAt = now;
    }
}
