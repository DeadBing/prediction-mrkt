using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TradingConcurrencyGuardTests
{
    [Theory]
    [InlineData(OrderSide.Buy)]
    [InlineData(OrderSide.Sell)]
    public void Locked_cancellation_uses_current_remaining_once(OrderSide side)
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var order = Order.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), side,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 10, Guid.NewGuid(), 1, now);
        order.ApplyFill(4, now.AddSeconds(1));

        var first = EfOrderCommandService.CancelLockedOrder(order, now.AddSeconds(2));
        var retry = EfOrderCommandService.CancelLockedOrder(order, now.AddSeconds(3));

        Assert.Equal(6, first);
        Assert.Null(retry);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(4, order.FilledQuantity);
    }

    [Fact]
    public void PostgreSql_cancel_and_block_guards_are_row_locked()
    {
        Assert.Contains("pg_advisory_xact_lock", EfOrderCommandService.MarketAdvisoryLockSql, StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", EfOrderCommandService.CancelOrderLockSql, StringComparison.Ordinal);
        Assert.Contains("ANY (@user_ids)", EfOrderCommandService.TradingUsersLockSql, StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", EfOrderCommandService.TradingUsersLockSql, StringComparison.Ordinal);
    }
}
