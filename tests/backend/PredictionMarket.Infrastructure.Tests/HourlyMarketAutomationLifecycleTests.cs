using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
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

public sealed class HourlyMarketAutomationLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 11, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reloaded_scheduled_markets_open_or_close_at_their_utc_boundaries()
    {
        await using var db = CreateDb();
        var dueToOpen = CreateScheduledMarket("open", Now.AddMinutes(30));
        var expired = CreateScheduledMarket("expired", Now.AddMinutes(-30));
        var notDue = CreateScheduledMarket("not-due", Now.AddMinutes(90));
        var retryLater = CreateScheduledMarket("retry-later", Now.AddMinutes(30));
        retryLater.Job.RecordOperationalError("retry later", Now.AddMinutes(1), Now.AddMinutes(-1));
        db.AddRange(
            dueToOpen.Market,
            dueToOpen.Job,
            expired.Market,
            expired.Job,
            notDue.Market,
            notDue.Job,
            retryLater.Market,
            retryLater.Job);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var service = new EfHourlyMarketAutomationService(
            db,
            new RejectingOrderCommands(),
            new RejectingReferencePriceProvider(),
            new ConfigurationBuilder().Build(),
            new FixedTimeProvider(Now),
            NullLogger<EfHourlyMarketAutomationService>.Instance);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 1, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var result = await service.AdvanceLifecycleAsync(settings, CancellationToken.None);

        Assert.Equal(new EfHourlyMarketAutomationService.LifecyclePassResult(1, 1, 0, 0, 0), result);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == dueToOpen.Market.Id)).Status);
        Assert.Equal(HourlyMarketJobStatus.Trading, (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == dueToOpen.Job.Id)).Status);
        var closedMarket = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == expired.Market.Id);
        Assert.Equal(MarketStatus.Closed, closedMarket.Status);
        Assert.Equal(closedMarket.ClosesAt, closedMarket.TradingEndedAt);
        Assert.Equal(HourlyMarketJobStatus.AwaitingCandle, (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == expired.Job.Id)).Status);
        Assert.Equal(MarketStatus.Scheduled, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == notDue.Market.Id)).Status);
        Assert.Equal(MarketStatus.Scheduled, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == retryLater.Market.Id)).Status);
    }

    [Fact]
    public async Task Hourly_close_expires_open_order_and_releases_its_reserve()
    {
        await using var db = CreateDb();
        var hourly = CreateScheduledMarket("order-expiry", Now.AddMinutes(-30));
        hourly.Market.Open(Now.AddMinutes(-31));
        hourly.Job.MarkTrading(Now.AddMinutes(-31));
        var outcome = hourly.Market.Outcomes.OrderBy(x => x.SortOrder).First();
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-2));
        const long startingAtoms = 20_000;
        wallet.Credit(startingAtoms, Now.AddHours(-2));
        wallet.Reserve(8_000, Now.AddMinutes(-20));
        var order = Order.Create(wallet.Id, hourly.Market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1, Now.AddMinutes(-20));
        db.AddRange(hourly.Market, hourly.Job, wallet, order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(Now),
            new ConfigurationBuilder().Build());
        var service = new EfHourlyMarketAutomationService(
            db, commands, new RejectingReferencePriceProvider(), new ConfigurationBuilder().Build(),
            new FixedTimeProvider(Now), NullLogger<EfHourlyMarketAutomationService>.Instance);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 1, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var result = await service.AdvanceLifecycleAsync(settings, CancellationToken.None);

        Assert.Equal(new EfHourlyMarketAutomationService.LifecyclePassResult(0, 1, 0, 0, 0), result);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        var releasedWallet = await db.WalletAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(startingAtoms, releasedWallet.AvailableAtoms);
        Assert.Equal(0, releasedWallet.ReservedAtoms);
    }

    private static (Market Market, HourlyMarketJob Job) CreateScheduledMarket(string suffix, DateTimeOffset observationStart)
    {
        var eventId = Guid.NewGuid();
        var market = Market.Create(eventId, $"btc-usdt-{suffix}", $"BTC/USDT {suffix}", "Immutable rules",
            MarketTemplate.PriceDirection, observationStart.AddHours(-1), observationStart, Now.AddHours(-2));
        market.ConfigureBinance("BTC-USDT", "1h", observationStart.AddHours(1));
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Schedule(Now.AddHours(-2));
        var job = HourlyMarketJob.Create(
            HourlyWindowPlanner.AutomationKey("BTC-USDT", observationStart),
            eventId,
            market.Id,
            "BTC-USDT",
            observationStart,
            observationStart.AddHours(1),
            Now.AddHours(-2));
        return (market, job);
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"hourly-market-lifecycle-{Guid.NewGuid():N}")
            .Options);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RejectingReferencePriceProvider : IReferencePriceProvider
    {
        public string Name => "binance";
        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Reference prices are not expected in a lifecycle test.");
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order placement is not expected in a lifecycle test.");

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order cancellation is not expected in a lifecycle test.");

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order expiration is not expected in a lifecycle test.");
    }
}
