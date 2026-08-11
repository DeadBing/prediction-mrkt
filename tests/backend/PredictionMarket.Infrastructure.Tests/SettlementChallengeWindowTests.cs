using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Settlement;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class SettlementChallengeWindowTests
{
    [Fact]
    public async Task Direct_settlement_refuses_an_immature_resolution_before_cancelling_orders()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 10, 2, 0, TimeSpan.Zero);
        var market = await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: true);
        var commands = new RecordingOrderCommandService();
        var clock = new FixedTimeProvider(confirmedAt.Add(MarketResolution.SettlementChallengeWindow).AddTicks(-1));
        var service = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.SettleAsync(market.Id));

        Assert.Contains("challenge window", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, commands.CancelCalls);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Pending_batch_skips_immature_resolution_without_recording_a_failure()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 11, 2, 0, TimeSpan.Zero);
        await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: true);
        var commands = new RecordingOrderCommandService();
        var clock = new FixedTimeProvider(confirmedAt.Add(MarketResolution.SettlementChallengeWindow).AddTicks(-1));
        var service = new EfMarketSettlementService(db, commands, clock, NullLogger<EfMarketSettlementService>.Instance);

        var result = await service.ProcessPendingAsync(10);

        Assert.Equal(0, result.Processed);
        Assert.Equal(0, result.AlreadyTerminal);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, commands.CancelCalls);
    }

    [Fact]
    public async Task Pending_selection_includes_resolution_at_the_exact_challenge_boundary()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 12, 2, 0, TimeSpan.Zero);
        var market = await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: false);
        var eligibleAt = confirmedAt.Add(MarketResolution.SettlementChallengeWindow);

        var before = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, eligibleAt.AddTicks(-1), 10, CancellationToken.None);
        var atBoundary = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(db, eligibleAt, 10, CancellationToken.None);

        Assert.Empty(before);
        Assert.Equal([market.Id], atBoundary);
    }

    private static PredictionMarketDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"settlement-challenge-{Guid.NewGuid():N}").Options;
        return new PredictionMarketDbContext(options);
    }

    private static async Task<Market> AddResolvingMarketAsync(PredictionMarketDbContext db, DateTimeOffset confirmedAt, bool includeOpenOrder)
    {
        var proposedAt = confirmedAt.AddMinutes(-2);
        var market = Market.Create(Guid.NewGuid(), $"settlement-{Guid.NewGuid():N}", "Challenge-window market", "Public settlement rules",
            MarketTemplate.ManualBinary, proposedAt.AddHours(-2), proposedAt.AddHours(1), proposedAt.AddHours(-3));
        var winner = market.AddOutcome("yes", "Yes", 5_000, 0);
        var loser = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(proposedAt.AddHours(-1));
        market.BeginClosing(proposedAt.AddMinutes(-1));
        market.CompleteClosing(proposedAt.AddMinutes(-1));
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, winner.Id, Guid.NewGuid(),
            "{\"source\":\"official\"}", "https://example.test/evidence", proposedAt);
        resolution.AddPayout(winner.Id, MarketConstants.PayoutAtoms);
        resolution.AddPayout(loser.Id, 0);
        resolution.Confirm(confirmedAt);
        market.BeginResolving(confirmedAt);
        db.Markets.Add(market);
        db.MarketResolutions.Add(resolution);
        if (includeOpenOrder)
        {
            db.Orders.Add(Order.Create(Guid.NewGuid(), market.Id, winner.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1, Guid.NewGuid(), 1, proposedAt.AddMinutes(-30)));
        }
        await db.SaveChangesAsync();
        return market;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingOrderCommandService : IOrderCommandService
    {
        public int CancelCalls { get; private set; }

        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default)
        {
            CancelCalls++;
            return Task.FromResult<CancelOrderResult?>(null);
        }
    }
}
