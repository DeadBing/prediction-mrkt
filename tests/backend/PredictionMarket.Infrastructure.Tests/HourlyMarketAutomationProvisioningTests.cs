using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class HourlyMarketAutomationProvisioningTests
{
    private static readonly DateTimeOffset HourStart = new(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WithinGrace = HourStart.AddMinutes(1);
    private static readonly DateTimeOffset AfterGrace = HourStart.AddMinutes(10);

    [Fact]
    public async Task Creates_only_the_current_window_with_kline_open_strike_and_observation_close()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        var prices = new FixedPeriodStartProvider(new Dictionary<string, decimal>
        {
            ["BTC-USDT"] = 118_500m,
            ["ETH-USDT"] = 3_500.25m
        });
        var service = CreateService(db, prices, WithinGrace);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT", "ETH-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var created = await service.EnsureCurrentMarketsAsync(settings, CancellationToken.None);
        var again = await service.EnsureCurrentMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(2, created);
        Assert.Equal(0, again);
        var markets = await db.Markets.AsNoTracking().OrderBy(x => x.SourceSymbol).ToListAsync();
        Assert.Equal(2, markets.Count);
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(HourStart, market.OpensAt);
            Assert.Equal(HourStart.AddHours(1), market.ClosesAt);
            Assert.Equal(HourStart.AddMinutes(42), market.TradingClosesAt);
            Assert.Equal(HourStart.AddHours(1), market.ExpectedResolutionAt);
            Assert.NotNull(market.StrikePrice);
        });
        var btc = Assert.Single(markets, market => market.SourceSymbol == "BTC-USDT");
        Assert.Equal(118_500m, btc.StrikePrice);
        Assert.Equal("Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?", btc.Title);
        Assert.Contains("70%", btc.Rules, StringComparison.Ordinal);
        Assert.Contains("ниже или равна", btc.Rules, StringComparison.Ordinal);
        Assert.Contains("открытия часовой свечи", btc.Rules, StringComparison.Ordinal);
        Assert.DoesNotContain(markets, market => market.OpensAt == HourStart.AddHours(1));
        var jobs = await db.HourlyMarketJobs.AsNoTracking().ToListAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job => Assert.StartsWith("hourly:live-v2:", job.AutomationKey, StringComparison.Ordinal));
        Assert.All(markets, market => Assert.EndsWith("-live-v2", market.Slug, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Does_not_create_after_the_creation_grace_or_without_a_period_start_open()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", AfterGrace));
        await db.SaveChangesAsync();
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var afterGrace = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }),
            AfterGrace);
        Assert.Equal(0, await afterGrace.EnsureCurrentMarketsAsync(settings, CancellationToken.None));
        Assert.Empty(await db.Markets.ToListAsync());

        var afterCutoff = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }),
            HourStart.AddMinutes(42));
        Assert.Equal(0, await afterCutoff.EnsureCurrentMarketsAsync(settings, CancellationToken.None));

        var missingPrice = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal>()), WithinGrace);
        Assert.Equal(0, await missingPrice.EnsureCurrentMarketsAsync(settings, CancellationToken.None));
        Assert.Empty(await db.Markets.ToListAsync());
    }

    [Fact]
    public async Task Does_not_persist_when_period_start_lookup_crosses_the_creation_deadline()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(HourStart.AddSeconds(179));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", clock.GetUtcNow()));
        await db.SaveChangesAsync();
        var prices = new AdvancingPeriodStartProvider(clock, HourStart.AddSeconds(181), 118_500m);
        var service = CreateService(db, prices, clock);
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var created = await service.EnsureCurrentMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(0, created);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
        Assert.Empty(await db.HourlyMarketJobs.AsNoTracking().ToListAsync());
        Assert.Empty(await db.Events.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Retires_unopened_forward_jobs_so_the_current_hour_can_use_the_new_schema()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        var leftover = CreateScheduledForwardMarket(HourStart.AddHours(2));
        db.AddRange(leftover.Market, leftover.Job);
        await db.SaveChangesAsync();
        var service = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }),
            WithinGrace);

        var retired = await service.RetireUnopenedForwardMarketsAsync(WithinGrace, CancellationToken.None);
        var created = await service.EnsureCurrentMarketsAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(1, retired);
        Assert.Equal(1, created);
        Assert.Equal(MarketStatus.Cancelled, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == leftover.Market.Id)).Status);
        Assert.Equal(HourlyMarketJobStatus.Completed,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == leftover.Job.Id)).Status);
        var current = Assert.Single(await db.Markets.AsNoTracking().Where(x => x.Status == MarketStatus.Open).ToListAsync());
        Assert.Equal(HourStart, current.OpensAt);
        Assert.Equal(HourStart.AddHours(1), current.ClosesAt);
        Assert.Equal(118_500m, current.StrikePrice);
        Assert.Equal(HourlyWindowPlanner.LiveMarketSlug("BTC-USDT", HourStart), current.Slug);
    }

    [Fact]
    public async Task Preserves_open_legacy_contract_and_creates_live_v2_with_distinct_identity()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        var category = Category.Create("crypto", "Crypto");
        category.Update("Crypto", 0, true);
        var predictionEvent = PredictionEvent.Create(category.Id, HourlyWindowPlanner.DailyEventSlug(HourStart),
            "Hourly crypto", null, HourStart.AddHours(-2));
        var legacy = CreateOpenLegacyForwardMarket(predictionEvent.Id, HourStart);
        db.AddRange(category, predictionEvent, legacy.Market, legacy.Job);
        await db.SaveChangesAsync();
        var service = CreateService(db,
            new FixedPeriodStartProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }), WithinGrace);

        var created = await service.EnsureCurrentMarketsAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(1, created);
        var legacyAfter = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == legacy.Market.Id);
        Assert.Equal(MarketStatus.Open, legacyAfter.Status);
        Assert.Equal(HourlyMarketJobStatus.Trading,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == legacy.Job.Id)).Status);
        var live = await db.Markets.AsNoTracking().SingleAsync(x => x.Id != legacy.Market.Id);
        // The live window owns its own event now, so the preserved legacy contract keeps the old container event.
        Assert.NotEqual(predictionEvent.Id, live.EventId);
        var liveEvent = await db.Events.AsNoTracking().SingleAsync(x => x.Id == live.EventId);
        Assert.Equal(HourlyWindowPlanner.LiveEventSlug("BTC-USDT", HourStart), liveEvent.Slug);
        Assert.Equal(MarketGrouping.None, liveEvent.Grouping);
        Assert.Equal(HourlyWindowPlanner.SeriesKey("BTC-USDT"), liveEvent.SeriesKey);
        Assert.Equal(HourlyWindowPlanner.LiveMarketSlug("BTC-USDT", HourStart), live.Slug);
        Assert.NotEqual(legacyAfter.Slug, live.Slug);
        Assert.Equal(HourlyWindowPlanner.LiveAutomationKey("BTC-USDT", HourStart),
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.MarketId == live.Id)).AutomationKey);
    }

    [Fact]
    public async Task Adopts_live_window_created_by_previous_commit_without_duplicate()
    {
        await using var db = CreateDb();
        var eventId = Guid.NewGuid();
        var market = Market.Create(eventId, HourlyWindowPlanner.MarketSlug("BTC-USDT", HourStart), "already live",
            "Immutable live-window rules", MarketTemplate.PriceDirection, HourStart, HourStart.AddHours(1),
            HourStart, HourStart.AddMinutes(42));
        market.ConfigureBinance("BTC-USDT", "1h", HourStart.AddHours(1), 118_500m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(WithinGrace);
        var job = HourlyMarketJob.Create(HourlyWindowPlanner.AutomationKey("BTC-USDT", HourStart), eventId,
            market.Id, "BTC-USDT", HourStart, HourStart.AddHours(1), WithinGrace);
        job.MarkTrading(WithinGrace);
        db.AddRange(market, job);
        await db.SaveChangesAsync();
        var service = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal>()), WithinGrace);

        var created = await service.EnsureCurrentMarketsAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(0, created);
        Assert.Single(await db.Markets.AsNoTracking().ToListAsync());
        Assert.Single(await db.HourlyMarketJobs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Does_not_retire_legacy_forward_contract_with_participant_inventory()
    {
        await using var db = CreateDb();
        var leftover = CreateScheduledForwardMarket(HourStart.AddHours(2));
        var participantPosition = Position.Create(Guid.NewGuid(), leftover.Market.Outcomes[0].Id);
        participantPosition.Mint(1);
        db.AddRange(leftover.Market, leftover.Job, participantPosition);
        await db.SaveChangesAsync();
        var service = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal>()), WithinGrace);

        var retired = await service.RetireUnopenedForwardMarketsAsync(WithinGrace, CancellationToken.None);

        Assert.Equal(0, retired);
        Assert.Equal(MarketStatus.Scheduled,
            (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == leftover.Market.Id)).Status);
        Assert.NotEqual(HourlyMarketJobStatus.Completed,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == leftover.Job.Id)).Status);
    }

    [Fact]
    public async Task Does_not_retire_or_unwind_legacy_forward_contract_during_platform_safe_stop()
    {
        await using var db = CreateDb();
        var safety = PlatformSafetyState.CreateOperational(WithinGrace.AddMinutes(-1));
        safety.StopForReconciliationDrift(Guid.NewGuid(), ["test drift"], WithinGrace);
        var leftover = CreateScheduledForwardMarket(HourStart.AddHours(2));
        db.AddRange(safety, leftover.Market, leftover.Job);
        await db.SaveChangesAsync();
        var service = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal>()), WithinGrace);

        var retired = await service.RetireUnopenedForwardMarketsAsync(WithinGrace, CancellationToken.None);

        Assert.Equal(0, retired);
        Assert.Equal(MarketStatus.Scheduled,
            (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == leftover.Market.Id)).Status);
        Assert.NotEqual(HourlyMarketJobStatus.Completed,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync(x => x.Id == leftover.Job.Id)).Status);
    }

    private static (Market Market, HourlyMarketJob Job) CreateScheduledForwardMarket(DateTimeOffset observationStart)
    {
        var eventId = Guid.NewGuid();
        var observationEnd = observationStart.AddHours(1);
        var market = Market.Create(eventId, HourlyWindowPlanner.MarketSlug("BTC-USDT", observationStart), "legacy forward", "Immutable rules",
            MarketTemplate.PriceDirection, observationStart.AddHours(-1), observationStart, WithinGrace.AddHours(-2));
        market.ConfigureBinance("BTC-USDT", "1h", observationEnd);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Schedule(WithinGrace.AddHours(-2));
        var job = HourlyMarketJob.Create(
            HourlyWindowPlanner.AutomationKey("BTC-USDT", observationStart),
            eventId,
            market.Id,
            "BTC-USDT",
            observationStart,
            observationEnd,
            WithinGrace.AddHours(-2));
        return (market, job);
    }

    private static (Market Market, HourlyMarketJob Job) CreateOpenLegacyForwardMarket(
        Guid eventId,
        DateTimeOffset observationStart)
    {
        var observationEnd = observationStart.AddHours(1);
        var market = Market.Create(eventId, HourlyWindowPlanner.MarketSlug("BTC-USDT", observationStart),
            "legacy forward", "Immutable legacy rules", MarketTemplate.PriceDirection,
            observationStart.AddHours(-1), observationStart, observationStart.AddHours(-2));
        market.ConfigureBinance("BTC-USDT", "1h", observationEnd);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(observationStart.AddMinutes(-59));
        var job = HourlyMarketJob.Create(HourlyWindowPlanner.AutomationKey("BTC-USDT", observationStart),
            eventId, market.Id, "BTC-USDT", observationStart, observationEnd, observationStart.AddHours(-2));
        job.MarkTrading(observationStart.AddMinutes(-59));
        return (market, job);
    }

    private static EfHourlyMarketAutomationService CreateService(PredictionMarketDbContext db, IReferencePriceProvider prices, DateTimeOffset now) =>
        CreateService(db, prices, new FixedTimeProvider(now));

    private static EfHourlyMarketAutomationService CreateService(PredictionMarketDbContext db, IReferencePriceProvider prices, TimeProvider clock) =>
        new(db, new RejectingOrderCommands(), prices, new ConfigurationBuilder().Build(), clock,
            NullLogger<EfHourlyMarketAutomationService>.Instance);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"hourly-market-provisioning-{Guid.NewGuid():N}")
            .Options);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public void SetUtcNow(DateTimeOffset value) => now = value;
    }

    private sealed class AdvancingPeriodStartProvider(
        MutableTimeProvider clock,
        DateTimeOffset completedAt,
        decimal open) : IReferencePriceProvider
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Hourly candles are not expected while provisioning.");

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            clock.SetUtcNow(completedAt);
            return Task.FromResult(ReferencePriceFetchResult.Available(new ReferenceCandleData("binance", productId,
                windowStart, windowEnd, open - 1, open + 1, open, open + 0.25m, 12m,
                "https://primary.binance.test/api/v3/klines", "https://verification.binance.test/api/v3/klines")));
        }
    }

    private sealed class FixedPeriodStartProvider(IReadOnlyDictionary<string, decimal> opens) : IReferencePriceProvider
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Hourly candles are not expected while provisioning.");

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            return opens.TryGetValue(productId, out var open)
                ? Task.FromResult(ReferencePriceFetchResult.Available(new ReferenceCandleData("binance", productId,
                    windowStart, windowEnd, open - 1, open + 1, open, open + 0.25m, 12m,
                    "https://primary.binance.test/api/v3/klines", "https://verification.binance.test/api/v3/klines")))
                : Task.FromResult(ReferencePriceFetchResult.Retryable("Period-start open is unavailable."));
        }
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order placement is not expected in a provisioning test.");

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order cancellation is not expected in a provisioning test.");

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Order expiration is not expected in a provisioning test.");
    }
}
