using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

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
    }
}
