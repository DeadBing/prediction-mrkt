using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Application.Trading;

public sealed record CompleteSetExecution(Order MakerOrder, Order TakerOrder, Fill MakerFill, Fill TakerFill)
{
    public long Quantity => MakerFill.Quantity;
}

public sealed record MatchingResult(
    IReadOnlyList<Fill> TradeFills,
    IReadOnlyList<CompleteSetExecution> CompleteSetExecutions,
    bool SelfTradePrevented)
{
    public IReadOnlyList<Fill> Fills => TradeFills
        .Concat(CompleteSetExecutions.SelectMany(x => new[] { x.MakerFill, x.TakerFill }))
        .OrderBy(x => x.ExecutionIndex)
        .ToArray();
}

public sealed class OrderMatchingEngine
{
    public MatchingResult Match(Order taker, IEnumerable<Order> restingOrders, DateTimeOffset now,
        Func<Order, int, long, long>? executionLimit = null)
    {
        ArgumentNullException.ThrowIfNull(taker);
        ArgumentNullException.ThrowIfNull(restingOrders);
        if (!taker.IsOpen) throw new DomainException("Taker order is not open.");

        var candidates = taker.Side == OrderSide.Buy
            ? restingOrders.OrderBy(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence).ThenBy(x => x.Id)
            : restingOrders.OrderByDescending(x => x.LimitPriceAtoms).ThenBy(x => x.BookSequence).ThenBy(x => x.Id);

        var fills = new List<Fill>();
        var selfTradePrevented = false;

        foreach (var maker in candidates)
        {
            if (!taker.IsOpen || !taker.Crosses(maker)) continue;
            if (maker.AccountId == taker.AccountId)
            {
                taker.PreventSelfTrade(now);
                selfTradePrevented = true;
                break;
            }

            var quantity = Math.Min(taker.RemainingQuantity, maker.RemainingQuantity);
            if (executionLimit is not null) quantity = Math.Clamp(executionLimit(maker, maker.LimitPriceAtoms, quantity), 0, quantity);
            if (quantity == 0) continue;
            var fill = Fill.Create(maker, taker, quantity, now, fills.Count);
            maker.ApplyFill(quantity, now);
            taker.ApplyFill(quantity, now);
            fills.Add(fill);
        }

        if (taker.IsOpen && taker.TimeInForce == OrderTimeInForce.ImmediateOrCancel)
        {
            taker.Cancel(now);
        }

        return new MatchingResult(fills, [], selfTradePrevented);
    }

    public MatchingResult MatchBinaryBuy(
        Order taker,
        IEnumerable<Order> directSells,
        IEnumerable<Order> complementaryBuys,
        DateTimeOffset now,
        Func<Order, int, long, long>? executionLimit = null)
    {
        ArgumentNullException.ThrowIfNull(taker);
        ArgumentNullException.ThrowIfNull(directSells);
        ArgumentNullException.ThrowIfNull(complementaryBuys);
        if (!taker.IsOpen || taker.Side != OrderSide.Buy) throw new DomainException("A binary complete-set taker must be an open buy order.");

        var candidates = directSells
            .Where(maker => taker.Crosses(maker))
            .Select(maker => new BuyCandidate(maker, maker.LimitPriceAtoms, false))
            .Concat(complementaryBuys
                .Where(maker => IsCompatibleCompleteSet(taker, maker))
                .Select(maker => new BuyCandidate(maker, MarketConstants.PayoutAtoms - maker.LimitPriceAtoms, true)))
            .OrderBy(candidate => candidate.TakerPriceAtoms)
            .ThenBy(candidate => candidate.Maker.BookSequence)
            .ThenBy(candidate => candidate.Maker.Id)
            .ToArray();

        var tradeFills = new List<Fill>();
        var completeSets = new List<CompleteSetExecution>();
        var selfTradePrevented = false;
        var executionIndex = 0;

        foreach (var candidate in candidates)
        {
            var maker = candidate.Maker;
            if (!taker.IsOpen) break;
            if (candidate.IsCompleteSet ? !IsCompatibleCompleteSet(taker, maker) : !taker.Crosses(maker)) continue;
            if (maker.AccountId == taker.AccountId)
            {
                taker.PreventSelfTrade(now);
                selfTradePrevented = true;
                break;
            }

            var quantity = Math.Min(taker.RemainingQuantity, maker.RemainingQuantity);
            if (executionLimit is not null) quantity = Math.Clamp(executionLimit(maker, candidate.TakerPriceAtoms, quantity), 0, quantity);
            if (quantity == 0) continue;
            if (candidate.IsCompleteSet)
            {
                var executionGroupId = Guid.NewGuid();
                var makerFill = Fill.CreateCompleteSet(maker, taker, maker, maker.LimitPriceAtoms, quantity, now, executionIndex++, executionGroupId);
                var takerFill = Fill.CreateCompleteSet(maker, taker, taker, candidate.TakerPriceAtoms, quantity, now, executionIndex++, executionGroupId);
                maker.ApplyFill(quantity, now);
                taker.ApplyFill(quantity, now);
                completeSets.Add(new CompleteSetExecution(maker, taker, makerFill, takerFill));
            }
            else
            {
                var fill = Fill.Create(maker, taker, quantity, now, executionIndex++);
                maker.ApplyFill(quantity, now);
                taker.ApplyFill(quantity, now);
                tradeFills.Add(fill);
            }
        }

        if (taker.IsOpen && taker.TimeInForce == OrderTimeInForce.ImmediateOrCancel) taker.Cancel(now);
        return new MatchingResult(tradeFills, completeSets, selfTradePrevented);
    }

    private static bool IsCompatibleCompleteSet(Order taker, Order maker) =>
        maker.IsOpen && maker.Side == OrderSide.Buy && maker.MarketId == taker.MarketId && maker.OutcomeId != taker.OutcomeId &&
        (long)maker.LimitPriceAtoms + taker.LimitPriceAtoms >= MarketConstants.PayoutAtoms;

    private sealed record BuyCandidate(Order Maker, int TakerPriceAtoms, bool IsCompleteSet);
}
