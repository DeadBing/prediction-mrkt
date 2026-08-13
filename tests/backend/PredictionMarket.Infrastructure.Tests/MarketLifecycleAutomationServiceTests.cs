using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketLifecycleAutomationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 11, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Opens_due_scheduled_manual_market_once_and_excludes_hourly_owned_market()
    {
        await using var db = CreateDb();
        var manual = CreateScheduledMarket("manual-open", Now.AddMinutes(-1), Now.AddHours(1));
        var hourlyOwned = CreateScheduledMarket("hourly-owned", Now.AddMinutes(-1), Now.AddHours(1));
        var job = HourlyMarketJob.Create("hourly:BTC-USDT:20260811T130000Z", hourlyOwned.EventId, hourlyOwned.Id,
            "BTC-USDT", new DateTimeOffset(2026, 8, 11, 13, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 11, 14, 0, 0, TimeSpan.Zero), Now.AddHours(-1));
        db.AddRange(manual, hourlyOwned, job);
        await db.SaveChangesAsync();
        var service = CreateService(db, new RejectingOrderCommands());

        var first = await service.RunCycleAsync(10);
        var second = await service.RunCycleAsync(10);

        Assert.Equal(new MarketLifecycleCycleResult(1, 1, 0, 0, 0), first);
        Assert.Equal(new MarketLifecycleCycleResult(0, 0, 0, 0, 0), second);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == manual.Id)).Status);
        Assert.Equal(MarketStatus.Scheduled, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == hourlyOwned.Id)).Status);
        var lifecycleEvent = await db.OutboxMessages.AsNoTracking().SingleAsync();
        using var payload = JsonDocument.Parse(lifecycleEvent.PayloadJson);
        Assert.True(payload.RootElement.TryGetProperty("marketId", out _));
        Assert.Equal("Open", payload.RootElement.GetProperty("status").GetString());
        Assert.Equal("open", payload.RootElement.GetProperty("action").GetString());
        Assert.False(payload.RootElement.TryGetProperty("MarketId", out _));
    }

    [Fact]
    public async Task Closing_due_market_expires_order_releases_reserve_and_only_then_closes()
    {
        await using var db = CreateDb();
        var market = CreateOpenExpiredMarket("release-on-close", Now.AddMinutes(-1));
        var outcome = market.Outcomes.OrderBy(x => x.SortOrder).First();
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-2));
        const long startingAtoms = 20_000;
        const int priceAtoms = 4_000;
        const long quantity = 2;
        wallet.Credit(startingAtoms, Now.AddHours(-2));
        wallet.Reserve(MarketConstants.Notional(priceAtoms, quantity), Now.AddMinutes(-30));
        var order = Order.Create(wallet.Id, market.Id, outcome.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, priceAtoms, quantity, Guid.NewGuid(), 1, Now.AddMinutes(-30));
        db.AddRange(market, wallet, order);
        await db.SaveChangesAsync();
        var clock = new FixedTimeProvider(Now);
        var orderCommands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock,
            new ConfigurationBuilder().Build());
        var service = new EfMarketLifecycleAutomationService(db, orderCommands, clock,
            new ConfigurationBuilder().Build(), NullLogger<EfMarketLifecycleAutomationService>.Instance);

        var result = await service.RunCycleAsync(10);

        Assert.Equal(new MarketLifecycleCycleResult(1, 0, 1, 1, 0), result);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        var releasedWallet = await db.WalletAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(startingAtoms, releasedWallet.AvailableAtoms);
        Assert.Equal(0, releasedWallet.ReservedAtoms);
        Assert.Contains(await db.LedgerJournals.AsNoTracking().ToListAsync(), journal => journal.Type == LedgerJournalType.OrderRelease);
        Assert.Contains(await db.OutboxMessages.AsNoTracking().ToListAsync(), message => message.Type == "user.order-expired");
        var closeEvent = await db.OutboxMessages.AsNoTracking()
            .SingleAsync(message => message.Type == "market.lifecycle-changed");
        using var payload = JsonDocument.Parse(closeEvent.PayloadJson);
        Assert.Equal("Closed", payload.RootElement.GetProperty("status").GetString());
        Assert.Equal("close", payload.RootElement.GetProperty("action").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("expiredOrders").GetInt32());
    }

    [Fact]
    public async Task Failure_in_one_market_is_isolated_and_leaves_it_retryable_in_closing()
    {
        await using var db = CreateDb();
        var failing = CreateOpenExpiredMarket("failing-close", Now.AddMinutes(-2));
        var healthy = CreateOpenExpiredMarket("healthy-close", Now.AddMinutes(-1));
        var failingOrder = CreateUnbackedTestOrder(failing, 1);
        var healthyOrder = CreateUnbackedTestOrder(healthy, 2);
        db.AddRange(failing, healthy, failingOrder, healthyOrder);
        await db.SaveChangesAsync();
        var commands = new SelectiveOrderCommands(db, failingOrder.Id, Now);
        var service = CreateService(db, commands);

        var result = await service.RunCycleAsync(10);

        Assert.Equal(2, result.Scanned);
        Assert.Equal(1, result.MarketsClosed);
        Assert.Equal(1, result.OrdersCancelled);
        Assert.Equal(1, result.Failed);
        Assert.Equal(MarketStatus.Closing, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == failing.Id)).Status);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == healthy.Id)).Status);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == failingOrder.Id)).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == healthyOrder.Id)).Status);
    }

    [Fact]
    public async Task Cycle_honors_market_batch_bound()
    {
        await using var db = CreateDb();
        var first = CreateScheduledMarket("bounded-first", Now.AddMinutes(-2), Now.AddHours(1));
        var second = CreateScheduledMarket("bounded-second", Now.AddMinutes(-1), Now.AddHours(2));
        db.AddRange(first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db, new RejectingOrderCommands());

        var result = await service.RunCycleAsync(1);

        Assert.Equal(new MarketLifecycleCycleResult(1, 1, 0, 0, 0), result);
        Assert.Equal(1, await db.Markets.CountAsync(x => x.Status == MarketStatus.Open));
        Assert.Equal(1, await db.Markets.CountAsync(x => x.Status == MarketStatus.Scheduled));
    }

    private static PredictionMarketDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-lifecycle-{Guid.NewGuid():N}").Options;
        return new PredictionMarketDbContext(options);
    }

    private static EfMarketLifecycleAutomationService CreateService(
        PredictionMarketDbContext db,
        IOrderCommandService commands) =>
        new(db, commands, new FixedTimeProvider(Now), new ConfigurationBuilder().Build(), NullLogger<EfMarketLifecycleAutomationService>.Instance);

    private static Market CreateScheduledMarket(string slug, DateTimeOffset opensAt, DateTimeOffset closesAt)
    {
        var market = Market.Create(Guid.NewGuid(), slug, $"Market {slug}", "Immutable public rules",
            MarketTemplate.ManualBinary, opensAt, closesAt, opensAt.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Schedule(opensAt.AddHours(-1));
        return market;
    }

    private static Market CreateOpenExpiredMarket(string slug, DateTimeOffset closesAt)
    {
        var opensAt = closesAt.AddHours(-2);
        var market = Market.Create(Guid.NewGuid(), slug, $"Market {slug}", "Immutable public rules",
            MarketTemplate.ManualBinary, opensAt, closesAt, opensAt.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(opensAt.AddMinutes(1));
        return market;
    }

    private static Order CreateUnbackedTestOrder(Market market, long bookSequence) =>
        Order.Create(Guid.NewGuid(), market.Id, market.Outcomes.OrderBy(x => x.SortOrder).First().Id,
            OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1,
            Guid.NewGuid(), bookSequence, Now.AddMinutes(-10));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order placement is not expected in a lifecycle test.");

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order cancellation is not expected in this lifecycle test.");

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order expiration is not expected in this lifecycle test.");
    }

    private sealed class SelectiveOrderCommands(
        PredictionMarketDbContext db,
        Guid failingOrderId,
        DateTimeOffset now) : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CancelOrderResult?> CancelAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("User cancellation is not expected in this lifecycle test.");

        public async Task<CancelOrderResult?> ExpireAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default)
        {
            if (orderId == failingOrderId) throw new InvalidOperationException("Injected cancellation failure.");
            var order = await db.Orders.SingleOrDefaultAsync(x => x.Id == orderId && x.AccountId == accountId, cancellationToken);
            if (order is null) return null;
            var remaining = order.RemainingQuantity;
            order.Expire(now);
            await db.SaveChangesAsync(cancellationToken);
            return new CancelOrderResult(order.Id, order.Status, 0, order.Side == OrderSide.Sell ? remaining : 0);
        }
    }
}
