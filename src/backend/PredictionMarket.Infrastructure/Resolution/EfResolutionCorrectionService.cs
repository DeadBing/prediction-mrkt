using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Resolution;

public sealed class EfResolutionCorrectionService(
    PredictionMarketDbContext db,
    TimeProvider clock) : IResolutionCorrectionService
{
    public async Task<ResolutionCorrectionResult> ProposeAsync(
        ProposeResolutionCorrectionCommand command,
        CancellationToken cancellationToken = default)
    {
        RequireId(command.MarketId, "Market");
        RequireId(command.ProposedByUserId, "Proposing administrator");

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, command.MarketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, command.MarketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        await EnsureNotAGroupedAutomationVariantAsync(market.Id, cancellationToken);
        EnsureCorrectableStatus(market.Status);

        var baseline = await db.Set<MarketResolution>().Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.MarketId == market.Id && x.Status == ResolutionStatus.Confirmed,
                cancellationToken)
            ?? throw new DomainException("A confirmed baseline resolution is required.");
        var outcomes = await db.Set<Outcome>().Where(x => x.MarketId == market.Id)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        if (outcomes.Count < MarketConstants.MinOutcomes)
            throw new DomainException("Market outcomes were not found.");

        ResolutionIncident incident;
        if (command.IncidentId is { } incidentId)
        {
            RequireId(incidentId, "Resolution incident");
            incident = await LockIncidentAsync(incidentId, cancellationToken)
                ?? throw new DomainException("Resolution incident was not found.");
            if (incident.MarketId != market.Id || incident.BaselineResolutionId != baseline.Id ||
                incident.Status != ResolutionIncidentStatus.Open)
                throw new DomainException("Resolution incident is not open for this market baseline.");
        }
        else
        {
            incident = ResolutionIncident.OpenManually(
                market.Id, baseline.Id, command.ProposedByUserId, command.Reason, clock.GetUtcNow());
            db.Set<ResolutionIncident>().Add(incident);
        }

        var revisions = await db.Set<ResolutionCorrection>().Include(x => x.Payouts)
            .Where(x => x.MarketId == market.Id)
            .OrderByDescending(x => x.RevisionNumber)
            .ThenByDescending(x => x.ProposedAt)
            .ToListAsync(cancellationToken);
        if (revisions.Any(x => x.Status == ResolutionCorrectionStatus.Proposed))
            throw new DomainException("The market already has a proposed resolution correction.");

        var latestRevision = revisions.FirstOrDefault();
        var latestConfirmed = revisions.FirstOrDefault(x => x.Status == ResolutionCorrectionStatus.Confirmed);
        var activePayouts = latestConfirmed is null
            ? ToCompleteVector(baseline.Payouts.Select(x => (x.OutcomeId, x.PayoutAtoms)), outcomes)
            : ToCompleteVector(latestConfirmed.Payouts.Select(x => (x.OutcomeId, x.PayoutAtoms)), outcomes);
        var proposedPayouts = BuildPayoutVector(outcomes, command.WinningOutcomeId, command.Void);
        var kind = PayoutsEqual(activePayouts, proposedPayouts)
            ? ResolutionCorrectionKind.Reaffirmation
            : ResolutionCorrectionKind.Correction;
        var revisionNumber = latestRevision is null ? 2 : checked(latestRevision.RevisionNumber + 1);
        var now = clock.GetUtcNow();
        var correction = ResolutionCorrection.Propose(
            market.Id,
            baseline.Id,
            revisionNumber == 2 ? null : latestRevision!.Id,
            incident.Id,
            revisionNumber,
            kind,
            command.Void ? ResolutionMethod.Void : ResolutionMethod.Manual,
            command.Void ? null : command.WinningOutcomeId,
            command.ProposedByUserId,
            command.Reason,
            command.EvidenceJson,
            command.SourceUrl,
            now);
        foreach (var payout in proposedPayouts) correction.AddPayout(payout.Key, payout.Value);

        db.Set<ResolutionCorrection>().Add(correction);
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateMarket(
            "market.resolution-correction-proposed", market.Id, RealtimePayloadJson.Serialize(new
            {
                marketId = market.Id,
                correctionId = correction.Id,
                correction.RevisionNumber,
                correction.Kind,
                correction.Status
            }), now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateSystem(
            "admin.resolution-correction-proposed", RealtimePayloadJson.Serialize(new
            {
                marketId = market.Id,
                correctionId = correction.Id,
                incidentId = incident.Id,
                correction.RevisionNumber,
                correction.Kind,
                actorUserId = command.ProposedByUserId,
                correction.Reason
            }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToResult(correction);
    }

    public async Task<ResolutionCorrectionResult> ConfirmAsync(
        Guid correctionId,
        Guid confirmingAdminId,
        CancellationToken cancellationToken = default)
    {
        RequireId(correctionId, "Resolution correction");
        RequireId(confirmingAdminId, "Confirming administrator");
        var marketId = await db.Set<ResolutionCorrection>().AsNoTracking()
            .Where(x => x.Id == correctionId).Select(x => (Guid?)x.MarketId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("Resolution correction was not found.");
        await EnsureNotAGroupedAutomationVariantAsync(marketId, cancellationToken);

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        EnsureCorrectableStatus(market.Status);
        var correction = await LockCorrectionAsync(correctionId, cancellationToken)
            ?? throw new DomainException("Resolution correction was not found.");
        if (correction.MarketId != market.Id)
            throw new DomainException("Resolution correction belongs to a different market.");
        if (correction.Status == ResolutionCorrectionStatus.Confirmed)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ToResult(correction);
        }
        await ConfirmLockedRevisionsAsync([(market, correction)], confirmingAdminId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToResult(correction);
    }

    // The caller owns the safety gate and every market in the group. Discover every wallet before locking them
    // in one order, so two corrections touching the same customers cannot reverse wallet lock order.
    internal async Task<DateTimeOffset> ConfirmLockedRevisionsAsync(
        IReadOnlyList<(Market Market, ResolutionCorrection Correction)> revisions, Guid confirmingAdminId,
        CancellationToken cancellationToken)
    {
        var plans = new List<PreparedCorrection>(revisions.Count);
        foreach (var (market, correction) in revisions.OrderBy(r => r.Market.Id))
        {
            EnsureCorrectableStatus(market.Status);
            if (correction.MarketId != market.Id || correction.Status != ResolutionCorrectionStatus.Proposed)
                throw new DomainException("Only a proposed correction for this market can be confirmed.");
            plans.Add(await PrepareCorrectionAsync(market, correction, cancellationToken));
        }
        var walletIds = plans.SelectMany(p => p.WalletIds).Distinct().Order().ToArray();
        var wallets = await LockWalletsAsync(walletIds, cancellationToken);
        if (wallets.Count != walletIds.Length) throw new DomainException("A correction wallet was not found.");
        foreach (var payments in plans.Where(p => p.Treasury.HasValue).GroupBy(p => p.Treasury!.Value))
            if (wallets[payments.Key].AvailableAtoms < payments.SelectMany(p => p.Compensation).Sum(p => p.PaidAtoms))
                throw new DomainException("Treasury balance is insufficient for resolution compensation.");
        foreach (var bonds in plans.SelectMany(p => p.Disputes).Where(d => d.BondStatus == DisputeBondStatus.Reserved).GroupBy(d => d.AccountId))
            if (wallets[bonds.Key].ReservedAtoms < bonds.Sum(d => d.BondAtoms))
                throw new DomainException("A reserved dispute bond is inconsistent with its wallet.");

        // An incident references its confirming correction, and a correction references its incident. Insert
        // a new group's proposals only after it can pay in full, before attaching those reverse references.
        if (revisions.Any(r => db.Entry(r.Correction).State == EntityState.Added))
            await db.SaveChangesAsync(cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var plan in plans) ApplyCorrection(plan, confirmingAdminId, wallets, now);
        return now;
    }

    private sealed record PreparedCorrection(Market Market, ResolutionCorrection Correction, ResolutionIncident Incident,
        List<ResolutionIncident> Incidents, List<MarketDispute> Disputes, List<ResolutionCompensationPayment> Compensation,
        Guid? Treasury, Guid[] WalletIds);

    private async Task<PreparedCorrection> PrepareCorrectionAsync(Market market, ResolutionCorrection correction, CancellationToken cancellationToken)
    {
        var incidents = await LockOpenIncidentsAsync(
            market.Id, correction.BaselineResolutionId, cancellationToken);
        var newIncident = db.Set<ResolutionIncident>().Local.FirstOrDefault(i => i.Id == correction.IncidentId &&
            db.Entry(i).State == EntityState.Added);
        if (newIncident is not null) incidents.Add(newIncident);
        var incident = incidents.SingleOrDefault(x => x.Id == correction.IncidentId);
        if (incident is null)
            throw new DomainException("Resolution incident is not open for this correction.");
        var baseline = await db.Set<MarketResolution>().Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.Id == correction.BaselineResolutionId &&
                x.MarketId == market.Id && x.Status == ResolutionStatus.Confirmed, cancellationToken)
            ?? throw new DomainException("Confirmed baseline resolution was not found.");
        var outcomeIds = await db.Set<Outcome>().AsNoTracking().Where(x => x.MarketId == market.Id)
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(cancellationToken);
        var baselinePayouts = ToCompleteVector(
            baseline.Payouts.Select(x => (x.OutcomeId, x.PayoutAtoms)), outcomeIds);
        var correctedPayouts = ToCompleteVector(
            correction.Payouts.Select(x => (x.OutcomeId, x.PayoutAtoms)), outcomeIds);
        var disputes = await LockBlockingDisputesAsync(market.Id, cancellationToken);

        var terminal = market.Status is MarketStatus.Settled or MarketStatus.Cancelled;
        var originallyCreditedPayouts = baselinePayouts;
        if (terminal)
        {
            var appliedAtSettlement = await db.Set<ResolutionCorrection>().AsNoTracking()
                .Include(x => x.Payouts)
                .Where(x => x.MarketId == market.Id &&
                    x.Status == ResolutionCorrectionStatus.Confirmed &&
                    x.AppliedAt != null && x.CompensatedAt == null)
                .OrderByDescending(x => x.RevisionNumber)
                .FirstOrDefaultAsync(cancellationToken);
            if (appliedAtSettlement is not null)
                originallyCreditedPayouts = ToCompleteVector(
                    appliedAtSettlement.Payouts.Select(x => (x.OutcomeId, x.PayoutAtoms)), outcomeIds);
        }
        var compensation = terminal
            ? await BuildCompensationPlanAsync(correction, originallyCreditedPayouts, correctedPayouts, outcomeIds,
                cancellationToken)
            : [];
        var treasuryIds = compensation.Count == 0
            ? []
            : await db.Set<WalletAccount>().AsNoTracking()
                .Where(x => x.Kind == WalletAccountKind.Treasury)
                .OrderBy(x => x.Id).Select(x => x.Id).Take(2).ToArrayAsync(cancellationToken);
        if (compensation.Count > 0 && treasuryIds.Length != 1)
            throw new DomainException("Exactly one Treasury wallet is required for resolution compensation.");

        var walletIds = compensation.Select(x => x.AccountId)
            .Concat(disputes.Where(x => x.BondStatus == DisputeBondStatus.Reserved).Select(x => x.AccountId))
            .Concat(treasuryIds).Distinct().Order().ToArray();
        return new(market, correction, incident, incidents, disputes, compensation, treasuryIds.Length > 0 ? treasuryIds[0] : null, walletIds);
    }

    private void ApplyCorrection(PreparedCorrection plan, Guid confirmingAdminId, Dictionary<Guid, WalletAccount> wallets, DateTimeOffset now)
    {
        var (market, correction, incident, incidents, disputes, compensation, treasuryId, _) = plan;
        var treasury = treasuryId.HasValue ? wallets[treasuryId.Value] : null;
        var totalCompensation = compensation.Sum(p => p.PaidAtoms);
        var terminal = market.Status is MarketStatus.Settled or MarketStatus.Cancelled;
        correction.Confirm(confirmingAdminId, now);
        Guid? compensationJournalId = null;
        if (totalCompensation > 0)
        {
            treasury!.Debit(totalCompensation, now);
            var reference = $"resolution-correction:{correction.Id}:compensation";
            var journal = LedgerJournal.Create(
                LedgerJournalType.ResolutionCompensation, reference, reference, now)
                .Add(treasury.Id, LedgerBucket.Available, -totalCompensation);
            foreach (var payment in compensation.OrderBy(x => x.AccountId))
            {
                wallets[payment.AccountId].Credit(payment.PaidAtoms, now);
                journal.Add(payment.AccountId, LedgerBucket.Available, payment.PaidAtoms);
                db.Set<ResolutionCompensationPayment>().Add(payment);
            }
            journal.EnsureBalanced();
            db.Set<LedgerJournal>().Add(journal);
            compensationJournalId = journal.Id;
        }
        if (terminal)
        {
            correction.MarkApplied(now);
            correction.RecordCompensation(totalCompensation, compensationJournalId, now);
        }

        foreach (var openIncident in incidents)
            openIncident.Resolve(correction.Id, now);
        foreach (var dispute in disputes)
        {
            if (dispute.BondStatus == DisputeBondStatus.Reserved)
            {
                var wallet = wallets[dispute.AccountId];
                wallet.Release(dispute.BondAtoms, now);
                var reference = $"dispute:{dispute.Id}:bond-release:correction:{correction.Id}";
                var journal = LedgerJournal.Create(
                        LedgerJournalType.DisputeBondRelease, reference, reference, now)
                    .Add(wallet.Id, LedgerBucket.Reserved, -dispute.BondAtoms)
                    .Add(wallet.Id, LedgerBucket.Available, dispute.BondAtoms);
                journal.EnsureBalanced();
                db.Set<LedgerJournal>().Add(journal);
            }
            dispute.Resolve(correction.Id, now);
            db.Set<OutboxMessage>().Add(OutboxMessage.CreateUser(
                "user.dispute-resolved", dispute.SubmittedByUserId, RealtimePayloadJson.Serialize(new
                {
                    disputeId = dispute.Id,
                    marketId = market.Id,
                    correctionId = correction.Id,
                    dispute.Status,
                    dispute.BondStatus
                }), now));
        }

        db.Set<OutboxMessage>().Add(OutboxMessage.CreateMarket(
            "market.resolution-correction-confirmed", market.Id, RealtimePayloadJson.Serialize(new
            {
                marketId = market.Id,
                correctionId = correction.Id,
                correction.RevisionNumber,
                correction.Kind,
                compensationAtoms = totalCompensation
            }), now));
        foreach (var payment in compensation)
        {
            var userId = wallets[payment.AccountId].OwnerUserId!.Value;
            db.Set<OutboxMessage>().Add(OutboxMessage.CreateUser(
                "user.resolution-compensated", userId, RealtimePayloadJson.Serialize(new
                {
                    marketId = market.Id,
                    correctionId = correction.Id,
                    payment.PaidAtoms,
                    payment.TargetEntitlementAtoms,
                    payment.AlreadyCreditedAtoms
                }), now));
        }
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateSystem(
            "admin.resolution-correction-confirmed", RealtimePayloadJson.Serialize(new
            {
                marketId = market.Id,
                correctionId = correction.Id,
                incidentId = incident.Id,
                resolvedIncidentIds = incidents.Select(x => x.Id).ToArray(),
                actorUserId = confirmingAdminId,
                correction.RevisionNumber,
                correction.Kind,
                compensationAtoms = totalCompensation,
                resolvedDisputes = disputes.Count
            }), now));
    }

    public async Task<ResolutionCorrectionResult> RejectAsync(
        Guid correctionId,
        Guid rejectingAdminId,
        CancellationToken cancellationToken = default)
    {
        RequireId(correctionId, "Resolution correction");
        RequireId(rejectingAdminId, "Rejecting administrator");
        var marketId = await db.Set<ResolutionCorrection>().AsNoTracking()
            .Where(x => x.Id == correctionId).Select(x => (Guid?)x.MarketId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("Resolution correction was not found.");

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        _ = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var correction = await LockCorrectionAsync(correctionId, cancellationToken)
            ?? throw new DomainException("Resolution correction was not found.");
        _ = await LockIncidentAsync(correction.IncidentId, cancellationToken)
            ?? throw new DomainException("Resolution incident was not found.");
        if (correction.Status == ResolutionCorrectionStatus.Rejected)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return ToResult(correction);
        }

        var now = clock.GetUtcNow();
        correction.Reject(rejectingAdminId, now);
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateMarket(
            "market.resolution-correction-rejected", marketId, RealtimePayloadJson.Serialize(new
            {
                marketId,
                correctionId,
                correction.RevisionNumber,
                correction.Status
            }), now));
        db.Set<OutboxMessage>().Add(OutboxMessage.CreateSystem(
            "admin.resolution-correction-rejected", RealtimePayloadJson.Serialize(new
            {
                marketId,
                correctionId,
                actorUserId = rejectingAdminId,
                correction.RevisionNumber
            }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToResult(correction);
    }

    private async Task<List<ResolutionCompensationPayment>> BuildCompensationPlanAsync(
        ResolutionCorrection correction,
        IReadOnlyDictionary<Guid, int> baselinePayouts,
        IReadOnlyDictionary<Guid, int> correctedPayouts,
        Guid[] outcomeIds,
        CancellationToken cancellationToken)
    {
        var settlementReference = $"settlement:{correction.MarketId}";
        var holdings = await (
            from movement in db.Set<PositionMovement>().AsNoTracking()
            join wallet in db.Set<WalletAccount>().AsNoTracking()
                on movement.FromAccountId equals (Guid?)wallet.Id
            where outcomeIds.Contains(movement.OutcomeId) &&
                  (movement.Type == PositionMovementType.Settlement || movement.Type == PositionMovementType.Void) &&
                  movement.Reference == settlementReference &&
                  wallet.Kind == WalletAccountKind.User && wallet.OwnerUserId != null
            group movement by new { wallet.Id, movement.OutcomeId } into grouped
            select new Holding(grouped.Key.Id, grouped.Key.OutcomeId, grouped.Sum(x => x.Quantity)))
            .ToListAsync(cancellationToken);
        var priorPayments = await (
            from payment in db.Set<ResolutionCompensationPayment>().AsNoTracking()
            join revision in db.Set<ResolutionCorrection>().AsNoTracking()
                on payment.CorrectionId equals revision.Id
            where revision.MarketId == correction.MarketId &&
                  revision.RevisionNumber < correction.RevisionNumber &&
                  revision.Status == ResolutionCorrectionStatus.Confirmed &&
                  revision.CompensatedAt != null
            group payment by payment.AccountId into grouped
            select new { AccountId = grouped.Key, Atoms = grouped.Sum(x => x.PaidAtoms) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Atoms, cancellationToken);

        var payments = new List<ResolutionCompensationPayment>();
        foreach (var account in holdings.GroupBy(x => x.AccountId).OrderBy(x => x.Key))
        {
            var baseline = account.Aggregate(0L, (total, item) =>
                checked(total + checked(item.Quantity * baselinePayouts[item.OutcomeId])));
            var target = account.Aggregate(0L, (total, item) =>
                checked(total + checked(item.Quantity * correctedPayouts[item.OutcomeId])));
            var alreadyCredited = checked(baseline + priorPayments.GetValueOrDefault(account.Key));
            if (target > alreadyCredited)
                payments.Add(ResolutionCompensationPayment.Create(
                    correction.Id, account.Key, target, alreadyCredited, clock.GetUtcNow()));
        }
        return payments;
    }

    private async Task<ResolutionCorrection?> LockCorrectionAsync(
        Guid correctionId,
        CancellationToken cancellationToken)
    {
        ResolutionCorrection? correction;
        if (db.Database.IsNpgsql())
        {
            var rows = await db.Set<ResolutionCorrection>().FromSqlInterpolated(
                $"SELECT * FROM resolution_corrections WHERE \"Id\" = {correctionId} FOR UPDATE")
                .ToListAsync(cancellationToken);
            correction = rows.SingleOrDefault();
            if (correction is not null)
                await db.Entry(correction).Collection(x => x.Payouts).LoadAsync(cancellationToken);
        }
        else
        {
            correction = await db.Set<ResolutionCorrection>().Include(x => x.Payouts)
                .SingleOrDefaultAsync(x => x.Id == correctionId, cancellationToken);
        }
        return correction;
    }

    private async Task<ResolutionIncident?> LockIncidentAsync(
        Guid incidentId,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return await db.Set<ResolutionIncident>().SingleOrDefaultAsync(
                x => x.Id == incidentId, cancellationToken);
        var rows = await db.Set<ResolutionIncident>().FromSqlInterpolated(
            $"SELECT * FROM resolution_incidents WHERE \"Id\" = {incidentId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    private async Task<List<ResolutionIncident>> LockOpenIncidentsAsync(
        Guid marketId,
        Guid baselineResolutionId,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return await db.Set<ResolutionIncident>()
                .Where(x => x.MarketId == marketId &&
                    x.BaselineResolutionId == baselineResolutionId &&
                    x.Status == ResolutionIncidentStatus.Open)
                .OrderBy(x => x.Id)
                .ToListAsync(cancellationToken);
        return await db.Set<ResolutionIncident>().FromSqlInterpolated($"""
            SELECT * FROM resolution_incidents
            WHERE "MarketId" = {marketId}
              AND "BaselineResolutionId" = {baselineResolutionId}
              AND "Status" = 'Open'
            ORDER BY "Id" FOR UPDATE
            """).ToListAsync(cancellationToken);
    }

    private async Task<List<MarketDispute>> LockBlockingDisputesAsync(
        Guid marketId,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return await db.Set<MarketDispute>()
                .Where(x => x.MarketId == marketId &&
                    (x.Status == MarketDisputeStatus.PendingReview ||
                     x.Status == MarketDisputeStatus.Accepted))
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        return await db.Set<MarketDispute>().FromSqlInterpolated($"""
            SELECT * FROM market_disputes
            WHERE "MarketId" = {marketId} AND "Status" IN ('PendingReview', 'Accepted')
            ORDER BY "Id" FOR UPDATE
            """).ToListAsync(cancellationToken);
    }

    private async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(
        Guid[] walletIds,
        CancellationToken cancellationToken)
    {
        if (walletIds.Length == 0) return [];
        List<WalletAccount> wallets;
        if (db.Database.IsNpgsql())
        {
            var ids = new NpgsqlParameter<Guid[]>("ids", walletIds);
            wallets = await db.Set<WalletAccount>().FromSqlRaw(
                "SELECT * FROM wallet_accounts WHERE \"Id\" = ANY (@ids) ORDER BY \"Id\" FOR UPDATE", ids)
                .ToListAsync(cancellationToken);
        }
        else
        {
            wallets = await db.Set<WalletAccount>().Where(x => walletIds.Contains(x.Id))
                .OrderBy(x => x.Id).ToListAsync(cancellationToken);
        }
        return wallets.ToDictionary(x => x.Id);
    }

    private static SortedDictionary<Guid, int> BuildPayoutVector(
        IReadOnlyList<Outcome> outcomes,
        Guid? winningOutcomeId,
        bool @void)
    {
        if (!@void && (winningOutcomeId is null || outcomes.All(x => x.Id != winningOutcomeId)))
            throw new DomainException("Winning outcome does not belong to the market.");
        if (@void && winningOutcomeId is not null)
            throw new DomainException("A void correction cannot name a winning outcome.");

        var result = new SortedDictionary<Guid, int>();
        if (@void)
        {
            var each = MarketConstants.PayoutAtoms / outcomes.Count;
            var remainder = MarketConstants.PayoutAtoms % outcomes.Count;
            for (var index = 0; index < outcomes.Count; index++)
                result.Add(outcomes[index].Id, each + (index < remainder ? 1 : 0));
        }
        else
        {
            foreach (var outcome in outcomes)
                result.Add(outcome.Id, outcome.Id == winningOutcomeId ? MarketConstants.PayoutAtoms : 0);
        }
        return result;
    }

    private static SortedDictionary<Guid, int> ToCompleteVector(
        IEnumerable<(Guid OutcomeId, int PayoutAtoms)> payouts,
        IReadOnlyCollection<Outcome> outcomes) =>
        ToCompleteVector(payouts, outcomes.Select(x => x.Id).ToArray());

    private static SortedDictionary<Guid, int> ToCompleteVector(
        IEnumerable<(Guid OutcomeId, int PayoutAtoms)> payouts,
        IReadOnlyCollection<Guid> outcomeIds)
    {
        var expected = outcomeIds.ToHashSet();
        var result = new SortedDictionary<Guid, int>();
        foreach (var payout in payouts)
        {
            if (!expected.Contains(payout.OutcomeId) || !result.TryAdd(payout.OutcomeId, payout.PayoutAtoms))
                throw new DomainException("Resolution payout vector contains an invalid outcome.");
        }
        if (result.Count != expected.Count || result.Values.Sum() != MarketConstants.PayoutAtoms)
            throw new DomainException("Resolution payout vector is incomplete.");
        return result;
    }

    private static bool PayoutsEqual(
        IReadOnlyDictionary<Guid, int> left,
        IReadOnlyDictionary<Guid, int> right) =>
        left.Count == right.Count && left.All(x => right.GetValueOrDefault(x.Key, -1) == x.Value);

    private static void EnsureCorrectableStatus(MarketStatus status)
    {
        if (status is not (MarketStatus.Resolving or MarketStatus.Settling or
            MarketStatus.Settled or MarketStatus.Cancelled))
            throw new DomainException("Market is not in a correctable resolution state.");
    }

    /// <summary>
    /// An economic release and a football match both resolve three variant markets together so exactly one of them
    /// pays out. Correcting one variant on its own would leave the group inconsistent, with two payout vectors from
    /// the original decision and one from the correction.
    /// </summary>
    private async Task EnsureNotAGroupedAutomationVariantAsync(Guid marketId, CancellationToken cancellationToken)
    {
        if (await db.Set<EconomicReleaseMarket>().AsNoTracking()
                .AnyAsync(link => link.MarketId == marketId, cancellationToken))
            throw new DomainException(
                "An economic-release market is corrected only as a whole group of three variants.");
        if (await db.Set<FootballMatchMarket>().AsNoTracking()
                .AnyAsync(link => link.MarketId == marketId, cancellationToken))
            throw new DomainException(
                "A football-match market is corrected only as a whole group of three variants.");
    }

    private static void RequireId(Guid value, string label)
    {
        if (value == Guid.Empty) throw new DomainException($"{label} identifier is required.");
    }

    private static ResolutionCorrectionResult ToResult(ResolutionCorrection correction) => new(
        correction.Id,
        correction.MarketId,
        correction.RevisionNumber,
        correction.Kind,
        correction.Status,
        correction.WinningOutcomeId,
        correction.Payouts.OrderBy(x => x.OutcomeId)
            .Select(x => new ResolutionPayoutDto(x.OutcomeId, x.PayoutAtoms)).ToArray(),
        correction.ProposedAt,
        correction.ConfirmedAt,
        correction.CompensationAtoms,
        correction.CompensatedAt);

    private sealed record Holding(Guid AccountId, Guid OutcomeId, long Quantity);
}
