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
        Assert.Equal(2, await db.HourlyMarketJobs.CountAsync());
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
    public async Task Retires_unopened_forward_jobs_so_the_current_hour_can_use_the_new_schema()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        var leftover = CreateScheduledForwardMarket(HourStart.AddHours(2));
        db.AddRange(leftover.Market, leftover.Job);
        await db.SaveChangesAsync();
        var service = CreateService(db, new FixedPeriodStartProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }),
            WithinGrace);

        var created = await service.EnsureCurrentMarketsAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(1, created);
        Assert.Equal(MarketStatus.Cancelled, (await db.Markets.AsNoTracking().SingleAsync(x => x.Id == leftover.Market.Id)).Status);
        Assert.False(await db.HourlyMarketJobs.AnyAsync(x => x.Id == leftover.Job.Id));
        var current = Assert.Single(await db.Markets.AsNoTracking().Where(x => x.Status == MarketStatus.Open).ToListAsync());
        Assert.Equal(HourStart, current.OpensAt);
        Assert.Equal(HourStart.AddHours(1), current.ClosesAt);
        Assert.Equal(118_500m, current.StrikePrice);
    }

    private static (Market Market, HourlyMarketJob Job) CreateScheduledForwardMarket(DateTimeOffset observationStart)
    {
        var eventId = Guid.NewGuid();
        var observationEnd = observationStart.AddHours(1);
        var market = Market.Create(eventId, $"btc-usdt-forward-{observationStart:HHmm}", "legacy forward", "Immutable rules",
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

    private static EfHourlyMarketAutomationService CreateService(PredictionMarketDbContext db, IReferencePriceProvider prices, DateTimeOffset now) =>
        new(db, new RejectingOrderCommands(), prices, new ConfigurationBuilder().Build(), new FixedTimeProvider(now),
            NullLogger<EfHourlyMarketAutomationService>.Instance);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"hourly-market-provisioning-{Guid.NewGuid():N}")
            .Options);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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
