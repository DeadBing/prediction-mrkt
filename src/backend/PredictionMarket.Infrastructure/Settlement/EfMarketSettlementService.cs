using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Settlement;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Settlement;

internal sealed class EfMarketSettlementService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    TimeProvider clock,
    ILogger<EfMarketSettlementService> logger) : IMarketSettlementService
{
    public async Task<SettlementExecutionResult> SettleAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        var initial = await db.Markets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (initial.Status is MarketStatus.Settled or MarketStatus.Cancelled)
            return new SettlementExecutionResult(marketId, initial.Status, true, 0, 0);
        if (initial.Status is not (MarketStatus.Resolving or MarketStatus.Settling))
            throw new DomainException("Market is not ready for settlement.");

        var eligibilityCheckedAt = clock.GetUtcNow();
        EnsureExpectedResolutionTimeReached(initial, eligibilityCheckedAt);

        var initialResolution = await LoadActiveResolutionAsync(marketId, false, cancellationToken);
        var initialScopeMarketIds = await GroupedMarketTransactionLock.LoadScopeMarketIdsAsync(
            db, marketId, cancellationToken);
        await EnsureResolutionWorkflowAllowsSettlementAsync(
            initialScopeMarketIds, initialResolution, eligibilityCheckedAt, cancellationToken);

        var openOrders = await db.Orders.AsNoTracking()
            .Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => new { x.Id, x.AccountId }).ToListAsync(cancellationToken);
        foreach (var order in openOrders) await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);
        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
        var lockScope = await GroupedMarketTransactionLock.AcquireAndLoadAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var market = lockScope.TargetMarket;
        if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled)
        {
            await transaction.CommitAsync(cancellationToken);
            return new SettlementExecutionResult(marketId, market.Status, true, 0, 0);
        }
        if (market.Status is not (MarketStatus.Resolving or MarketStatus.Settling)) throw new DomainException("Market is not ready for settlement.");
        var hasMarketMakerCapital = await db.MarketMakerCapitals.AsNoTracking().AnyAsync(x => x.MarketId == marketId, cancellationToken);
        if (hasMarketMakerCapital) await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        var lockedEligibilityCheckedAt = clock.GetUtcNow();
        EnsureExpectedResolutionTimeReached(market, lockedEligibilityCheckedAt);
        if (await db.Orders.AnyAsync(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            throw new DomainException("Open orders remain after cancellation.");

        var resolution = await LoadActiveResolutionAsync(marketId, true, cancellationToken);
        await EnsureResolutionWorkflowAllowsSettlementAsync(
            lockScope.MarketIds, resolution, lockedEligibilityCheckedAt, cancellationToken);
        var payoutVector = resolution.Payouts;

        var collateral = await db.MarketCollaterals.FromSqlInterpolated(
            $"SELECT * FROM market_collateral WHERE \"MarketId\" = {marketId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("Market collateral record was not found.");
        var outcomeIds = payoutVector.Keys.Order().ToArray();
        var positions = await LockPositionsAsync(outcomeIds, cancellationToken);
        if (positions.Any(x => x.ReservedQuantity != 0)) throw new DomainException("Reserved outcome tokens remain after order cancellation.");

        var walletIds = positions.Select(x => x.AccountId).Append(collateral.AccountId).Distinct().Order().ToArray();
        var wallets = await LockWalletsAsync(walletIds, cancellationToken);
        if (!wallets.TryGetValue(collateral.AccountId, out var collateralWallet)) throw new DomainException("Collateral wallet was not found.");
        if (collateralWallet.ReservedAtoms != 0 || collateralWallet.AvailableAtoms != collateral.LockedAtoms)
            throw new DomainException("Collateral wallet projection does not reconcile with locked collateral.");

        var plan = SettlementCalculator.Build(collateral.OutstandingSets, collateral.LockedAtoms, payoutVector,
            positions.Select(x => new SettlementHolding(x.AccountId, x.OutcomeId, x.Quantity)));
        if (await db.LedgerJournals.AnyAsync(x => x.IdempotencyKey == $"settlement:{marketId}", cancellationToken))
            throw new DomainException("Settlement journal exists for a non-terminal market.");

        if (market.Status == MarketStatus.Resolving) market.BeginSettlement(clock.GetUtcNow());
        var now = clock.GetUtcNow();
        foreach (var position in positions.Where(x => x.Quantity > 0))
        {
            var payout = checked(position.Quantity * payoutVector[position.OutcomeId]);
            var quantity = position.Quantity;
            var settledPosition = position.Settle(payout);
            db.PositionMovements.Add(PositionMovement.Create(position.OutcomeId, position.AccountId, null,
                resolution.Method == ResolutionMethod.Void ? PositionMovementType.Void : PositionMovementType.Settlement,
                quantity, $"settlement:{marketId}", now, settledPosition.RealizedPnlAtoms));
        }

        foreach (var payout in plan.AccountPayouts.Where(x => x.Value > 0)) wallets[payout.Key].Credit(payout.Value, now);
        if (plan.TotalPayoutAtoms > 0)
        {
            collateralWallet.Debit(plan.TotalPayoutAtoms, now);
            var journal = LedgerJournal.Create(LedgerJournalType.Settlement, $"market:{marketId}", $"settlement:{marketId}", now)
                .Add(collateralWallet.Id, LedgerBucket.Collateral, -plan.TotalPayoutAtoms);
            foreach (var payout in plan.AccountPayouts.Where(x => x.Value > 0).OrderBy(x => x.Key)) journal.Add(payout.Key, LedgerBucket.Available, payout.Value);
            journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
        }
        if (collateral.ReleaseForSettlement() != plan.TotalPayoutAtoms) throw new DomainException("Released collateral differs from holder payouts.");

        resolution.Correction?.MarkApplied(now);
        if (resolution.Method == ResolutionMethod.Void) market.MarkCancelledAfterVoid(now); else market.MarkSettled(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.settled", market.Id, RealtimePayloadJson.Serialize(new
        {
            MarketId = market.Id,
            Status = market.Status.ToString(),
            ResolutionId = resolution.ActiveRevisionId,
            BaselineResolutionId = resolution.Baseline.Id,
            ResolutionRevision = resolution.RevisionNumber,
            PaidAtoms = plan.TotalPayoutAtoms,
            PositionsBurned = plan.PositionsToBurn
        }), now));
        foreach (var payout in plan.AccountPayouts)
            if (wallets[payout.Key].OwnerUserId is Guid userId)
                db.OutboxMessages.Add(OutboxMessage.CreateUser("user.market-settled", userId,
                    RealtimePayloadJson.Serialize(new { MarketId = market.Id, Status = market.Status.ToString(), PayoutAtoms = payout.Value }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (hasMarketMakerCapital) await MarketMakingControlReadModel.EnforceAutomaticStopsAsync(db, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SettlementExecutionResult(market.Id, market.Status, false, plan.TotalPayoutAtoms, plan.PositionsToBurn);
    }

    public async Task<SettlementBatchResult> ProcessPendingAsync(int maxMarkets, CancellationToken cancellationToken = default)
    {
        maxMarkets = Math.Clamp(maxMarkets, 1, 100);
        var ids = await LoadEligibleMarketIdsAsync(db, clock.GetUtcNow(), maxMarkets, cancellationToken);
        var processed = 0; var alreadyTerminal = 0; var failed = 0;
        foreach (var id in ids)
        {
            try
            {
                var result = await SettleAsync(id, cancellationToken);
                if (result.AlreadyTerminal) alreadyTerminal++; else processed++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; logger.LogError(exception, "Settlement failed for market {MarketId}", id);
            }
            finally { db.ChangeTracker.Clear(); }
        }
        return new SettlementBatchResult(processed, alreadyTerminal, failed);
    }

    internal static Task<List<Guid>> LoadEligibleMarketIdsAsync(PredictionMarketDbContext db, DateTimeOffset now, int maxMarkets,
        CancellationToken cancellationToken)
    {
        maxMarkets = Math.Clamp(maxMarkets, 1, 100);
        var challengeCutoff = now.Subtract(MarketResolution.SettlementChallengeWindow);
        return (from market in db.Markets.AsNoTracking()
                join resolution in db.MarketResolutions.AsNoTracking() on market.Id equals resolution.MarketId
                let latestCorrectionAt = db.Set<ResolutionCorrection>().AsNoTracking()
                    .Where(x => x.MarketId == market.Id && x.Status == ResolutionCorrectionStatus.Confirmed)
                    .Max(x => (DateTimeOffset?)x.ConfirmedAt)
                where (market.Status == MarketStatus.Resolving || market.Status == MarketStatus.Settling) &&
                      resolution.Status == ResolutionStatus.Confirmed &&
                      (!market.ExpectedResolutionAt.HasValue || market.ExpectedResolutionAt.Value <= now) &&
                      !db.Set<MarketDispute>().AsNoTracking().Any(dispute =>
                          (dispute.Status == MarketDisputeStatus.PendingReview ||
                           dispute.Status == MarketDisputeStatus.Accepted) &&
                          (dispute.MarketId == market.Id ||
                           db.EconomicReleaseMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.EconomicReleaseMarkets.AsNoTracking().Any(disputeLink =>
                                   disputeLink.ReleaseId == targetLink.ReleaseId &&
                                   disputeLink.MarketId == dispute.MarketId)) ||
                           db.FootballMatchMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.FootballMatchMarkets.AsNoTracking().Any(disputeLink =>
                                   disputeLink.MatchId == targetLink.MatchId &&
                                   disputeLink.MarketId == dispute.MarketId)))) &&
                      !db.Set<ResolutionIncident>().AsNoTracking().Any(incident =>
                          incident.Status == ResolutionIncidentStatus.Open &&
                          (incident.MarketId == market.Id ||
                           db.EconomicReleaseMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.EconomicReleaseMarkets.AsNoTracking().Any(incidentLink =>
                                   incidentLink.ReleaseId == targetLink.ReleaseId &&
                                   incidentLink.MarketId == incident.MarketId)) ||
                           db.FootballMatchMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.FootballMatchMarkets.AsNoTracking().Any(incidentLink =>
                                   incidentLink.MatchId == targetLink.MatchId &&
                                   incidentLink.MarketId == incident.MarketId)))) &&
                      !db.Set<ResolutionCorrection>().AsNoTracking().Any(correction =>
                          correction.Status == ResolutionCorrectionStatus.Proposed &&
                          (correction.MarketId == market.Id ||
                           db.EconomicReleaseMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.EconomicReleaseMarkets.AsNoTracking().Any(correctionLink =>
                                   correctionLink.ReleaseId == targetLink.ReleaseId &&
                                   correctionLink.MarketId == correction.MarketId)) ||
                           db.FootballMatchMarkets.AsNoTracking().Any(targetLink =>
                               targetLink.MarketId == market.Id &&
                               db.FootballMatchMarkets.AsNoTracking().Any(correctionLink =>
                                   correctionLink.MatchId == targetLink.MatchId &&
                                   correctionLink.MarketId == correction.MarketId)))) &&
                      (latestCorrectionAt.HasValue
                          ? latestCorrectionAt.Value <= challengeCutoff
                          : resolution.ProposedAt <= challengeCutoff &&
                            (!resolution.ConfirmedAt.HasValue || resolution.ConfirmedAt.Value <= challengeCutoff))
                orderby market.UpdatedAt
                select market.Id)
            .Take(maxMarkets)
            .ToListAsync(cancellationToken);
    }

    private static void EnsureExpectedResolutionTimeReached(Market market, DateTimeOffset now)
    {
        if (market.ExpectedResolutionAt is { } expectedResolutionAt && now < expectedResolutionAt)
            throw new DomainException("Market expected resolution time has not been reached.");
    }

    public async Task<SettlementReconciliationResult> ReconcileAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var market = await db.Markets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var collateral = await db.MarketCollaterals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (collateral is null) return new SettlementReconciliationResult(marketId, false, 0, 0, 0, ["Collateral record is missing."]);
        var expected = checked(collateral.OutstandingSets * MarketConstants.PayoutAtoms);
        if (collateral.LockedAtoms != expected) errors.Add("Locked collateral differs from outstanding complete sets.");
        var collateralWallet = await db.WalletAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == collateral.AccountId, cancellationToken);
        if (collateralWallet is null || collateralWallet.AvailableAtoms != collateral.LockedAtoms || collateralWallet.ReservedAtoms != 0)
            errors.Add("Collateral wallet projection is inconsistent.");
        var outcomeIds = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == marketId).Select(x => x.Id).ToListAsync(cancellationToken);
        var supplies = await db.Positions.AsNoTracking().Where(x => outcomeIds.Contains(x.OutcomeId)).GroupBy(x => x.OutcomeId)
            .Select(x => new { OutcomeId = x.Key, Quantity = x.Sum(p => p.Quantity), Reserved = x.Sum(p => p.ReservedQuantity) }).ToListAsync(cancellationToken);
        foreach (var outcomeId in outcomeIds)
        {
            var supply = supplies.SingleOrDefault(x => x.OutcomeId == outcomeId);
            if ((supply?.Quantity ?? 0) != collateral.OutstandingSets) errors.Add($"Outcome {outcomeId} supply differs from outstanding sets.");
            if ((supply?.Reserved ?? 0) != 0 && market.Status is MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)
                errors.Add($"Outcome {outcomeId} retains settlement-blocking holds.");
        }
        if (market.Status is not (MarketStatus.Open or MarketStatus.Suspended) &&
            await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == marketId &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            errors.Add("Open orders remain in a non-tradeable market.");
        if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled && (collateral.OutstandingSets != 0 || collateral.LockedAtoms != 0))
            errors.Add("Terminal market still has collateral or outstanding sets.");
        return new SettlementReconciliationResult(marketId, errors.Count == 0, collateral.OutstandingSets, collateral.LockedAtoms, expected, errors);
    }

    private async Task<List<Position>> LockPositionsAsync(Guid[] outcomeIds, CancellationToken cancellationToken)
    {
        var parameter = new NpgsqlParameter<Guid[]>("outcome_ids", outcomeIds);
        return await db.Positions.FromSqlRaw(
            "SELECT * FROM positions WHERE \"OutcomeId\" = ANY (@outcome_ids) AND \"Quantity\" > 0 ORDER BY \"AccountId\", \"OutcomeId\" FOR UPDATE", parameter)
            .ToListAsync(cancellationToken);
    }

    private async Task<Dictionary<Guid, WalletAccount>> LockWalletsAsync(Guid[] accountIds, CancellationToken cancellationToken)
    {
        var parameter = new NpgsqlParameter<Guid[]>("account_ids", accountIds);
        var rows = await db.WalletAccounts.FromSqlRaw(
            "SELECT * FROM wallet_accounts WHERE \"Id\" = ANY (@account_ids) ORDER BY \"Id\" FOR UPDATE", parameter).ToListAsync(cancellationToken);
        return rows.ToDictionary(x => x.Id);
    }

    private async Task<ActiveSettlementResolution> LoadActiveResolutionAsync(
        Guid marketId,
        bool tracked,
        CancellationToken cancellationToken)
    {
        var baselineQuery = db.MarketResolutions.Include(x => x.Payouts).Where(x => x.MarketId == marketId);
        var baseline = await (tracked ? baselineQuery : baselineQuery.AsNoTracking())
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("Market resolution was not found.");
        if (baseline.Status != ResolutionStatus.Confirmed)
            throw new DomainException("Market resolution is not confirmed.");

        var correctionQuery = db.Set<ResolutionCorrection>().Include(x => x.Payouts)
            .Where(x => x.MarketId == marketId && x.Status == ResolutionCorrectionStatus.Confirmed)
            .OrderByDescending(x => x.RevisionNumber);
        var correction = await (tracked ? correctionQuery : correctionQuery.AsNoTracking())
            .FirstOrDefaultAsync(cancellationToken);
        return correction is null
            ? new ActiveSettlementResolution(
                baseline,
                null,
                baseline.Id,
                1,
                baseline.Method,
                baseline.GetSettlementEligibleAt(),
                baseline.Payouts.ToDictionary(x => x.OutcomeId, x => x.PayoutAtoms))
            : new ActiveSettlementResolution(
                baseline,
                correction,
                correction.Id,
                correction.RevisionNumber,
                correction.Method,
                correction.GetSettlementEligibleAt(),
                correction.Payouts.ToDictionary(x => x.OutcomeId, x => x.PayoutAtoms));
    }

    private async Task EnsureResolutionWorkflowAllowsSettlementAsync(
        IReadOnlyCollection<Guid> settlementScopeMarketIds,
        ActiveSettlementResolution resolution,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (now < resolution.SettlementEligibleAt)
            throw new DomainException("Resolution challenge window is still open.");
        if (await db.Set<MarketDispute>().AsNoTracking().AnyAsync(x => settlementScopeMarketIds.Contains(x.MarketId) &&
                (x.Status == MarketDisputeStatus.PendingReview || x.Status == MarketDisputeStatus.Accepted), cancellationToken))
            throw new DomainException("Settlement is blocked by an unresolved dispute.");
        if (await db.Set<ResolutionIncident>().AsNoTracking().AnyAsync(x => settlementScopeMarketIds.Contains(x.MarketId) &&
                x.Status == ResolutionIncidentStatus.Open, cancellationToken))
            throw new DomainException("Settlement is blocked by an open resolution incident.");
        if (await db.Set<ResolutionCorrection>().AsNoTracking().AnyAsync(x => settlementScopeMarketIds.Contains(x.MarketId) &&
                x.Status == ResolutionCorrectionStatus.Proposed, cancellationToken))
            throw new DomainException("Settlement is blocked by a proposed resolution correction.");
    }

    private sealed record ActiveSettlementResolution(
        MarketResolution Baseline,
        ResolutionCorrection? Correction,
        Guid ActiveRevisionId,
        int RevisionNumber,
        ResolutionMethod Method,
        DateTimeOffset SettlementEligibleAt,
        IReadOnlyDictionary<Guid, int> Payouts);
}
