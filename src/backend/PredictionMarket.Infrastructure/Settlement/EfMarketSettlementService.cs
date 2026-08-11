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

        var initialResolution = await db.MarketResolutions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken)
            ?? throw new DomainException("Market resolution was not found.");
        initialResolution.EnsureSettlementEligibleAt(clock.GetUtcNow());

        var openOrders = await db.Orders.AsNoTracking()
            .Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => new { x.Id, x.AccountId }).ToListAsync(cancellationToken);
        foreach (var order in openOrders) await orderCommands.CancelAsync(order.AccountId, order.Id, cancellationToken);
        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var market = await db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {marketId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled)
        {
            await transaction.CommitAsync(cancellationToken);
            return new SettlementExecutionResult(marketId, market.Status, true, 0, 0);
        }
        if (market.Status is not (MarketStatus.Resolving or MarketStatus.Settling)) throw new DomainException("Market is not ready for settlement.");
        if (await db.Orders.AnyAsync(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            throw new DomainException("Open orders remain after cancellation.");

        var resolution = await db.MarketResolutions.Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken)
            ?? throw new DomainException("Market resolution was not found.");
        resolution.EnsureSettlementEligibleAt(clock.GetUtcNow());
        var payoutVector = resolution.Payouts.ToDictionary(x => x.OutcomeId, x => x.PayoutAtoms);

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
            position.Settle(payout);
            db.PositionMovements.Add(PositionMovement.Create(position.OutcomeId, position.AccountId, null,
                resolution.Method == ResolutionMethod.Void ? PositionMovementType.Void : PositionMovementType.Settlement,
                quantity, $"settlement:{marketId}", now));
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

        if (resolution.Method == ResolutionMethod.Void) market.MarkCancelledAfterVoid(now); else market.MarkSettled(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.settled", market.Id, RealtimePayloadJson.Serialize(new
        { MarketId = market.Id, Status = market.Status.ToString(), ResolutionId = resolution.Id, PaidAtoms = plan.TotalPayoutAtoms, PositionsBurned = plan.PositionsToBurn }), now));
        foreach (var payout in plan.AccountPayouts)
            if (wallets[payout.Key].OwnerUserId is Guid userId)
                db.OutboxMessages.Add(OutboxMessage.CreateUser("user.market-settled", userId,
                    RealtimePayloadJson.Serialize(new { MarketId = market.Id, Status = market.Status.ToString(), PayoutAtoms = payout.Value }), now));
        await db.SaveChangesAsync(cancellationToken);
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
        // This SQL-translatable predicate mirrors MarketResolution.GetSettlementEligibleAt. Requiring both timestamps
        // to be old enough also protects legacy/corrupt rows whose confirmation predates their proposal.
        return (from market in db.Markets.AsNoTracking()
                join resolution in db.MarketResolutions.AsNoTracking() on market.Id equals resolution.MarketId
                where (market.Status == MarketStatus.Resolving || market.Status == MarketStatus.Settling) &&
                      resolution.Status == ResolutionStatus.Confirmed &&
                      resolution.ProposedAt <= challengeCutoff &&
                      (!resolution.ConfirmedAt.HasValue || resolution.ConfirmedAt.Value <= challengeCutoff)
                orderby market.UpdatedAt
                select market.Id)
            .Take(maxMarkets)
            .ToListAsync(cancellationToken);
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
        if (await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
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
}
