using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class ResolutionCorrectionServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Terminal_corrections_pay_only_positive_delta_and_never_claw_back()
    {
        await using var db = CreateDb();
        var (market, firstOutcome, secondOutcome) = CreateSettledMarket();
        var baseline = MarketResolution.Propose(
            market.Id, ResolutionMethod.Manual, firstOutcome.Id, Guid.NewGuid(),
            "{\"source\":\"initial\"}", null, Now.AddHours(-2));
        baseline.AddPayout(firstOutcome.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(secondOutcome.Id, 0);
        baseline.Confirm(Now.AddHours(-2));
        var userWallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-3));
        var treasury = WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Correction treasury", Now.AddHours(-3));
        treasury.Credit(100_000, Now.AddHours(-3));
        db.AddRange(market, baseline, userWallet, treasury,
            PositionMovement.Create(secondOutcome.Id, userWallet.Id, null,
                PositionMovementType.Settlement, 3, $"settlement:{market.Id}", Now.AddHours(-1)));
        await db.SaveChangesAsync();
        var service = new EfResolutionCorrectionService(db, new FixedTimeProvider(Now));

        var first = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), secondOutcome.Id, false,
            "Official result changed to the second outcome", "{\"source\":\"official\"}", null));
        var confirmed = await service.ConfirmAsync(first.Id, Guid.NewGuid());

        Assert.Equal(30_000, confirmed.CompensationAtoms);
        Assert.Equal(30_000, userWallet.AvailableAtoms);
        Assert.Equal(70_000, treasury.AvailableAtoms);
        Assert.Equal(30_000, (await db.Set<ResolutionCompensationPayment>().SingleAsync()).PaidAtoms);

        var reversal = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), firstOutcome.Id, false,
            "Official result was restored to the first outcome", "{\"source\":\"official-final\"}", null));
        var reversed = await service.ConfirmAsync(reversal.Id, Guid.NewGuid());

        Assert.Equal(0, reversed.CompensationAtoms);
        Assert.Equal(30_000, userWallet.AvailableAtoms);
        Assert.Equal(70_000, treasury.AvailableAtoms);
        Assert.Equal(1, await db.Set<ResolutionCompensationPayment>().CountAsync());
        Assert.Equal(2, await db.Set<ResolutionIncident>()
            .CountAsync(x => x.Status == ResolutionIncidentStatus.Resolved));
    }

    [Fact]
    public async Task Terminal_compensation_uses_the_correction_vector_applied_at_settlement()
    {
        await using var db = CreateDb();
        var (market, firstOutcome, secondOutcome) = CreateSettledMarket();
        var baseline = MarketResolution.Propose(
            market.Id, ResolutionMethod.Manual, firstOutcome.Id, Guid.NewGuid(),
            "{\"source\":\"initial\"}", null, Now.AddHours(-3));
        baseline.AddPayout(firstOutcome.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(secondOutcome.Id, 0);
        baseline.Confirm(Now.AddHours(-3));
        var incident = ResolutionIncident.OpenManually(
            market.Id, baseline.Id, Guid.NewGuid(), "Evidence changed before settlement", Now.AddHours(-2));
        var applied = ResolutionCorrection.Propose(
            market.Id, baseline.Id, null, incident.Id, 2,
            ResolutionCorrectionKind.Correction, ResolutionMethod.Manual, secondOutcome.Id,
            Guid.NewGuid(), "Second outcome confirmed before settlement",
            "{\"source\":\"pre-settlement\"}", null, Now.AddHours(-2));
        applied.AddPayout(firstOutcome.Id, 0);
        applied.AddPayout(secondOutcome.Id, MarketConstants.PayoutAtoms);
        applied.Confirm(Guid.NewGuid(), Now.AddHours(-2).AddMinutes(1));
        applied.MarkApplied(Now.AddHours(-1));
        incident.Resolve(applied.Id, Now.AddHours(-1));
        var userWallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-4));
        var treasury = WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Correction treasury", Now.AddHours(-4));
        treasury.Credit(100_000, Now.AddHours(-4));
        db.AddRange(market, baseline, incident, applied, userWallet, treasury,
            PositionMovement.Create(firstOutcome.Id, userWallet.Id, null,
                PositionMovementType.Settlement, 3, $"settlement:{market.Id}", Now.AddHours(-1)));
        await db.SaveChangesAsync();
        var service = new EfResolutionCorrectionService(db, new FixedTimeProvider(Now));

        var proposal = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), firstOutcome.Id, false,
            "Final evidence restored the first outcome", "{\"source\":\"final\"}", null));
        var confirmed = await service.ConfirmAsync(proposal.Id, Guid.NewGuid());

        Assert.Equal(30_000, confirmed.CompensationAtoms);
        Assert.Equal(30_000, userWallet.AvailableAtoms);
        Assert.Equal(70_000, treasury.AvailableAtoms);
        Assert.Null(applied.CompensatedAt);
    }

    [Fact]
    public async Task Insufficient_treasury_leaves_terminal_correction_proposed()
    {
        await using var db = CreateDb();
        var (market, firstOutcome, secondOutcome) = CreateSettledMarket();
        var baseline = MarketResolution.Propose(
            market.Id, ResolutionMethod.Manual, firstOutcome.Id, Guid.NewGuid(),
            "{\"source\":\"initial\"}", null, Now.AddHours(-2));
        baseline.AddPayout(firstOutcome.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(secondOutcome.Id, 0);
        baseline.Confirm(Now.AddHours(-2));
        var userWallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-3));
        var treasury = WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Underfunded treasury", Now.AddHours(-3));
        treasury.Credit(10_000, Now.AddHours(-3));
        db.AddRange(market, baseline, userWallet, treasury,
            PositionMovement.Create(secondOutcome.Id, userWallet.Id, null,
                PositionMovementType.Settlement, 3, $"settlement:{market.Id}", Now.AddHours(-1)));
        await db.SaveChangesAsync();
        var service = new EfResolutionCorrectionService(db, new FixedTimeProvider(Now));
        var proposal = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), secondOutcome.Id, false,
            "Official result changed to the second outcome", "{\"source\":\"official\"}", null));

        await Assert.ThrowsAsync<DomainException>(() =>
            service.ConfirmAsync(proposal.Id, Guid.NewGuid()));

        Assert.Equal(ResolutionCorrectionStatus.Proposed,
            (await db.Set<ResolutionCorrection>().SingleAsync()).Status);
        Assert.Equal(0, userWallet.AvailableAtoms);
        Assert.Equal(10_000, treasury.AvailableAtoms);
        Assert.Empty(await db.Set<ResolutionCompensationPayment>().ToListAsync());
    }

    [Fact]
    public async Task Platform_safe_stop_blocks_terminal_compensation_without_partial_state()
    {
        await using var db = CreateDb();
        var (market, firstOutcome, secondOutcome) = CreateSettledMarket();
        var baseline = MarketResolution.Propose(
            market.Id, ResolutionMethod.Manual, firstOutcome.Id, Guid.NewGuid(),
            "{\"source\":\"initial\"}", null, Now.AddHours(-2));
        baseline.AddPayout(firstOutcome.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(secondOutcome.Id, 0);
        baseline.Confirm(Now.AddHours(-2));
        var userWallet = WalletAccount.CreateUser(Guid.NewGuid(), Now.AddHours(-3));
        var treasury = WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Correction treasury", Now.AddHours(-3));
        treasury.Credit(100_000, Now.AddHours(-3));
        db.AddRange(market, baseline, userWallet, treasury,
            PositionMovement.Create(secondOutcome.Id, userWallet.Id, null,
                PositionMovementType.Settlement, 3, $"settlement:{market.Id}", Now.AddHours(-1)));
        await db.SaveChangesAsync();
        var service = new EfResolutionCorrectionService(db, new FixedTimeProvider(Now));
        var proposal = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), secondOutcome.Id, false,
            "Official result changed to the second outcome", "{\"source\":\"official\"}", null));
        var safety = PlatformSafetyState.CreateOperational(Now.AddMinutes(-1));
        safety.StopForReconciliationDrift(market.Id, ["collateral drift"], Now);
        db.Add(safety);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<DomainException>(() =>
            service.ConfirmAsync(proposal.Id, Guid.NewGuid()));

        Assert.Equal(ResolutionCorrectionStatus.Proposed, proposal.Status);
        Assert.Equal(0, userWallet.AvailableAtoms);
        Assert.Equal(100_000, treasury.AvailableAtoms);
        Assert.Empty(await db.Set<ResolutionCompensationPayment>().ToListAsync());
    }

    [Fact]
    public async Task Confirmation_resolves_all_open_incidents_for_the_market_baseline()
    {
        await using var db = CreateDb();
        var (market, firstOutcome, secondOutcome) = CreateSettledMarket();
        var baseline = MarketResolution.Propose(
            market.Id, ResolutionMethod.Manual, firstOutcome.Id, Guid.NewGuid(),
            "{\"source\":\"initial\"}", null, Now.AddHours(-2));
        baseline.AddPayout(firstOutcome.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(secondOutcome.Id, 0);
        baseline.Confirm(Now.AddHours(-2));
        var treasury = WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Correction treasury", Now.AddHours(-3));
        db.AddRange(market, baseline, treasury);
        await db.SaveChangesAsync();
        var service = new EfResolutionCorrectionService(db, new FixedTimeProvider(Now));
        var proposal = await service.ProposeAsync(new ProposeResolutionCorrectionCommand(
            market.Id, null, Guid.NewGuid(), secondOutcome.Id, false,
            "First accepted dispute requires correction", "{\"source\":\"official\"}", null));
        db.Add(ResolutionIncident.OpenManually(
            market.Id, baseline.Id, Guid.NewGuid(),
            "Second accepted dispute corroborates the correction", Now));
        await db.SaveChangesAsync();

        await service.ConfirmAsync(proposal.Id, Guid.NewGuid());

        var incidents = await db.Set<ResolutionIncident>().ToListAsync();
        Assert.Equal(2, incidents.Count);
        Assert.All(incidents, incident =>
        {
            Assert.Equal(ResolutionIncidentStatus.Resolved, incident.Status);
            Assert.Equal(proposal.Id, incident.ResolvedByResolutionId);
        });
    }

    private static PredictionMarketDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"resolution-corrections-{Guid.NewGuid():N}")
            .Options;
        return new PredictionMarketDbContext(options);
    }

    private static (Market Market, Outcome First, Outcome Second) CreateSettledMarket()
    {
        var market = Market.Create(
            Guid.NewGuid(), "corrected-market", "Corrected market", "Rules",
            MarketTemplate.ManualBinary, Now.AddHours(-4), Now.AddHours(-2), Now.AddHours(-5));
        var first = market.AddOutcome("first", "First", 5_000, 0);
        var second = market.AddOutcome("second", "Second", 5_000, 1);
        market.Schedule(Now.AddHours(-5));
        market.Open(Now.AddHours(-3));
        market.BeginClosing(Now.AddHours(-2));
        market.CompleteClosing(Now.AddHours(-2));
        market.BeginResolving(Now.AddHours(-2));
        market.BeginSettlement(Now.AddHours(-1));
        market.MarkSettled(Now.AddHours(-1));
        return (market, first, second);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
