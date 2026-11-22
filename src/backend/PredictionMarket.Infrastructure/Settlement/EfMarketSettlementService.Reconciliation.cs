using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Settlement;

internal sealed partial class EfMarketSettlementService
{
    public async Task<SettlementReconciliationResult> ReconcileAsync(
        Guid marketId, CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken) : null;
        var result = (await ReconcileBatchAsync([marketId], cancellationToken)).Single();
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<IReadOnlyList<SettlementReconciliationResult>> ReconcileBatchAsync(
        IReadOnlyCollection<Guid> marketIds, CancellationToken cancellationToken = default)
    {
        var ids = marketIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        // No cross-transaction cache: platform reconciliation reads all six projections inside
        // its original transaction while retaining the exclusive safety gate.
        var markets = await db.Markets.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Status }).ToDictionaryAsync(x => x.Id, cancellationToken);
        if (markets.Count != ids.Length) throw new DomainException("Market was not found.");
        var collaterals = await db.MarketCollaterals.AsNoTracking().Where(x => ids.Contains(x.MarketId))
            .ToDictionaryAsync(x => x.MarketId, cancellationToken);
        var accountIds = collaterals.Values.Select(x => x.AccountId).Distinct().ToArray();
        var wallets = await db.WalletAccounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var collateralMarketIds = collaterals.Keys.ToArray();
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => collateralMarketIds.Contains(x.MarketId))
            .Select(x => new { x.Id, x.MarketId }).ToListAsync(cancellationToken);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var supplies = await db.Positions.AsNoTracking().Where(x => outcomeIds.Contains(x.OutcomeId))
            .GroupBy(x => x.OutcomeId)
            .Select(x => new { OutcomeId = x.Key, Quantity = x.Sum(p => p.Quantity), Reserved = x.Sum(p => p.ReservedQuantity) })
            .ToDictionaryAsync(x => x.OutcomeId, cancellationToken);
        var activeOrderMarkets = (await db.Orders.AsNoTracking()
            .Where(x => collateralMarketIds.Contains(x.MarketId) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => x.MarketId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var outcomesByMarket = outcomes.ToLookup(x => x.MarketId, x => x.Id);
        var results = new List<SettlementReconciliationResult>(ids.Length);
        foreach (var marketId in ids)
        {
            var market = markets[marketId];
            if (!collaterals.TryGetValue(marketId, out var collateral))
            {
                results.Add(new(marketId, false, 0, 0, 0, ["Collateral record is missing."]));
                continue;
            }
            var errors = new List<string>();
            var expected = checked(collateral.OutstandingSets * MarketConstants.PayoutAtoms);
            if (collateral.LockedAtoms != expected) errors.Add("Locked collateral differs from outstanding complete sets.");
            if (!wallets.TryGetValue(collateral.AccountId, out var wallet) ||
                wallet.AvailableAtoms != collateral.LockedAtoms || wallet.ReservedAtoms != 0)
                errors.Add("Collateral wallet projection is inconsistent.");
            foreach (var outcomeId in outcomesByMarket[marketId])
            {
                supplies.TryGetValue(outcomeId, out var supply);
                if ((supply?.Quantity ?? 0) != collateral.OutstandingSets)
                    errors.Add($"Outcome {outcomeId} supply differs from outstanding sets.");
                if ((supply?.Reserved ?? 0) != 0 && market.Status is MarketStatus.Closed or MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)
                    errors.Add($"Outcome {outcomeId} retains settlement-blocking holds.");
            }
            if (market.Status is not (MarketStatus.Open or MarketStatus.Suspended) && activeOrderMarkets.Contains(marketId))
                errors.Add("Open orders remain in a non-tradeable market.");
            if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled && (collateral.OutstandingSets != 0 || collateral.LockedAtoms != 0))
                errors.Add("Terminal market still has collateral or outstanding sets.");
            results.Add(new(marketId, errors.Count == 0, collateral.OutstandingSets, collateral.LockedAtoms, expected, errors));
        }
        return results;
    }
}
