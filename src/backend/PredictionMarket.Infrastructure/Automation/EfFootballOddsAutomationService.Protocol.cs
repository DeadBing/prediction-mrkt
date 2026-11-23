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
        if (proposal?.ConfirmedAt is not null && await ReadIncidentProtocolViewAsync(match, proposal, ct) is { } review)
            return review;
        var openIncidentId = match.Status == FootballMatchStatus.Resolved && proposal?.ConfirmedAt is null
            ? await ReadOpenIncidentIdAsync(match.Id, proposal?.IncidentId, ct)
            : null;
        var reviewsPriorResult = openIncidentId.HasValue || proposal?.IncidentId is not null;
        if (!reviewsPriorResult && match.Status == FootballMatchStatus.Resolved && match.Provider == "oddsapi")
        {
            var priorEvidence = await (from link in db.FootballMatchMarkets.AsNoTracking()
                                       join resolution in db.MarketResolutions on link.MarketId equals resolution.MarketId
                                       where link.MatchId == match.Id && resolution.Method == ResolutionMethod.OddsApiScores &&
                                           resolution.Status == ResolutionStatus.Confirmed
                                       select resolution.EvidenceJson).ToListAsync(ct);
            reviewsPriorResult = priorEvidence.Any(evidence => !FootballProtocol.HasRegulationScope(evidence));
        }
        if (proposal is not null && proposal.ConfirmedAt is null && proposal.IncidentId != openIncidentId)
            proposal = null;
        return new(match.Id, match.HomeTeam, match.AwayTeam, match.CommenceTime, await CanProposeAsync(match, ct, openIncidentId), reviewsPriorResult,
            proposal?.Id, proposal?.HomeScore, proposal?.AwayScore, FootballEvidenceRedaction.Text(proposal?.SourceUrl), proposal?.ProposedBy,
            proposal?.ConfirmedBy, openIncidentId ?? proposal?.IncidentId);
    }

    private async Task<bool> CanProposeAsync(FootballMatch match, CancellationToken ct, Guid? incidentId = null)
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
            return incidentId is null && siblings.All(s => !s.HasResolution && s.Market.Status == MarketStatus.Closed);
        if (siblings.Any(s => s.Market.Status is not
                (MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)))
            return false;
        if (incidentId is null && (match.Provider != "oddsapi" ||
            await db.Set<FootballProtocol>().AnyAsync(p => p.MatchId == match.Id && p.ConfirmedAt != null, ct))) return false;
        var ids = siblings.Select(s => s.Market.Id).ToArray();
        var baselines = await db.MarketResolutions.AsNoTracking().Where(r => ids.Contains(r.MarketId))
            .Select(r => new { r.Status, r.Method, r.EvidenceJson }).ToListAsync(ct);
        if (baselines.Count != ids.Length || baselines.Any(r => r.Status != ResolutionStatus.Confirmed) ||
            await db.Set<ResolutionCorrection>().AnyAsync(r => ids.Contains(r.MarketId) && r.Status == ResolutionCorrectionStatus.Proposed, ct))
            return false;
        if (incidentId is Guid incident)
            return await OpenMatchIncidents(match.Id).AnyAsync(i => i.Id == incident, ct);
        return baselines.All(r => r.Method == ResolutionMethod.OddsApiScores && !FootballProtocol.HasRegulationScope(r.EvidenceJson)) &&
            !await OpenMatchIncidents(match.Id).AnyAsync(ct);
    }

    public async Task<Guid> ProposeAsync(Guid matchId, FootballProtocolRequest request, Guid actor, CancellationToken ct)
    {
        return await InShortTransactionAsync(async () =>
        {
            var match = await LoadMatchForUpdateAsync(matchId, ct);
            if (match is null || !match.HasMarkets)
                throw new DomainException("football_protocol_closed");
            var confirmed = match.Status == FootballMatchStatus.Resolved
                ? await db.Set<FootballProtocol>().SingleOrDefaultAsync(p => p.MatchId == matchId && p.ConfirmedAt != null, ct)
                : null;
            if (confirmed is not null)
            {
                if (confirmed.IncidentId == request.IncidentId && confirmed.ProposedBy == actor && confirmed.HomeScore == request.HomeScore &&
                    confirmed.AwayScore == request.AwayScore && confirmed.SourceUrl == request.SourceUrl?.Trim() &&
                    await AdminActors.IsActivePlatformAdminAsync(db, actor, ct))
                    return confirmed.Id;
                if (request.IncidentId is null) throw new DomainException("football_protocol_closed");
            }
            var target = await db.FootballMatchMarkets.Where(link => link.MatchId == matchId)
                .OrderBy(link => link.MarketId).Select(link => (Guid?)link.MarketId).FirstOrDefaultAsync(ct);
            if (!target.HasValue) throw new DomainException("football_protocol_closed");
            await LockMatchGroupAsync(matchId, target.Value, ct);
            if (!AdminActors.IsActivePlatformAdmin(await AdminActors.LockAsync(db, actor, ct)))
                throw new DomainException("football_protocol_closed");
            if (request.IncidentId is Guid incidentId && confirmed is not null)
                return await SaveIncidentProposalAsync(match, request, incidentId, confirmed.Id, actor, ct);
            if (!await CanProposeAsync(match, ct, request.IncidentId))
                throw new DomainException("football_protocol_closed");
            return await SaveProposalAsync(matchId, request, actor, ct);
        }, ct);
    }

    private async Task<Guid> SaveProposalAsync(Guid matchId, FootballProtocolRequest request, Guid actor, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var proposal = NewProtocolProposal(matchId, request, actor, now);
        var prior = await db.Set<FootballProtocol>().SingleOrDefaultAsync(x => x.MatchId == matchId && x.SupersededAt == null, ct);
        if (prior is not null)
        {
            if (prior.IncidentId == proposal.IncidentId && prior.HomeScore == proposal.HomeScore &&
                prior.AwayScore == proposal.AwayScore && prior.SourceUrl == proposal.SourceUrl &&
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

    private static FootballProtocol NewProtocolProposal(Guid matchId, FootballProtocolRequest request, Guid actor, DateTimeOffset now)
    {
        if (FootballEvidenceRedaction.Text(request.SourceUrl) != request.SourceUrl)
            throw new DomainException("invalid_football_protocol");
        return FootballProtocol.Propose(matchId, request.HomeScore, request.AwayScore, request.SourceUrl, actor, now, request.IncidentId);
    }

    public async Task ConfirmAsync(Guid matchId, Guid proposalId, Guid actor, CancellationToken ct)
    {
        var revision = await db.Set<FootballProtocolRevision>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.MatchId == matchId && r.Id == proposalId, ct);
        if (revision is not null)
        {
            await ConfirmIncidentProtocolAsync(revision, actor, ct);
            return;
        }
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
            if (!await CanProposeAsync(match, ct, protocol.IncidentId)) throw new DomainException("football_protocol_closed");

            var score = new ProtocolCorrectionScore(protocol.Id, protocol.HomeScore, protocol.AwayScore, protocol.SourceUrl,
                protocol.ProposedBy, protocol.ProposedAt, IncidentId: protocol.IncidentId);
            var confirmedAt = await ApplyProtocolCorrectionAsync(match, group, links, score, actor, ct);
            protocol.Confirm(actor, confirmedAt);
            match.RecordOfficialScore(protocol, confirmedAt);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }
}
