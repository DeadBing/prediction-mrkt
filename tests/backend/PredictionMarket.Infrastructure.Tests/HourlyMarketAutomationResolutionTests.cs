using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class HourlyMarketAutomationResolutionTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Start.AddHours(1).AddMinutes(3);

    [Fact]
    public async Task Resolves_against_the_captured_strike_not_the_candle_open()
    {
        await using var db = CreateDb();
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Start);
        var hourly = CreateClosedMarket(118_500m);
        db.AddRange(admin, hourly.Market, hourly.Job);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        var candle = new ReferenceCandleData("binance", "BTC-USDT", Start, Start.AddHours(1),
            118_000m, 120_000m, Open: 119_200m, Close: 118_600m, 12m,
            "https://primary.binance.test/kline", "https://verification.binance.test/kline");

        var outcome = await service.PersistResolutionAsync(hourly.Job.Id, admin.Id, candle, settings, Now, CancellationToken.None);

        Assert.Equal(EfHourlyMarketAutomationService.PersistResolutionOutcome.Created, outcome);
        var resolution = await db.MarketResolutions.Include(x => x.Payouts).SingleAsync();
        var up = hourly.Market.Outcomes.Single(x => x.Slug == "up");
        Assert.Equal(up.Id, resolution.WinningOutcomeId);
        Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Single(x => x.OutcomeId == up.Id).PayoutAtoms);
        Assert.Contains("118500", resolution.EvidenceJson, StringComparison.Ordinal);
        Assert.Contains("\"Decision\":\"Up\"", resolution.EvidenceJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(118_500, 118_500, "down")]
    [InlineData(118_500, 118_499.99, "down")]
    [InlineData(118_500, 118_500.01, "up")]
    public async Task Equal_final_price_is_not_up(decimal strike, decimal finalPrice, string winnerSlug)
    {
        await using var db = CreateDb();
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Start);
        var hourly = CreateClosedMarket(strike);
        db.AddRange(admin, hourly.Market, hourly.Job);
        await db.SaveChangesAsync();
        var candle = new ReferenceCandleData("binance", "BTC-USDT", Start, Start.AddHours(1),
            Math.Min(strike, finalPrice) - 1, Math.Max(strike, finalPrice) + 1, strike, finalPrice, 10m,
            "https://primary.binance.test/kline", "https://verification.binance.test/kline");

        await CreateService(db).PersistResolutionAsync(hourly.Job.Id, admin.Id, candle,
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            Now, CancellationToken.None);

        var resolution = await db.MarketResolutions.AsNoTracking().SingleAsync();
        var winner = hourly.Market.Outcomes.Single(x => x.Slug == winnerSlug);
        Assert.Equal(winner.Id, resolution.WinningOutcomeId);
    }

    [Fact]
    public async Task Closed_market_remains_retryable_before_its_published_resolution_boundary()
    {
        await using var db = CreateDb();
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Start);
        var hourly = CreateClosedMarket(100m);
        db.AddRange(admin, hourly.Market, hourly.Job);
        await db.SaveChangesAsync();
        var earlyClock = new FixedTimeProvider(Start.AddHours(1).AddTicks(-1));
        var candle = new ReferenceCandleData("binance", "BTC-USDT", Start, Start.AddHours(1), 90m, 110m,
            100m, 110m, 1m, "https://primary.test", "https://verification.test");
        var result = await CreateService(db, earlyClock).PersistResolutionAsync(hourly.Job.Id, admin.Id, candle,
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)), Now, default);
        Assert.Equal(EfHourlyMarketAutomationService.PersistResolutionOutcome.Retry, result);
        Assert.Empty(await db.MarketResolutions.ToListAsync());
    }

    [Fact]
    public async Task Missing_provider_data_schedules_the_retry_from_the_time_the_request_returns()
    {
        await using var db = CreateDb();
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Start);
        var hourly = CreateClosedMarket(100m);
        db.AddRange(admin, hourly.Market, hourly.Job);
        await db.SaveChangesAsync();
        var clock = new MutableClock(Now);
        var service = new EfHourlyMarketAutomationService(db, new RejectingOrderCommands(), new SlowUnavailableProvider(clock),
            new ConfigurationBuilder().Build(), clock, NullLogger<EfHourlyMarketAutomationService>.Instance);
        var timings = AutomationMaintenanceSettings.Uniform(new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0,
            TimeSpan.Zero, TimeSpan.FromMinutes(1)));
        Assert.Equal(1, (await service.ResolveDueMarketsAsync(timings, default)).Retried);
        var job = await db.HourlyMarketJobs.AsNoTracking().SingleAsync();
        Assert.Equal(Now.AddMinutes(5), job.LastAttemptAt);
        Assert.Equal(Now.AddMinutes(6), job.NextAttemptAt);
        Assert.Equal(0, (await service.ResolveDueMarketsAsync(timings, default)).Retried);
    }

    private sealed class SlowUnavailableProvider(MutableClock clock) : IReferencePriceProvider
    {
        public string Name => "binance";
        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            return Task.FromResult(ReferencePriceFetchResult.Retryable("Temporarily unavailable."));
        }
        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static (Market Market, HourlyMarketJob Job) CreateClosedMarket(decimal strike)
    {
        var eventId = Guid.NewGuid();
        var observationEnd = Start.AddHours(1);
        var market = Market.Create(eventId, "btc-usdt-resolve", "BTC/USDT resolve", "Rules",
            MarketTemplate.PriceDirection, Start, observationEnd, Start, HourlyWindowPlanner.TradingClosesAt(Start, observationEnd));
        market.ConfigureBinance("BTC-USDT", "1h", observationEnd, strike);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(Start);
        market.BeginClosing(observationEnd);
        market.CompleteClosing(observationEnd);
        var job = HourlyMarketJob.Create(HourlyWindowPlanner.AutomationKey("BTC-USDT", Start), eventId, market.Id,
            "BTC-USDT", Start, observationEnd, Start);
        job.MarkTrading(Start);
        job.MarkAwaitingCandle(observationEnd);
        return (market, job);
    }

    [Fact]
    public async Task A_slow_resolution_keeps_the_full_challenge_window_and_replay_keeps_its_confirmation()
    {
        await using var db = CreateDb();
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", Start);
        var hourly = CreateClosedMarket(118_500m);
        db.AddRange(admin, hourly.Market, hourly.Job);
        await db.SaveChangesAsync();
        var confirmedAt = Now.AddMinutes(6);
        var service = CreateService(db, new FixedTimeProvider(confirmedAt));
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        var candle = new ReferenceCandleData("binance", "BTC-USDT", Start, Start.AddHours(1),
            118_000m, 120_000m, 119_200m, 118_600m, 12m,
            "https://primary.binance.test/kline", "https://verification.binance.test/kline");

        await service.PersistResolutionAsync(hourly.Job.Id, admin.Id, candle, settings, Now, CancellationToken.None);

        var resolution = await db.MarketResolutions.SingleAsync();
        Assert.Equal(confirmedAt, resolution.ConfirmedAt);
        Assert.False(resolution.IsSettlementEligibleAt(confirmedAt));
        Assert.False(resolution.IsSettlementEligibleAt(confirmedAt.AddMinutes(5).AddTicks(-1)));
        Assert.True(resolution.IsSettlementEligibleAt(confirmedAt.AddMinutes(5)));
        Assert.True(resolution.IsSettlementEligibleAt(confirmedAt.AddMinutes(5).AddTicks(1)));

        var replay = await CreateService(db, new FixedTimeProvider(confirmedAt.AddHours(1)))
            .PersistResolutionAsync(hourly.Job.Id, admin.Id, candle, settings, Now, CancellationToken.None);
        Assert.Equal(EfHourlyMarketAutomationService.PersistResolutionOutcome.AlreadyDone, replay);
        Assert.Equal(confirmedAt, (await db.MarketResolutions.SingleAsync()).ConfirmedAt);
    }

    private static EfHourlyMarketAutomationService CreateService(PredictionMarketDbContext db, TimeProvider? clock = null) =>
        new(db, new RejectingOrderCommands(), new NamedReferencePriceProvider("binance"),
            new ConfigurationBuilder().Build(), clock ?? new FixedTimeProvider(Now),
            NullLogger<EfHourlyMarketAutomationService>.Instance);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"hourly-market-resolution-{Guid.NewGuid():N}")
            .Options);

    private sealed class NamedReferencePriceProvider(string name) : IReferencePriceProvider
    {
        public string Name => name;
        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Hourly fetch is not used by PersistResolutionAsync.");
        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Period-start fetch is not used by PersistResolutionAsync.");
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not expected in a resolution test.");
        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not expected in a resolution test.");
        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not expected in a resolution test.");
    }
}
