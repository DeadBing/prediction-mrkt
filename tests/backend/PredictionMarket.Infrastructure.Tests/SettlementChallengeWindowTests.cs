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
    public async Task Direct_settlement_refuses_to_run_before_market_expected_resolution_time()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 11, 32, 0, TimeSpan.Zero);
        var expectedResolutionAt = confirmedAt.AddMinutes(28);
        var market = await AddResolvingPriceDirectionMarketAsync(
            db, confirmedAt, expectedResolutionAt, includeOpenOrder: true);
        var commands = new RecordingOrderCommandService();
        var service = new EfMarketSettlementService(
            db,
            commands,
            new FixedTimeProvider(expectedResolutionAt.AddTicks(-1)),
            NullLogger<EfMarketSettlementService>.Instance);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.SettleAsync(market.Id));

        Assert.Contains("expected resolution time", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, commands.CancelCalls);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Pending_selection_includes_expected_resolution_at_the_exact_boundary()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 12, 32, 0, TimeSpan.Zero);
        var expectedResolutionAt = confirmedAt.AddMinutes(28);
        var market = await AddResolvingPriceDirectionMarketAsync(
            db, confirmedAt, expectedResolutionAt, includeOpenOrder: false);

        var before = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, expectedResolutionAt.AddTicks(-1), 10, CancellationToken.None);
        var atBoundary = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, expectedResolutionAt, 10, CancellationToken.None);

        Assert.Empty(before);
        Assert.Equal([market.Id], atBoundary);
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

    [Fact]
    public async Task Direct_settlement_refuses_a_pending_dispute_before_cancelling_orders()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 13, 2, 0, TimeSpan.Zero);
        var market = await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: true);
        var resolution = await db.MarketResolutions.AsNoTracking().SingleAsync();
        db.Set<MarketDispute>().Add(MarketDispute.Submit(
            market.EventId,
            market.Id,
            resolution.Id,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "The published evidence does not match the source",
            eligibleQuantityAtClose: 1,
            exposureAtomsAtClose: MarketConstants.PayoutAtoms,
            eligibilitySnapshotJson: "{\"quantity\":1}",
            submittedAt: confirmedAt.AddMinutes(1),
            challengeEndsAt: resolution.GetSettlementEligibleAt()));
        await db.SaveChangesAsync();
        var commands = new RecordingOrderCommandService();
        var service = new EfMarketSettlementService(
            db,
            commands,
            new FixedTimeProvider(resolution.GetSettlementEligibleAt()),
            NullLogger<EfMarketSettlementService>.Instance);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.SettleAsync(market.Id));

        Assert.Contains("unresolved dispute", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, commands.CancelCalls);
    }

    [Fact]
    public async Task Pending_selection_skips_every_resolution_workflow_gate()
    {
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 14, 2, 0, TimeSpan.Zero);
        var now = confirmedAt.Add(MarketResolution.SettlementChallengeWindow);

        await AssertGateBlocksAsync(confirmedAt, now, (db, market, resolution, _, _) =>
        {
            db.Set<MarketDispute>().Add(MarketDispute.Submit(
                market.EventId, market.Id, resolution.Id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                "The published evidence does not match the source", 1, MarketConstants.PayoutAtoms,
                "{\"quantity\":1}", confirmedAt.AddMinutes(1), resolution.GetSettlementEligibleAt()));
        });
        await AssertGateBlocksAsync(confirmedAt, now, (db, market, resolution, _, _) =>
        {
            db.Set<ResolutionIncident>().Add(ResolutionIncident.OpenManually(
                market.Id, resolution.Id, Guid.NewGuid(), "Manual evidence review requested", confirmedAt));
        });
        await AssertGateBlocksAsync(confirmedAt, now, (db, market, resolution, winner, loser) =>
        {
            var incident = ResolutionIncident.OpenManually(
                market.Id, resolution.Id, Guid.NewGuid(), "Manual evidence review requested", confirmedAt);
            var correction = ResolutionCorrection.Propose(
                market.Id, resolution.Id, null, incident.Id, 2, ResolutionCorrectionKind.Correction,
                ResolutionMethod.Manual, loser.Id, Guid.NewGuid(), "Official evidence changed the winner",
                "{\"source\":\"official\"}", "https://example.test/correction", confirmedAt);
            correction.AddPayout(winner.Id, 0);
            correction.AddPayout(loser.Id, MarketConstants.PayoutAtoms);
            db.Set<ResolutionIncident>().Add(incident);
            db.Set<ResolutionCorrection>().Add(correction);
        });
    }

    [Fact]
    public async Task Confirmed_correction_restarts_the_challenge_window_and_is_eligible_at_the_exact_boundary()
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 15, 2, 0, TimeSpan.Zero);
        var market = await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: false);
        var resolution = await db.MarketResolutions.Include(x => x.Payouts).SingleAsync();
        var outcomes = await db.Outcomes.OrderBy(x => x.SortOrder).ToArrayAsync();
        var correctionConfirmedAt = resolution.GetSettlementEligibleAt().AddMinutes(1);
        var incident = ResolutionIncident.OpenManually(
            market.Id, resolution.Id, Guid.NewGuid(), "Manual evidence review requested", confirmedAt);
        var correction = ResolutionCorrection.Propose(
            market.Id, resolution.Id, null, incident.Id, 2, ResolutionCorrectionKind.Correction,
            ResolutionMethod.Manual, outcomes[1].Id, Guid.NewGuid(), "Official evidence changed the winner",
            "{\"source\":\"official\"}", "https://example.test/correction", confirmedAt);
        correction.AddPayout(outcomes[0].Id, 0);
        correction.AddPayout(outcomes[1].Id, MarketConstants.PayoutAtoms);
        correction.Confirm(Guid.NewGuid(), correctionConfirmedAt);
        incident.Resolve(correction.Id, correctionConfirmedAt);
        db.Set<ResolutionIncident>().Add(incident);
        db.Set<ResolutionCorrection>().Add(correction);
        await db.SaveChangesAsync();
        var eligibleAt = correction.GetSettlementEligibleAt();

        var before = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, eligibleAt.AddTicks(-1), 10, CancellationToken.None);
        var atBoundary = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, eligibleAt, 10, CancellationToken.None);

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

    private static async Task<Market> AddResolvingPriceDirectionMarketAsync(
        PredictionMarketDbContext db,
        DateTimeOffset confirmedAt,
        DateTimeOffset expectedResolutionAt,
        bool includeOpenOrder)
    {
        var proposedAt = confirmedAt.AddMinutes(-2);
        var opensAt = expectedResolutionAt.AddHours(-1);
        var market = Market.Create(Guid.NewGuid(), $"expected-resolution-{Guid.NewGuid():N}",
            "Expected-resolution market", "Public settlement rules", MarketTemplate.PriceDirection,
            opensAt, expectedResolutionAt, opensAt.AddHours(-1), opensAt.AddMinutes(42));
        market.ConfigureBinance("BTC-USDT", "1h", expectedResolutionAt, 118_500m);
        var winner = market.AddOutcome("up", "UP", 5_000, 0);
        var loser = market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(opensAt);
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
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 1, Guid.NewGuid(), 1,
                opensAt.AddMinutes(1)));
        }
        await db.SaveChangesAsync();
        return market;
    }

    private static async Task AssertGateBlocksAsync(
        DateTimeOffset confirmedAt,
        DateTimeOffset now,
        Action<PredictionMarketDbContext, Market, MarketResolution, Outcome, Outcome> addGate)
    {
        await using var db = CreateDb();
        var market = await AddResolvingMarketAsync(db, confirmedAt, includeOpenOrder: false);
        var resolution = await db.MarketResolutions.SingleAsync();
        var outcomes = await db.Outcomes.OrderBy(x => x.SortOrder).ToArrayAsync();
        addGate(db, market, resolution, outcomes[0], outcomes[1]);
        await db.SaveChangesAsync();

        var ids = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, now, 10, CancellationToken.None);

        Assert.Empty(ids);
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

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default)
        {
            CancelCalls++;
            return Task.FromResult<CancelOrderResult?>(null);
        }
    }
}
