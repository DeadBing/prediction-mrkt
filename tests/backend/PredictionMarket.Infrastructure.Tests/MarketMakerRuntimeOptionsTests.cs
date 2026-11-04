using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakerRuntimeOptionsTests
{
    [Fact]
    public void Launch_defaults_disable_system_market_maker()
    {
        var options = MarketMakerRuntimeOptions.Read(new ConfigurationBuilder().Build());

        Assert.False(options.Enabled);
        Assert.Equal(5, options.RefreshSeconds);
        Assert.Equal(100, options.MaxMarketsPerCycle);
        Assert.Equal(0, options.MaxPilotLossAtoms);
    }

    [Fact]
    public void Future_phase_requires_explicit_feature_enablement()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketMaker:Enabled"] = "true",
            ["MarketMaker:RefreshSeconds"] = "15",
            ["MarketMaker:MaxMarketsPerCycle"] = "20"
        }).Build();

        var options = MarketMakerRuntimeOptions.Read(configuration);

        Assert.True(options.Enabled);
        Assert.Equal(15, options.RefreshSeconds);
        Assert.Equal(20, options.MaxMarketsPerCycle);
    }

    [Fact]
    public async Task Disabled_runtime_short_circuits_direct_and_batch_refreshes()
    {
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new PredictionMarketDbContext(dbOptions);
        var service = new EfMarketMakerService(
            db,
            new RejectingOrderCommands(),
            new ConfigurationBuilder().Build(),
            TimeProvider.System,
            NullLogger<EfMarketMakerService>.Instance,
            new EfMarketMakerCapitalService(db, new RejectingOrderCommands(), new ConfigurationBuilder().Build(), TimeProvider.System));

        var direct = await service.RefreshMarketAsync(Guid.NewGuid());
        var batch = await service.RefreshConfiguredMarketsAsync(100);

        Assert.False(direct.Refreshed);
        Assert.False(direct.Halted);
        Assert.Equal(0, direct.QuotesPlaced);
        Assert.Equal(0, direct.QuotesCancelled);
        Assert.Equal(new MarketMakerBatchResult(0, 0, 0, 0), batch);
    }

    [Fact]
    public async Task Disabled_runtime_cancels_stale_mm_orders_and_suspends_affected_market()
    {
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new PredictionMarketDbContext(dbOptions);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "stale-mm-market", "Stale MM market", "Immutable rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var outcome = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var mm = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM", now);
        var user = WalletAccount.CreateUser(Guid.NewGuid(), now);
        var staleQuote = Order.Create(mm.Id, market.Id, outcome.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.MarketMaker, 5_000, 1, Guid.NewGuid(), 1, now);
        var userOrder = Order.Create(user.Id, market.Id, outcome.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 4_900, 1, Guid.NewGuid(), 2, now);
        db.AddRange(market, mm, user, staleQuote, userOrder);
        await db.SaveChangesAsync();
        var service = new EfMarketMakerService(
            db,
            new CancellingOrderCommands(db, now),
            new ConfigurationBuilder().Build(),
            new FixedTimeProvider(now),
            NullLogger<EfMarketMakerService>.Instance,
            new EfMarketMakerCapitalService(db, new CancellingOrderCommands(db, now), new ConfigurationBuilder().Build(), new FixedTimeProvider(now)));

        var result = await service.RefreshConfiguredMarketsAsync(100);

        Assert.Equal(new MarketMakerBatchResult(0, 1, 0, 0), result);
        Assert.Equal(MarketStatus.Suspended, (await db.Markets.SingleAsync()).Status);
        Assert.All(await db.Orders.ToListAsync(), order => Assert.Equal(OrderStatus.Cancelled, order.Status));
        Assert.Contains(await db.OutboxMessages.ToListAsync(), message => message.Type == "system.critical-incident");
        Assert.Contains(await db.OutboxMessages.ToListAsync(), message => message.Type == "market.lifecycle-changed");
    }

    [Fact]
    public async Task Disabled_runtime_refuses_to_cross_a_stale_mm_order_and_suspends_before_user_reservation()
    {
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new PredictionMarketDbContext(dbOptions);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "stale-mm-command", "Stale MM command", "Immutable rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var mm = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM", now);
        var staleAsk = Order.Create(mm.Id, market.Id, yes.Id, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 4_500, 1,
            Guid.NewGuid(), 1, now);
        db.AddRange(market, mm, staleAsk);
        await db.SaveChangesAsync();
        var service = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(now),
            new ConfigurationBuilder().Build());

        var exception = await Assert.ThrowsAsync<DomainException>(() => service.PlaceAsync(new PlaceOrderCommand(
            Guid.NewGuid(), market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
            OrderSource.Quick, 5_000, 1, Guid.NewGuid())));

        Assert.Contains("suspended", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(MarketStatus.Suspended, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(2, await db.OutboxMessages.CountAsync());
        Assert.Contains(await db.OutboxMessages.ToListAsync(), message => message.Type == "system.critical-incident");
    }

    [Fact]
    public async Task Provider_timeout_during_valuation_refresh_fails_the_market_instead_of_aborting_the_batch()
    {
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new PredictionMarketDbContext(dbOptions);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "mm-provider-timeout", "MM provider timeout", "Immutable rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        db.Add(market);
        await db.SaveChangesAsync();
        var runtime = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketMaker:Enabled"] = "true"
        }).Build();
        var service = new EfMarketMakerService(db, new RejectingOrderCommands(), runtime, new FixedTimeProvider(now),
            NullLogger<EfMarketMakerService>.Instance,
            new EfMarketMakerCapitalService(db, new RejectingOrderCommands(), runtime, new FixedTimeProvider(now)),
            valuations: new TimingOutValuations());

        // HttpClient reports its timeout as TaskCanceledException while the caller's token is still live.
        var result = await service.RefreshMarketAsync(market.Id);

        Assert.False(result.Refreshed);
        Assert.NotNull(result.Error);

        // Cancellation requested by the caller (worker shutdown or the batch deadline) still propagates.
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        db.ChangeTracker.Clear();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RefreshMarketAsync(market.Id, cancelled.Token));
    }

    private sealed class TimingOutValuations : IMarketMakerValuationService
    {
        public Task<MarketMakerValuationPreview> PreviewAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RefreshApprovedAsync(Guid marketId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException(new TaskCanceledException(
                "The request was canceled due to the configured HttpClient.Timeout of 20 seconds elapsing."));
        }
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled market maker must not place orders.");

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled market maker must not mutate orders.");

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled market maker must not mutate orders.");
    }

    private sealed class CancellingOrderCommands(PredictionMarketDbContext db, DateTimeOffset now) : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Disabled market maker must not place orders.");

        public async Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default)
        {
            var order = await db.Orders.SingleOrDefaultAsync(x => x.Id == orderId && x.AccountId == accountId, cancellationToken);
            if (order is null) return null;
            var remaining = order.RemainingQuantity;
            order.Cancel(now);
            await db.SaveChangesAsync(cancellationToken);
            return new CancelOrderResult(order.Id, order.Status, 0, order.Side == OrderSide.Sell ? remaining : 0);
        }

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Market-maker cleanup must use explicit cancellation.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
