using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

internal sealed partial class EfFootballOddsAutomationService
{
    private IQueryable<ResolutionIncident> OpenMatchIncidents(Guid matchId) =>
        from link in db.FootballMatchMarkets.AsNoTracking()
        join incident in db.Set<ResolutionIncident>().AsNoTracking() on link.MarketId equals incident.MarketId
        join resolution in db.MarketResolutions.AsNoTracking() on incident.BaselineResolutionId equals resolution.Id
        where link.MatchId == matchId && incident.Status == ResolutionIncidentStatus.Open &&
            resolution.MarketId == link.MarketId && resolution.Status == ResolutionStatus.Confirmed
        select incident;

    private IQueryable<FootballProtocolRevision> PendingIncidentProposals(Guid matchId) =>
        db.Set<FootballProtocolRevision>().Where(r => r.MatchId == matchId && r.ConfirmedAt == null && r.SupersededAt == null);

    private Task<Guid?> ReadOpenIncidentIdAsync(Guid matchId, Guid? preferredId, CancellationToken ct) =>
        OpenMatchIncidents(matchId).OrderByDescending(i => i.Id == preferredId).ThenBy(i => i.Id)
            .Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);

    private Task<FootballProtocolRevision?> LatestConfirmedIncidentProtocolAsync(Guid matchId, CancellationToken ct) =>
        db.Set<FootballProtocolRevision>().AsNoTracking().Where(r => r.MatchId == matchId && r.ConfirmedAt != null)
            .OrderByDescending(r => r.RevisionNumber).FirstOrDefaultAsync(ct);

    private async Task<FootballProtocolView?> ReadIncidentProtocolViewAsync(FootballMatch match, FootballProtocol original, CancellationToken ct)
    {
        var previous = await LatestConfirmedIncidentProtocolAsync(match.Id, ct);
        var pending = await PendingIncidentProposals(match.Id).AsNoTracking().SingleOrDefaultAsync(ct);
        var incidentId = await ReadOpenIncidentIdAsync(match.Id, pending?.IncidentId, ct);
        var canPropose = incidentId.HasValue && await CanProposeAsync(match, ct, incidentId);
        var reviewingPending = canPropose && pending is not null && pending.IncidentId == incidentId && pending.PreviousRevisionId == previous?.Id;
        var shown = reviewingPending ? pending : previous;
        if (!canPropose && shown is null) return null;

        var previousProtocolId = canPropose ? previous?.Id ?? original.Id : shown?.PreviousRevisionId ?? original.Id;
        return new(match.Id, match.HomeTeam, match.AwayTeam, match.CommenceTime, canPropose, true,
            shown?.Id ?? original.Id, shown?.HomeScore ?? original.HomeScore, shown?.AwayScore ?? original.AwayScore,
            FootballEvidenceRedaction.Text(shown?.SourceUrl ?? original.SourceUrl), shown?.ProposedBy ?? original.ProposedBy,
            shown is null ? original.ConfirmedBy : shown.ConfirmedBy, canPropose ? incidentId : shown?.IncidentId, previousProtocolId);
    }

    private async Task<Guid> SaveIncidentProposalAsync(FootballMatch match, FootballProtocolRequest request, Guid incidentId, Guid originalId, Guid actor,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var score = NewProtocolProposal(match.Id, request, actor, now);
        var replay = await db.Set<FootballProtocolRevision>().AsNoTracking().SingleOrDefaultAsync(r => r.MatchId == match.Id &&
            r.IncidentId == incidentId && r.ConfirmedAt != null && r.ProposedBy == actor && r.HomeScore == score.HomeScore &&
            r.AwayScore == score.AwayScore && r.SourceUrl == score.SourceUrl, ct);
        if (replay is not null) return replay.Id;
        if (!await CanProposeAsync(match, ct, incidentId)) throw new DomainException("football_protocol_closed");

        var previous = await LatestConfirmedIncidentProtocolAsync(match.Id, ct);
        var pending = await PendingIncidentProposals(match.Id).SingleOrDefaultAsync(ct);
        if (pending is not null)
        {
            if (pending.IncidentId == incidentId && pending.PreviousRevisionId == previous?.Id && pending.HomeScore == score.HomeScore &&
                pending.AwayScore == score.AwayScore && pending.SourceUrl == score.SourceUrl &&
                (pending.ProposedBy == actor || await AdminActors.IsActivePlatformAdminAsync(db, pending.ProposedBy, ct)))
                return pending.Id;
            pending.Supersede(now);
            await db.SaveChangesAsync(ct);
        }
        var revision = FootballProtocolRevision.Propose(score, originalId, incidentId, previous);
        db.Add(revision);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.football-protocol-proposed", JsonSerializer.Serialize(revision), now));
        await db.SaveChangesAsync(ct);
        return revision.Id;
    }

    private async Task ConfirmIncidentProtocolAsync(FootballProtocolRevision candidate, Guid actor, CancellationToken ct)
    {
        if (candidate.ConfirmedAt.HasValue)
        {
            if (candidate.ConfirmedBy != actor || !await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                throw new DomainException("football_protocol_closed");
            return;
        }
        await InShortTransactionAsync(async () =>
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
            var match = await LoadMatchForUpdateAsync(candidate.MatchId, ct) ?? throw new DomainException("football_protocol_closed");
            var revision = await db.Set<FootballProtocolRevision>().SingleOrDefaultAsync(r => r.Id == candidate.Id && r.SupersededAt == null, ct)
                ?? throw new DomainException("football_protocol_closed");
            if (revision.ProposedBy == actor) throw new DomainException("second_admin_required");
            if (revision.ConfirmedAt.HasValue)
            {
                if (revision.ConfirmedBy != actor || !await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                    throw new DomainException("football_protocol_closed");
                return true;
            }

            var links = await db.FootballMatchMarkets.AsNoTracking().Where(l => l.MatchId == match.Id).OrderBy(l => l.MarketId).ToListAsync(ct);
            if (links.Count != FootballMatchPlanner.Variants.Count) throw new DomainException("football_protocol_closed");
            var group = await LockMatchGroupAsync(match.Id, links[0].MarketId, ct);
            foreach (var id in new[] { revision.ProposedBy, actor }.Order())
                if (!AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, id, ct))) throw new DomainException("football_protocol_closed");
            var previous = await LatestConfirmedIncidentProtocolAsync(match.Id, ct);
            if (revision.PreviousRevisionId != previous?.Id || !await CanProposeAsync(match, ct, revision.IncidentId))
                throw new DomainException("football_protocol_closed");

            var score = new ProtocolCorrectionScore(revision.OriginalProtocolId, revision.HomeScore, revision.AwayScore, revision.SourceUrl,
                revision.ProposedBy, revision.ProposedAt, revision.Id, revision.PreviousRevisionId ?? revision.OriginalProtocolId, revision.IncidentId);
            var confirmedAt = await ApplyProtocolCorrectionAsync(match, group, links, score, actor, ct);
            revision.Confirm(actor, confirmedAt);
            match.RecordOfficialScore(revision, confirmedAt);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    private sealed record ProtocolCorrectionScore(Guid OriginalProtocolId, int HomeScore, int AwayScore, string SourceUrl,
        Guid ProposedBy, DateTimeOffset ProposedAt, Guid? RevisionId = null, Guid? PreviousProtocolId = null, Guid? IncidentId = null);

    private async Task<DateTimeOffset> ApplyProtocolCorrectionAsync(FootballMatch match, FootballMatchMarketLockScope group,
        IReadOnlyList<FootballMatchMarket> links, ProtocolCorrectionScore score, Guid actor, CancellationToken ct)
    {
        var ids = group.MarketIds.ToArray();
        var settling = group.Markets.Where(m => m.Status == MarketStatus.Settling).ToArray();
        if (settling.Length != 0)
        {
            var settlementKeys = settling.Select(m => $"settlement:{m.Id}").ToArray();
            if (await db.LedgerJournals.AnyAsync(j => settlementKeys.Contains(j.IdempotencyKey), ct))
                throw new DomainException("football_protocol_closed");
        }
        var baselines = await db.MarketResolutions.Where(r => ids.Contains(r.MarketId)).ToDictionaryAsync(r => r.MarketId, ct);
        var outcomes = await db.Outcomes.Where(o => ids.Contains(o.MarketId)).ToListAsync(ct);
        var prior = await db.Set<ResolutionCorrection>().AsNoTracking().Where(r => ids.Contains(r.MarketId))
            .OrderByDescending(r => r.RevisionNumber).ToListAsync(ct);
        var openIncidents = await OpenMatchIncidents(match.Id).OrderByDescending(i => i.Id == score.IncidentId).ThenBy(i => i.Id).ToArrayAsync(ct);
        var winner = FootballMatchResolver.Decide(score.HomeScore, score.AwayScore);
        // The original protocol marker remains readable by legacy settlement binaries and their PostgreSQL guard.
        var evidence = JsonSerializer.Serialize(new
        {
            Scope = "regulation-time", OfficialProtocol = score.OriginalProtocolId, OfficialProtocolRevision = score.RevisionId,
            score.PreviousProtocolId, score.IncidentId, score.SourceUrl, score.HomeScore, score.AwayScore, score.ProposedBy,
            ConfirmedBy = actor, score.ProposedAt, match.ExternalEventId, match.HomeTeam, match.AwayTeam, match.CommenceTime,
            Winner = winner.ToString(), BaselineResolutionIds = ids.Select(id => baselines[id].Id),
            PreviousObservation = new { match.HomeScore, match.AwayScore, match.ScoreObservedAt, match.SourceUrl, match.VerificationSourceUrl }
        });
        var revisions = new List<(Market, ResolutionCorrection)>();
        const string reason = "Official match protocol confirmed the regulation-time score for the full football group.";
        foreach (var market in group.Markets)
        {
            var baseline = baselines[market.Id];
            var siblingOutcomes = outcomes.Where(o => o.MarketId == market.Id).ToArray();
            if (siblingOutcomes.Length != 2 || siblingOutcomes.Count(o => o.Slug == "yes") != 1 || siblingOutcomes.Count(o => o.Slug == "no") != 1)
                throw new DomainException("football_protocol_closed");
            var yes = links.Single(l => l.MarketId == market.Id).Variant == winner;
            var paying = siblingOutcomes.Single(o => o.Slug == (yes ? "yes" : "no")).Id;
            var latest = prior.FirstOrDefault(r => r.MarketId == market.Id);
            var active = prior.FirstOrDefault(r => r.MarketId == market.Id && r.Status == ResolutionCorrectionStatus.Confirmed);
            var kind = (active is null ? baseline.WinningOutcomeId : active.WinningOutcomeId) == paying
                ? ResolutionCorrectionKind.Reaffirmation : ResolutionCorrectionKind.Correction;
            var incident = openIncidents.FirstOrDefault(i => i.MarketId == market.Id && i.BaselineResolutionId == baseline.Id);
            if (incident is null)
            {
                incident = ResolutionIncident.OpenManually(market.Id, baseline.Id, score.ProposedBy, reason, score.ProposedAt);
                db.Add(incident);
            }
            var correction = ResolutionCorrection.Propose(market.Id, baseline.Id, latest?.Id, incident.Id, (latest?.RevisionNumber ?? 1) + 1,
                kind, ResolutionMethod.Manual, paying, score.ProposedBy, reason, evidence, score.SourceUrl, score.ProposedAt);
            foreach (var o in siblingOutcomes) correction.AddPayout(o.Id, o.Id == paying ? MarketConstants.PayoutAtoms : 0);
            db.Add(correction);
            revisions.Add((market, correction));
        }
        var confirmedAt = await new EfResolutionCorrectionService(db, clock).ConfirmLockedRevisionsAsync(revisions, actor, ct);
        foreach (var market in settling) market.ReopenResolutionChallenge(confirmedAt);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.football-protocol-confirmed", evidence, confirmedAt));
        return confirmedAt;
    }
}
