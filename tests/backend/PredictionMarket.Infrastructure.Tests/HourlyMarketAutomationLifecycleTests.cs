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
        var dueToOpen = CreateScheduledMarket("open", new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
        var expired = CreateScheduledMarket("expired", new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        var notDue = CreateScheduledMarket("not-due", new DateTimeOffset(2026, 8, 11, 14, 0, 0, TimeSpan.Zero));
        var retryLater = CreateScheduledMarket("retry-later", new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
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
    public async Task Open_hourly_market_stops_betting_after_70_percent_and_closes_at_observation_end()
    {
        await using var db = CreateDb();
        var stillOpen = CreateScheduledMarket("still-open", new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
        stillOpen.Market.Open(new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
        stillOpen.Job.MarkTrading(new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
        var dueToClose = CreateScheduledMarket("due-close", new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        dueToClose.Market.Open(new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        dueToClose.Job.MarkTrading(new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        db.AddRange(stillOpen.Market, stillOpen.Job, dueToClose.Market, dueToClose.Job);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var now = new DateTimeOffset(2026, 8, 11, 12, 41, 0, TimeSpan.Zero);
        var service = new EfHourlyMarketAutomationService(
            db, new RejectingOrderCommands(), new RejectingReferencePriceProvider(),
            new ConfigurationBuilder().Build(), new FixedTimeProvider(now),
            NullLogger<EfHourlyMarketAutomationService>.Instance);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var beforeCutoff = await service.AdvanceLifecycleAsync(settings, CancellationToken.None);
        Assert.Equal(new EfHourlyMarketAutomationService.LifecyclePassResult(0, 1, 0, 0, 0), beforeCutoff);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == stillOpen.Market.Id)).Status);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == dueToClose.Market.Id)).Status);

        var afterCutoff = new EfHourlyMarketAutomationService(
            db, new RejectingOrderCommands(), new RejectingReferencePriceProvider(),
            new ConfigurationBuilder().Build(), new FixedTimeProvider(now.AddMinutes(2)),
            NullLogger<EfHourlyMarketAutomationService>.Instance);
        var bettingClosed = await afterCutoff.AdvanceLifecycleAsync(settings, CancellationToken.None);
        Assert.Equal(0, bettingClosed.Closed);
        var observing = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == stillOpen.Market.Id);
        Assert.Equal(MarketStatus.Open, observing.Status);
        Assert.Equal(observing.TradingClosesAt, observing.TradingEndedAt);

        var atObservationEnd = new EfHourlyMarketAutomationService(
            db, new RejectingOrderCommands(), new RejectingReferencePriceProvider(),
            new ConfigurationBuilder().Build(), new FixedTimeProvider(new DateTimeOffset(2026, 8, 11, 13, 0, 0, TimeSpan.Zero)),
            NullLogger<EfHourlyMarketAutomationService>.Instance);
        var closed = await atObservationEnd.AdvanceLifecycleAsync(settings, CancellationToken.None);
        Assert.Equal(1, closed.Closed);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == stillOpen.Market.Id)).Status);
    }

    [Fact]
    public async Task Hourly_close_expires_open_order_and_releases_its_reserve()
    {
        await using var db = CreateDb();
        var hourly = CreateScheduledMarket("order-expiry", new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        var openedAt = new DateTimeOffset(2026, 8, 11, 11, 10, 0, TimeSpan.Zero);
        hourly.Market.Open(openedAt);
        hourly.Job.MarkTrading(openedAt);
        var outcome = hourly.Market.Outcomes.OrderBy(x => x.SortOrder).First();
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-2));
        const long startingAtoms = 20_000;
        wallet.Credit(startingAtoms, Now.AddHours(-2));
        wallet.Reserve(8_000, openedAt.AddMinutes(10));
        var order = Order.Create(wallet.Id, hourly.Market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1, openedAt.AddMinutes(10));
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

    [Fact]
    public async Task Betting_cutoff_expires_open_order_without_closing_the_market()
    {
        await using var db = CreateDb();
        var hourly = CreateScheduledMarket("order-expiry-live", new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
        var openedAt = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
        hourly.Market.Open(openedAt);
        hourly.Job.MarkTrading(openedAt);
        var outcome = hourly.Market.Outcomes.OrderBy(x => x.SortOrder).First();
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-2));
        const long startingAtoms = 20_000;
        wallet.Credit(startingAtoms, Now.AddHours(-2));
        wallet.Reserve(8_000, openedAt.AddMinutes(10));
        var order = Order.Create(wallet.Id, hourly.Market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1, openedAt.AddMinutes(10));
        db.AddRange(hourly.Market, hourly.Job, wallet, order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var cutoff = new DateTimeOffset(2026, 8, 11, 12, 42, 0, TimeSpan.Zero);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(cutoff),
            new ConfigurationBuilder().Build());
        var service = new EfHourlyMarketAutomationService(
            db, commands, new RejectingReferencePriceProvider(), new ConfigurationBuilder().Build(),
            new FixedTimeProvider(cutoff), NullLogger<EfHourlyMarketAutomationService>.Instance);

        var result = await service.AdvanceLifecycleAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(0, result.Closed);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        var releasedWallet = await db.WalletAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(startingAtoms, releasedWallet.AvailableAtoms);
        Assert.Equal(0, releasedWallet.ReservedAtoms);
    }

    [Fact]
    public async Task Disabled_families_still_close_a_due_open_market()
    {
        await using var db = CreateDb();
        var dueToClose = CreateScheduledMarket("disabled-close", new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        dueToClose.Market.Open(new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        dueToClose.Job.MarkTrading(new DateTimeOffset(2026, 8, 11, 11, 0, 0, TimeSpan.Zero));
        db.AddRange(dueToClose.Market, dueToClose.Job);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HourlyAutomation:Enabled"] = "false",
                ["ForexAutomation:Enabled"] = "false"
            })
            .Build();
        var service = new EfHourlyMarketAutomationService(
            db, new RejectingOrderCommands(), new RejectingReferencePriceProvider(), configuration,
            new FixedTimeProvider(Now), NullLogger<EfHourlyMarketAutomationService>.Instance);

        var result = await service.RunMaintenanceCycleAsync();

        Assert.False(result.Enabled);
        Assert.True(result.LockAcquired);
        Assert.Equal(1, result.MarketsClosed);
        Assert.Equal(0, result.ResolutionsCreated);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(HourlyMarketJobStatus.AwaitingCandle,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync()).Status);
    }

    private static (Market Market, HourlyMarketJob Job) CreateScheduledMarket(string suffix, DateTimeOffset observationStart)
    {
        var eventId = Guid.NewGuid();
        var observationEnd = observationStart.AddHours(1);
        var tradingClosesAt = HourlyWindowPlanner.TradingClosesAt(observationStart, observationEnd);
        var market = Market.Create(eventId, $"btc-usdt-{suffix}", $"BTC/USDT {suffix}", "Immutable rules",
            MarketTemplate.PriceDirection, observationStart, observationEnd, Now.AddHours(-2), tradingClosesAt);
        market.ConfigureBinance("BTC-USDT", "1h", observationEnd, 118_500m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Schedule(Now.AddHours(-2));
        var job = HourlyMarketJob.Create(
            HourlyWindowPlanner.AutomationKey("BTC-USDT", observationStart),
            eventId,
            market.Id,
            "BTC-USDT",
            observationStart,
            observationEnd,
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

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Period-start prices are not expected in a lifecycle test.");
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
