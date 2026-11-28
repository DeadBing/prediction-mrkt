using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Resolution;

// The caller holds the occurrence/release and all sibling markets throughout the operation.
internal sealed class GroupReviewCommand(Guid actor, GroupReviewRequest? request, Guid? confirmationId)
{
    public Guid Actor => actor;
    public bool IsConfirmation => confirmationId.HasValue;
    public GroupResolutionReview? Review { get; private set; }

    public async Task LoadConfirmedReplayAsync(PredictionMarketDbContext db, Guid eventId, CancellationToken ct)
    {
        Review = await db.Set<GroupResolutionReview>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == confirmationId &&
            r.EventId == eventId && r.ConfirmedAt != null && r.ConfirmedBy == actor, ct);
        if (Review is null || !await AdminActors.IsActivePlatformAdminAsync(db, actor, ct)) throw new DomainException("group_review_closed");
    }

    public async Task<GroupResolutionReview> StageAsync(PredictionMarketDbContext db, Guid eventId, Guid? incidentId,
        string sourceUrl, string factsJson, DateTimeOffset now, CancellationToken ct)
    {
        var pending = await db.Set<GroupResolutionReview>().SingleOrDefaultAsync(r => r.EventId == eventId &&
            r.ConfirmedAt == null && r.SupersededAt == null, ct);
        if (confirmationId is Guid id)
        {
            if (pending?.Id != id || pending.IncidentId != incidentId || pending.SourceUrl != sourceUrl ||
                pending.FactsJson != factsJson) throw new DomainException("group_review_changed");
            if (pending.ProposedBy == actor) throw new DomainException("second_admin_required");
            foreach (var admin in new[] { pending.ProposedBy, actor }.Order())
                if (!AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, admin, ct)))
                    throw new DomainException("group_review_closed");
            return Review = pending;
        }
        if (request is null || request.IncidentId != incidentId ||
            !AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, actor, ct)))
            throw new DomainException("group_review_closed");
        var candidate = GroupResolutionReview.Propose(eventId, incidentId, actor, now, request.Reason, sourceUrl, factsJson);
        if (pending is not null)
        {
            if (pending.ProposedBy == actor && pending.IncidentId == incidentId && pending.Reason == candidate.Reason &&
                pending.FactsJson == factsJson && pending.SourceUrl == sourceUrl) return Review = pending;
            pending.Supersede(now);
            await db.SaveChangesAsync(ct);
        }
        db.Add(candidate);
        return Review = candidate;
    }
}
