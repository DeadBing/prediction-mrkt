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
    public async Task<FootballProtocolView?> GetAsync(Guid marketId, CancellationToken ct)
    {
        var match = await (from link in db.FootballMatchMarkets.AsNoTracking()
                           join row in db.FootballMatches on link.MatchId equals row.Id
                           where link.MarketId == marketId select row).SingleOrDefaultAsync(ct);
        if (match is null) return null;
        var proposal = await db.Set<FootballProtocol>().AsNoTracking().SingleOrDefaultAsync(x => x.MatchId == match.Id && x.SupersededAt == null, ct);
        var reviewsPriorResult = false;
        if (match.Status == FootballMatchStatus.Resolved && match.Provider == "oddsapi")
        {
            var priorEvidence = await (from link in db.FootballMatchMarkets.AsNoTracking()
                                       join resolution in db.MarketResolutions on link.MarketId equals resolution.MarketId
                                       where link.MatchId == match.Id && resolution.Method == ResolutionMethod.OddsApiScores &&
                                           resolution.Status == ResolutionStatus.Confirmed
                                       select resolution.EvidenceJson).ToListAsync(ct);
            reviewsPriorResult = priorEvidence.Any(evidence => !FootballProtocol.HasRegulationScope(evidence));
        }
        return new(match.Id, match.HomeTeam, match.AwayTeam, match.CommenceTime, await CanProposeAsync(match, ct), reviewsPriorResult,
            proposal?.Id, proposal?.HomeScore, proposal?.AwayScore, FootballEvidenceRedaction.Text(proposal?.SourceUrl), proposal?.ProposedBy, proposal?.ConfirmedBy);
    }

    private async Task<bool> CanProposeAsync(FootballMatch match, CancellationToken ct)
    {
        if (!match.HasMarkets ||
            !await db.Events.AnyAsync(e => e.Id == match.PredictionEventId && e.Grouping == MarketGrouping.MutuallyExclusive, ct)) return false;
        var siblings = await (from link in db.FootballMatchMarkets.AsNoTracking()
                              join market in db.Markets on link.MarketId equals market.Id
                              where link.MatchId == match.Id
                              select new { link.Variant, Market = market,
                                  HasResolution = db.MarketResolutions.Any(r => r.MarketId == market.Id) }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        if (!siblings.Select(s => s.Variant).Order().SequenceEqual(FootballMatchPlanner.Variants.Order()) ||
            !siblings.All(s => FootballMatchMarketTransactionLock.MatchesFixture(s.Market, match) && s.Market.ExpectedResolutionAt <= now))
            return false;
        if (match.Status != FootballMatchStatus.Resolved)
            return siblings.All(s => !s.HasResolution && s.Market.Status == MarketStatus.Closed);
        if (match.Provider != "oddsapi" || siblings.Any(s => s.Market.Status is not
                (MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)) ||
            await db.Set<FootballProtocol>().AnyAsync(p => p.MatchId == match.Id && p.ConfirmedAt != null, ct))
            return false;
        var ids = siblings.Select(s => s.Market.Id).ToArray();
        var baselines = await db.MarketResolutions.AsNoTracking().Where(r => ids.Contains(r.MarketId))
            .Select(r => new { r.Status, r.Method, r.EvidenceJson }).ToListAsync(ct);
        return baselines.Count == ids.Length && baselines.All(r => r.Status == ResolutionStatus.Confirmed &&
            r.Method == ResolutionMethod.OddsApiScores && !FootballProtocol.HasRegulationScope(r.EvidenceJson)) &&
            !await db.Set<ResolutionCorrection>().AnyAsync(r => ids.Contains(r.MarketId) && r.Status == ResolutionCorrectionStatus.Proposed, ct);
    }

    public async Task<Guid> ProposeAsync(Guid matchId, FootballProtocolRequest request, Guid actor, CancellationToken ct)
    {
        return await InShortTransactionAsync(async () =>
        {
            var match = await LoadMatchForUpdateAsync(matchId, ct);
            if (match is null || !match.HasMarkets)
                throw new DomainException("football_protocol_closed");
            if (match.Status == FootballMatchStatus.Resolved)
            {
                var confirmed = await db.Set<FootballProtocol>().SingleOrDefaultAsync(p => p.MatchId == matchId && p.ConfirmedAt != null, ct);
                if (confirmed is not null && confirmed.ProposedBy == actor && confirmed.HomeScore == request.HomeScore &&
                    confirmed.AwayScore == request.AwayScore && confirmed.SourceUrl == request.SourceUrl?.Trim() &&
                    await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                    return confirmed.Id;
                if (confirmed is not null) throw new DomainException("football_protocol_closed");
            }
            var target = await db.FootballMatchMarkets.Where(link => link.MatchId == matchId)
                .OrderBy(link => link.MarketId).Select(link => (Guid?)link.MarketId).FirstOrDefaultAsync(ct);
            if (!target.HasValue) throw new DomainException("football_protocol_closed");
            await LockMatchGroupAsync(matchId, target.Value, ct);
            if (!AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, actor, ct)) || !await CanProposeAsync(match, ct))
                throw new DomainException("football_protocol_closed");
            return await SaveProposalAsync(matchId, request, actor, ct);
        }, ct);
    }

    private async Task<Guid> SaveProposalAsync(Guid matchId, FootballProtocolRequest request, Guid actor, CancellationToken ct)
    {
        if (FootballEvidenceRedaction.Text(request.SourceUrl) != request.SourceUrl)
            throw new DomainException("invalid_football_protocol");
        var now = clock.GetUtcNow();
        var proposal = FootballProtocol.Propose(matchId, request.HomeScore, request.AwayScore, request.SourceUrl, actor, now);
        var prior = await db.Set<FootballProtocol>().SingleOrDefaultAsync(x => x.MatchId == matchId && x.SupersededAt == null, ct);
        if (prior is not null)
        {
            if (prior.HomeScore == proposal.HomeScore && prior.AwayScore == proposal.AwayScore && prior.SourceUrl == proposal.SourceUrl &&
                (prior.ProposedBy == actor || await AdminActors.IsActivePlatformAdminAsync(db, prior.ProposedBy, ct)))
                return prior.Id;
            prior.Supersede(now);
            await db.SaveChangesAsync(ct);
        }
        db.Add(proposal);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.football-protocol-proposed", JsonSerializer.Serialize(proposal), now));
        await db.SaveChangesAsync(ct);
        return proposal.Id;
    }

    public async Task ConfirmAsync(Guid matchId, Guid proposalId, Guid actor, CancellationToken ct)
    {
        if (await db.FootballMatches.AsNoTracking().AnyAsync(m => m.Id == matchId && m.Status == FootballMatchStatus.Resolved, ct))
        {
            await ConfirmPreviouslyResolvedAsync(matchId, proposalId, actor, ct);
            return;
        }
        if (await PersistResolutionAsync(matchId, actor, FootballOddsSettings.Read(configuration), ct, proposalId) != ResolutionOutcome.Created)
            throw new DomainException("football_protocol_closed");
    }

    private async Task ConfirmPreviouslyResolvedAsync(Guid matchId, Guid proposalId, Guid actor, CancellationToken ct)
    {
        var completed = await db.Set<FootballProtocol>().AsNoTracking()
            .SingleOrDefaultAsync(p => p.MatchId == matchId && p.Id == proposalId && p.ConfirmedAt != null, ct);
        if (completed is not null)
        {
            if (completed.ConfirmedBy != actor || !await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                throw new DomainException("football_protocol_closed");
            return;
        }
        await InShortTransactionAsync(async () =>
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
            var match = await LoadMatchForUpdateAsync(matchId, ct) ?? throw new DomainException("football_protocol_closed");
            var protocol = await db.Set<FootballProtocol>().SingleOrDefaultAsync(p => p.MatchId == matchId && p.Id == proposalId && p.SupersededAt == null, ct)
                ?? throw new DomainException("football_protocol_closed");
            if (protocol.ProposedBy == actor) throw new DomainException("second_admin_required");
            if (protocol.ConfirmedAt.HasValue)
            {
                if (protocol.ConfirmedBy != actor || !await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                    throw new DomainException("football_protocol_closed");
                return true;
            }
            var links = await db.FootballMatchMarkets.AsNoTracking().Where(l => l.MatchId == matchId).OrderBy(l => l.MarketId).ToListAsync(ct);
            if (links.Count != FootballMatchPlanner.Variants.Count) throw new DomainException("football_protocol_closed");
            var group = await LockMatchGroupAsync(matchId, links[0].MarketId, ct);
            foreach (var id in new[] { protocol.ProposedBy, actor }.Order())
                if (!AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, id, ct))) throw new DomainException("football_protocol_closed");
            if (!await CanProposeAsync(match, ct)) throw new DomainException("football_protocol_closed");

            var ids = group.MarketIds.ToArray();
            var baselines = await db.MarketResolutions.Where(r => ids.Contains(r.MarketId)).ToDictionaryAsync(r => r.MarketId, ct);
            var outcomes = await db.Outcomes.Where(o => ids.Contains(o.MarketId)).ToListAsync(ct);
            var prior = await db.Set<ResolutionCorrection>().AsNoTracking().Where(r => ids.Contains(r.MarketId))
                .OrderByDescending(r => r.RevisionNumber).ToListAsync(ct);
            var winner = FootballMatchResolver.Decide(protocol.HomeScore, protocol.AwayScore);
            var evidence = JsonSerializer.Serialize(new { Scope = "regulation-time", OfficialProtocol = protocol.Id,
                protocol.SourceUrl, protocol.HomeScore, protocol.AwayScore, protocol.ProposedBy, ConfirmedBy = actor, protocol.ProposedAt,
                match.ExternalEventId, match.HomeTeam, match.AwayTeam, match.CommenceTime, Winner = winner.ToString(),
                BaselineResolutionIds = ids.Select(id => baselines[id].Id),
                PreviousObservation = new { match.HomeScore, match.AwayScore, match.ScoreObservedAt, match.SourceUrl, match.VerificationSourceUrl } });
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
                var incident = ResolutionIncident.OpenManually(market.Id, baseline.Id, protocol.ProposedBy, reason, protocol.ProposedAt);
                var correction = ResolutionCorrection.Propose(market.Id, baseline.Id, latest?.Id, incident.Id, (latest?.RevisionNumber ?? 1) + 1,
                    kind, ResolutionMethod.Manual, paying, protocol.ProposedBy, reason, evidence, protocol.SourceUrl, protocol.ProposedAt);
                foreach (var o in siblingOutcomes) correction.AddPayout(o.Id, o.Id == paying ? MarketConstants.PayoutAtoms : 0);
                db.AddRange(incident, correction);
                revisions.Add((market, correction));
            }
            var confirmedAt = await new EfResolutionCorrectionService(db, clock).ConfirmLockedRevisionsAsync(revisions, actor, ct);
            protocol.Confirm(actor, confirmedAt);
            match.RecordOfficialScore(protocol, confirmedAt);
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.football-protocol-confirmed", evidence, confirmedAt));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }
}
