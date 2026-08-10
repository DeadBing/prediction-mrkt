using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Application.Trading;

public sealed record MatchingResult(IReadOnlyList<Fill> Fills, bool SelfTradePrevented)
{
    public long FilledQuantity => Fills.Sum(x => x.Quantity);
    public long GrossAtoms => Fills.Sum(x => x.GrossAtoms);
}

public sealed class OrderMatchingEngine
{
    public MatchingResult Match(Order taker, IEnumerable<Order> restingOrders, DateTimeOffset now)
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
                taker.Cancel(now);
                selfTradePrevented = true;
                break;
            }

            var quantity = Math.Min(taker.RemainingQuantity, maker.RemainingQuantity);
            var fill = Fill.Create(maker, taker, quantity, now);
            maker.ApplyFill(quantity, now);
            taker.ApplyFill(quantity, now);
            fills.Add(fill);
        }

        if (taker.IsOpen && taker.TimeInForce == OrderTimeInForce.ImmediateOrCancel)
        {
            taker.Cancel(now);
        }

        return new MatchingResult(fills, selfTradePrevented);
    }
}
