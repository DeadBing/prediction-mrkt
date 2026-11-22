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
    public void Locked_market_close_expires_while_user_cancel_stays_cancelled()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var expired = Order.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 10, Guid.NewGuid(), 1, now);
        var cancelled = Order.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 10, Guid.NewGuid(), 2, now);

        Assert.Equal(10, EfOrderCommandService.ExpireLockedOrder(expired, now.AddSeconds(1)));
        Assert.Equal(10, EfOrderCommandService.CancelLockedOrder(cancelled, now.AddSeconds(1)));
        Assert.Equal(OrderStatus.Expired, expired.Status);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public void PostgreSql_cancel_and_block_guards_are_row_locked()
    {
        Assert.Contains("pg_advisory_xact_lock", MarketTransactionLock.AdvisorySql, StringComparison.Ordinal);
        Assert.EndsWith("FOR UPDATE", EfOrderCommandService.CloseOrderLockSql, StringComparison.Ordinal);
        Assert.Contains("ANY (@user_ids)", EfOrderCommandService.TradingUsersLockSql, StringComparison.Ordinal);
        Assert.EndsWith("ORDER BY \"Id\" FOR SHARE", EfOrderCommandService.TradingUsersLockSql, StringComparison.Ordinal);
    }
}
