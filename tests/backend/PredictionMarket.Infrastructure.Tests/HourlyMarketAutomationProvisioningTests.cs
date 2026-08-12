using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class HourlyMarketAutomationProvisioningTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 11, 12, 10, 0, TimeSpan.Zero);

    [Fact]
    public async Task Creates_only_the_current_window_with_captured_strike_and_70_percent_close()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now));
        await db.SaveChangesAsync();
        var prices = new FixedSpotPriceProvider(new Dictionary<string, decimal>
        {
            ["BTC-USDT"] = 118_500m,
            ["ETH-USDT"] = 3_500.25m
        });
        var service = CreateService(db, prices, Now);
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
            Assert.Equal(Now.AddMinutes(-10), market.OpensAt);
            Assert.Equal(Now.AddMinutes(32), market.ClosesAt);
            Assert.Equal(Now.AddMinutes(50), market.ExpectedResolutionAt);
            Assert.NotNull(market.StrikePrice);
        });
        var btc = Assert.Single(markets, market => market.SourceSymbol == "BTC-USDT");
        Assert.Equal(118_500m, btc.StrikePrice);
        Assert.Equal("Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?", btc.Title);
        Assert.Contains("70%", btc.Rules, StringComparison.Ordinal);
        Assert.Contains("ниже или равна", btc.Rules, StringComparison.Ordinal);
        Assert.DoesNotContain(markets, market => market.OpensAt == Now.AddMinutes(50));
        Assert.Equal(2, await db.HourlyMarketJobs.CountAsync());
    }

    [Fact]
    public async Task Does_not_create_a_market_after_the_betting_cutoff_or_without_a_spot_price()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now));
        await db.SaveChangesAsync();
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        var afterCutoff = CreateService(db, new FixedSpotPriceProvider(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }),
            new DateTimeOffset(2026, 8, 11, 12, 42, 0, TimeSpan.Zero));
        Assert.Equal(0, await afterCutoff.EnsureCurrentMarketsAsync(settings, CancellationToken.None));
        Assert.Empty(await db.Markets.ToListAsync());

        var missingPrice = CreateService(db, new FixedSpotPriceProvider(new Dictionary<string, decimal>()), Now);
        Assert.Equal(0, await missingPrice.EnsureCurrentMarketsAsync(settings, CancellationToken.None));
        Assert.Empty(await db.Markets.ToListAsync());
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

    private sealed class FixedSpotPriceProvider(IReadOnlyDictionary<string, decimal> prices) : IReferencePriceProvider
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Hourly candles are not expected while provisioning.");

        public Task<ReferenceSpotPriceFetchResult> FetchSpotAsync(string productId, CancellationToken cancellationToken = default)
        {
            return prices.TryGetValue(productId, out var price)
                ? Task.FromResult(ReferenceSpotPriceFetchResult.Available(new ReferenceSpotPriceData("binance", productId, price,
                    "https://primary.binance.test/api/v3/ticker/price", "https://verification.binance.test/api/v3/ticker/price")))
                : Task.FromResult(ReferenceSpotPriceFetchResult.Retryable("Spot price is unavailable."));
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
