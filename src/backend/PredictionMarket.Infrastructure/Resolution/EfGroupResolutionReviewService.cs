using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Resolution;

internal sealed class EfGroupResolutionReviewService(PredictionMarketDbContext db,
    EfNaturalEarthquakeAutomationService earthquakes, TimeProvider clock) : IGroupResolutionReviewService
{
    private IQueryable<ResolutionIncident> OpenEconomicIncidents(Guid eventId) =>
        from incident in db.Set<ResolutionIncident>().AsNoTracking()
        join market in db.Markets on incident.MarketId equals market.Id
        where market.EventId == eventId && incident.Status == ResolutionIncidentStatus.Open
        orderby incident.Id
        select incident;

    public async Task<GroupReviewView?> GetAsync(Guid marketId, CancellationToken ct)
    {
        var market = await db.Markets.AsNoTracking().SingleOrDefaultAsync(m => m.Id == marketId, ct);
        if (market is null || market.Template is not (MarketTemplate.EconomicRelease or MarketTemplate.NaturalEarthquake)) return null;
        var quake = market.Template == MarketTemplate.NaturalEarthquake;
        var incident = quake ? null : await OpenEconomicIncidents(market.EventId)
            .Where(i => i.Trigger == ResolutionIncidentTrigger.AcceptedDispute).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
        var eligible = quake ? await db.NaturalEarthquakeOccurrences.AnyAsync(o => o.PredictionEventId == market.EventId &&
            o.Status == NaturalOccurrenceStatus.Stalled && (o.MagnitudeConditionMetAt != null || o.CountConditionMetAt != null), ct) : incident.HasValue;
        var review = await db.Set<GroupResolutionReview>().AsNoTracking().Where(r => r.EventId == market.EventId &&
            r.SupersededAt == null && (!eligible || r.IncidentId == incident)).OrderByDescending(r => r.ProposedAt)
            .ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (!eligible && review == null) return null;
        return new(quake ? "earthquake" : "economic", eligible, incident,
            review is null ? null : new(review.Id, review.ProposedBy, review.ProposedAt, review.ConfirmedBy, review.ConfirmedAt,
                review.Reason, review.SourceUrl, review.FactsJson));
    }

    public Task<Guid> ProposeAsync(Guid marketId, GroupReviewRequest request, Guid actor, CancellationToken ct) =>
        ExecuteAsync(marketId, request, null, actor, ct);

    public async Task ConfirmAsync(Guid marketId, Guid proposalId, Guid actor, CancellationToken ct) =>
        _ = await ExecuteAsync(marketId, null, proposalId, actor, ct);

    private async Task<Guid> ExecuteAsync(Guid marketId, GroupReviewRequest? request, Guid? proposalId, Guid actor, CancellationToken ct)
    {
        var market = await db.Markets.AsNoTracking().SingleOrDefaultAsync(m => m.Id == marketId, ct)
            ?? throw new DomainException("group_review_closed");
        var proposal = proposalId.HasValue ? await db.Set<GroupResolutionReview>().AsNoTracking().SingleOrDefaultAsync(r =>
            r.Id == proposalId && r.EventId == market.EventId && r.SupersededAt == null, ct) : null;
        if (proposalId.HasValue && proposal is null) throw new DomainException("group_review_changed");
        if (proposal?.ConfirmedAt != null)
        {
            if (proposal.ConfirmedBy == actor && await AdminActors.IsActivePlatformAdminAsync(db, actor, ct)) return proposal.Id;
            throw new DomainException("group_review_closed");
        }
        var command = new GroupReviewCommand(actor, request, proposalId);
        if (market.Template == MarketTemplate.NaturalEarthquake)
        {
            if (request is { Actual: not null } or { SourceUrl: not null } or { IncidentId: not null })
                throw new DomainException("group_review_invalid");
            var occurrence = await db.NaturalEarthquakeMarkets.AsNoTracking().Where(l => l.MarketId == marketId)
                .Select(l => (Guid?)l.OccurrenceId).SingleOrDefaultAsync(ct) ?? throw new DomainException("group_review_closed");
            return await earthquakes.ReviewContradictionAsync(occurrence, command, ct);
        }
        if (market.Template != MarketTemplate.EconomicRelease) throw new DomainException("group_review_closed");
        var actualInput = request?.Actual;
        if (proposal is not null)
        {
            using var stored = JsonDocument.Parse(proposal.FactsJson);
            actualInput = stored.RootElement.GetProperty("Actual").GetString();
        }
        if (!TryParseActual(actualInput, out var actual)) throw new DomainException("group_review_invalid");
        var sourceUrl = (request?.SourceUrl ?? proposal?.SourceUrl)?.Trim() ?? "";
        if (FootballEvidenceRedaction.Text(sourceUrl) != sourceUrl) throw new DomainException("group_review_invalid");
        var incidentId = request?.IncidentId ?? proposal?.IncidentId ?? throw new DomainException("group_review_closed");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
            var group = await EconomicReleaseMarketTransactionLock.AcquireAndLoadAsync(db, marketId, ct);
            if (group?.ReleaseId is not Guid releaseId) throw new DomainException("group_review_closed");
            if (proposalId.HasValue && await db.Set<GroupResolutionReview>().AsNoTracking().AnyAsync(r => r.Id == proposalId &&
                    r.ConfirmedBy == actor && r.ConfirmedAt != null, ct) && await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                return proposalId.Value;
            var release = await db.EconomicReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId, ct);
            var ids = group.MarketIds.ToArray();
            var now = clock.GetUtcNow();
            if (release.Status != EconomicReleaseStatus.Resolved || release.PreviousValueNum is not decimal previous ||
                release.EpsilonUsed is not decimal epsilon || !await db.Events.AnyAsync(e => e.Id == group.EventId &&
                    e.Grouping == MarketGrouping.MutuallyExclusive, ct) ||
                group.Markets.Any(m => m.ExpectedResolutionAt is null || m.ExpectedResolutionAt > now ||
                    m.Status is not (MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)))
                throw new DomainException("group_review_closed");
            var incidents = await OpenEconomicIncidents(group.EventId).ToListAsync(ct);
            var baselines = await db.MarketResolutions.Where(r => ids.Contains(r.MarketId)).OrderBy(r => r.MarketId).ToListAsync(ct);
            var prior = await db.Set<ResolutionCorrection>().AsNoTracking().Where(r => ids.Contains(r.MarketId))
                .OrderByDescending(r => r.RevisionNumber).ThenBy(r => r.MarketId).ToListAsync(ct);
            if (baselines.Count != ids.Length || baselines.Any(r => r.Status != ResolutionStatus.Confirmed) ||
                prior.Any(r => r.Status == ResolutionCorrectionStatus.Proposed) ||
                incidents.All(i => i.Id != incidentId || i.Trigger != ResolutionIncidentTrigger.AcceptedDispute) ||
                incidents.Any(i => baselines.All(r => r.Id != i.BaselineResolutionId || r.MarketId != i.MarketId)))
                throw new DomainException("group_review_closed");
            var settling = group.Markets.Where(m => m.Status == MarketStatus.Settling).ToArray();
            var settlementKeys = settling.Select(m => $"settlement:{m.Id}").ToArray();
            if (settlementKeys.Length != 0 && await db.LedgerJournals.AnyAsync(j => settlementKeys.Contains(j.IdempotencyKey), ct))
                throw new DomainException("group_review_closed");
            var direction = EconomicReleaseResolver.Decide(actual, previous, epsilon);
            var winner = EconomicReleaseResolver.WinningVariant(direction);
            var links = await db.EconomicReleaseMarkets.AsNoTracking().Where(l => l.ReleaseId == releaseId).OrderBy(l => l.MarketId).ToListAsync(ct);
            var blockingDisputes = await db.Set<MarketDispute>().AsNoTracking().Where(d => ids.Contains(d.MarketId) &&
                    (d.Status == MarketDisputeStatus.PendingReview || d.Status == MarketDisputeStatus.Accepted))
                .OrderBy(d => d.Id).Select(d => new { d.Id, d.Status, d.BondStatus }).ToListAsync(ct);
            var incidentList = string.Join(",", incidents.Select(i => i.Id.ToString("D")));
            var disputeList = string.Join(",", blockingDisputes.Select(d => $"{d.Id:D}:{d.Status}:{d.BondStatus}"));
            var facts = JsonSerializer.Serialize(new { release.Provider, release.ExternalId, release.PublishTime,
                OriginalActual = release.ActualValueNum, Previous = previous, Epsilon = epsilon,
                Actual = actual.ToString("0.##################", CultureInfo.InvariantCulture), Winner = winner.ToString(),
                Direction = direction.ToString(), Siblings = links.Select(l => new { l.MarketId, Variant = l.Variant.ToString() }),
                Baselines = baselines.Select(r => r.Id), LatestRevisions = prior.GroupBy(r => r.MarketId).Select(g => g.First().Id),
                IncidentCount = incidents.Count, IncidentsSha256 = Digest(incidentList),
                DisputeCount = blockingDisputes.Count, DisputesSha256 = Digest(disputeList) });
            var review = await command.StageAsync(db, group.EventId, incidentId, sourceUrl, facts, now, ct);
            if (command.IsConfirmation)
            {
                var outcomes = await db.Outcomes.Where(o => ids.Contains(o.MarketId)).ToListAsync(ct);
                var evidence = JsonSerializer.Serialize(new { GroupReviewId = review.Id, review.ProposedBy, ConfirmedBy = actor,
                    review.IncidentId, review.SourceUrl, Facts = JsonSerializer.Deserialize<JsonElement>(facts) });
                // Apply revisions under the same locks and transaction as the second signature.
                var revisions = new List<(Market, ResolutionCorrection)>();
                var reason = review.Reason;
                foreach (var sibling in group.Markets)
                {
                    var baseline = baselines.Single(r => r.MarketId == sibling.Id);
                    var siblingOutcomes = outcomes.Where(o => o.MarketId == sibling.Id).ToArray();
                    if (siblingOutcomes.Length != 2 || siblingOutcomes.Count(o => o.Slug == "yes") != 1 || siblingOutcomes.Count(o => o.Slug == "no") != 1)
                        throw new DomainException("group_review_closed");
                    var yes = links.Single(l => l.MarketId == sibling.Id).Variant == winner;
                    var paying = siblingOutcomes.Single(o => o.Slug == (yes ? "yes" : "no")).Id;
                    var latest = prior.FirstOrDefault(r => r.MarketId == sibling.Id);
                    var active = prior.FirstOrDefault(r => r.MarketId == sibling.Id && r.Status == ResolutionCorrectionStatus.Confirmed);
                    var kind = (active is null ? baseline.WinningOutcomeId : active.WinningOutcomeId) == paying
                        ? ResolutionCorrectionKind.Reaffirmation : ResolutionCorrectionKind.Correction;
                    var incident = incidents.FirstOrDefault(i => i.MarketId == sibling.Id && i.BaselineResolutionId == baseline.Id);
                    if (incident is null)
                    {
                        incident = ResolutionIncident.OpenManually(sibling.Id, baseline.Id, review.ProposedBy, reason, review.ProposedAt);
                        db.Add(incident);
                    }
                    var correction = ResolutionCorrection.Propose(sibling.Id, baseline.Id, latest?.Id, incident.Id, (latest?.RevisionNumber ?? 1) + 1,
                        kind, ResolutionMethod.Manual, paying, review.ProposedBy, reason, evidence, review.SourceUrl, review.ProposedAt);
                    foreach (var o in siblingOutcomes) correction.AddPayout(o.Id, o.Id == paying ? MarketConstants.PayoutAtoms : 0);
                    db.Add(correction);
                    revisions.Add((sibling, correction));
                }
                var confirmedAt = await new EfResolutionCorrectionService(db, clock).ConfirmLockedRevisionsAsync(revisions, actor, ct);
                foreach (var sibling in settling) sibling.ReopenResolutionChallenge(confirmedAt);
                db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.economic-release-corrected", evidence, confirmedAt));
                review.Confirm(actor, confirmedAt);
            }
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return review.Id;
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private static string Digest(string orderedEntries) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(orderedEntries)));

    // Keep the proposed value exact in System.Decimal and numeric(38,18).
    private static bool TryParseActual(string? input, out decimal value)
    {
        value = default;
        if (input is null || input.Length > 40) return false;
        var raw = input.Trim();
        if (raw.StartsWith('+')) raw = raw[1..];
        if (raw.StartsWith('+') || input.TrimStart().StartsWith("+-", StringComparison.Ordinal)) return false;
        if (!decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            return false;
        var unsigned = raw.TrimStart('-').Split('.');
        var integral = unsigned[0].TrimStart('0');
        var fraction = unsigned.Length == 2 ? unsigned[1].TrimEnd('0') : "";
        var canonical = (integral.Length == 0 ? "0" : integral) + (fraction.Length == 0 ? "" : "." + fraction);
        return integral.Length <= 20 && fraction.Length <= 18 &&
            Math.Abs(value).ToString("0.##################", CultureInfo.InvariantCulture) == canonical;
    }
}
