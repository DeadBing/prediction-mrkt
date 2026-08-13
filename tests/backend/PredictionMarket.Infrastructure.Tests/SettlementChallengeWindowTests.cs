using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Automation;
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

    [Theory]
    [InlineData("pending-dispute")]
    [InlineData("accepted-dispute")]
    [InlineData("open-incident")]
    [InlineData("proposed-correction")]
    public async Task Economic_release_sibling_gate_blocks_direct_and_batch_settlement(string gate)
    {
        await using var db = CreateDb();
        var confirmedAt = new DateTimeOffset(2026, 8, 11, 14, 32, 0, TimeSpan.Zero);
        var group = await AddResolvingEconomicGroupAsync(db, confirmedAt);
        var target = group.Markets[0];
        var sibling = group.Markets[1];
        var siblingResolution = group.Resolutions.Single(resolution => resolution.MarketId == sibling.Id);
        var siblingOutcomes = await db.Outcomes.Where(outcome => outcome.MarketId == sibling.Id)
            .OrderBy(outcome => outcome.SortOrder).ToArrayAsync();

        if (gate is "pending-dispute" or "accepted-dispute")
        {
            var dispute = MarketDispute.Submit(
                sibling.EventId, sibling.Id, siblingResolution.Id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                "The published evidence does not match the official source", 1, MarketConstants.PayoutAtoms,
                "{\"quantity\":1}", confirmedAt.AddMinutes(1), siblingResolution.GetSettlementEligibleAt());
            db.Set<MarketDispute>().Add(dispute);
            if (gate == "accepted-dispute")
                db.Set<DisputeDecision>().Add(dispute.Accept(
                    Guid.NewGuid(), "The operator confirmed the evidence mismatch", confirmedAt.AddMinutes(2)));
        }
        else
        {
            var incident = ResolutionIncident.OpenManually(
                sibling.Id, siblingResolution.Id, Guid.NewGuid(),
                "Economic release requires group evidence review", confirmedAt.AddMinutes(1));
            db.Set<ResolutionIncident>().Add(incident);
            if (gate == "proposed-correction")
            {
                var correction = ResolutionCorrection.Propose(
                    sibling.Id, siblingResolution.Id, null, incident.Id, 2,
                    ResolutionCorrectionKind.Correction, ResolutionMethod.Manual, siblingOutcomes[1].Id,
                    Guid.NewGuid(), "Official evidence changed the economic release result",
                    "{\"source\":\"official\"}", "https://example.test/economic-release",
                    confirmedAt.AddMinutes(2));
                correction.AddPayout(siblingOutcomes[0].Id, 0);
                correction.AddPayout(siblingOutcomes[1].Id, MarketConstants.PayoutAtoms);
                db.Set<ResolutionCorrection>().Add(correction);
            }
        }
        await db.SaveChangesAsync();

        var now = siblingResolution.GetSettlementEligibleAt();
        var eligible = await EfMarketSettlementService.LoadEligibleMarketIdsAsync(
            db, now, 10, CancellationToken.None);
        var service = new EfMarketSettlementService(
            db, new RecordingOrderCommandService(), new FixedTimeProvider(now),
            NullLogger<EfMarketSettlementService>.Instance);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.SettleAsync(target.Id));

        Assert.Contains("blocked", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.All(group.Markets, market => Assert.DoesNotContain(market.Id, eligible));
        var groupIds = group.Markets.Select(market => market.Id).ToArray();
        Assert.All(await db.Markets.Where(market => groupIds.Contains(market.Id)).ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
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

    private static async Task<EconomicGroup> AddResolvingEconomicGroupAsync(
        PredictionMarketDbContext db,
        DateTimeOffset confirmedAt)
    {
        var createdAt = confirmedAt.AddHours(-4);
        var publishAt = confirmedAt.AddHours(-1);
        var predictionEvent = PredictionEvent.Create(
            Guid.NewGuid(), $"economic-event-{Guid.NewGuid():N}", "Economic release", null, createdAt);
        var externalId = Guid.NewGuid().ToString("N");
        var release = EconomicRelease.Create(
            "forexfactory", externalId, "CPI y/y", EconomicReleaseCountry.US, "USD",
            EconomicReleaseEventType.InflationCpiYoY, publishAt, createdAt);
        release.ApplyCalendarReading(
            "CPI y/y", EconomicReleaseEventType.InflationCpiYoY, publishAt,
            "2.8%", 2.8m, "2.7%", 2.7m, createdAt);
        release.AttachMarketGroup(predictionEvent.Id, 0.01m, createdAt);

        var markets = new List<Market>();
        var resolutions = new List<MarketResolution>();
        foreach (var variant in Enum.GetValues<EconomicReleaseVariant>())
        {
            var market = Market.Create(
                predictionEvent.Id, $"economic-{variant.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}",
                $"Economic {variant}", "Frozen economic release rules", MarketTemplate.EconomicRelease,
                createdAt.AddHours(1), publishAt.AddMinutes(-5), createdAt);
            market.ConfigureEconomicRelease("forexfactory", externalId, publishAt);
            var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
            var no = market.AddOutcome("no", "No", 5_000, 1);
            market.Open(createdAt.AddHours(1));
            market.BeginClosing(publishAt.AddMinutes(-5));
            market.CompleteClosing(publishAt.AddMinutes(-5));
            var resolution = MarketResolution.Propose(
                market.Id, ResolutionMethod.EconomicRelease, yes.Id, Guid.NewGuid(),
                "{\"source\":\"forexfactory\"}", "https://example.test/economic-release",
                confirmedAt.AddMinutes(-2));
            resolution.AddPayout(yes.Id, MarketConstants.PayoutAtoms);
            resolution.AddPayout(no.Id, 0);
            resolution.Confirm(confirmedAt);
            market.BeginResolving(confirmedAt);
            markets.Add(market);
            resolutions.Add(resolution);
            db.EconomicReleaseMarkets.Add(EconomicReleaseMarket.Create(release.Id, market.Id, variant, createdAt));
        }

        db.AddRange(predictionEvent, release);
        db.Markets.AddRange(markets);
        db.MarketResolutions.AddRange(resolutions);
        await db.SaveChangesAsync();
        return new EconomicGroup(markets, resolutions);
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

    private sealed record EconomicGroup(
        IReadOnlyList<Market> Markets,
        IReadOnlyList<MarketResolution> Resolutions);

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
