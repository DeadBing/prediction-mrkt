using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class DisputeWorkflowServiceTests
{
    private static readonly DateTimeOffset ConfirmedAt =
        new(2026, 8, 12, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = ConfirmedAt.AddMinutes(1);

    [Fact]
    public async Task Safe_stop_accepts_a_timely_dispute_without_moving_its_bond_and_recovery_reserves_it_once()
    {
        await using var fixture = await Fixture.CreateAsync(Now);
        var safety = PredictionMarket.Domain.Safety.PlatformSafetyState.CreateOperational(Now);
        safety.StopForReconciliationDrift(fixture.Market.Id, ["test drift"], Now);
        fixture.Db.PlatformSafetyStates.Add(safety);
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.SubmitAsync();
        Assert.Equal(DisputeBondStatus.AwaitingDeposit, result.BondStatus);
        Assert.Equal(MarketDisputeStatus.PendingReview, result.Status);
        Assert.Equal(result, await fixture.SubmitAsync());
        Assert.Equal(0, fixture.UserWallet.ReservedAtoms);
        Assert.False(await fixture.Db.LedgerJournals.AnyAsync(x => x.Type == LedgerJournalType.DisputeBondReserve));
        var error = await Assert.ThrowsAsync<DisputeWorkflowException>(() => fixture.Service.DecideAsync(
            new(result.Id, fixture.Admin.Id, DisputeDecisionKind.Reject, "Reviewed official result")));
        Assert.Equal("platform_safe_stop", error.Code);

        await EfDisputeWorkflowService.ReserveDeferredBondsAsync(fixture.Db, Now.AddHours(2), default);
        await fixture.Db.SaveChangesAsync();
        await EfDisputeWorkflowService.ReserveDeferredBondsAsync(fixture.Db, Now.AddHours(2), default);
        Assert.Equal(60_000, fixture.UserWallet.ReservedAtoms);
        Assert.Single(await fixture.Db.LedgerJournals.Where(x => x.Type == LedgerJournalType.DisputeBondReserve).ToListAsync());
        Assert.Equal(DisputeBondStatus.Reserved, (await fixture.SubmitAsync()).BondStatus);
    }

    [Fact]
    public async Task Eligibility_uses_max_positive_outcome_quantity_for_exposure_and_bond()
    {
        await using var fixture = await Fixture.CreateAsync(Now);

        var result = await fixture.Service.GetEligibilityAsync(fixture.User.Id, fixture.Market.Id);

        Assert.True(result.IsEligible);
        Assert.Null(result.IneligibilityReason);
        Assert.Equal(fixture.Resolution.Id, result.ResolutionId);
        Assert.Equal(800, result.EligibleQuantityAtClose);
        Assert.Equal(6_000_000, result.ExposureAtomsAtClose);
        Assert.Equal(60_000, result.BondAtoms);
        Assert.Equal(1_000_000, result.AvailableAtoms);
        Assert.Equal(ConfirmedAt.AddMinutes(5), result.ChallengeEndsAt);
    }

    [Fact]
    public async Task Submit_reserves_bond_with_balanced_journal_and_scoped_outbox()
    {
        await using var fixture = await Fixture.CreateAsync(Now);

        var result = await fixture.SubmitAsync();

        Assert.Equal(MarketDisputeStatus.PendingReview, result.Status);
        Assert.Equal(DisputeBondStatus.Reserved, result.BondStatus);
        Assert.Equal(940_000, fixture.UserWallet.AvailableAtoms);
        Assert.Equal(60_000, fixture.UserWallet.ReservedAtoms);

        var journal = await fixture.Db.Set<LedgerJournal>().Include(x => x.Entries).SingleAsync();
        Assert.Equal(LedgerJournalType.DisputeBondReserve, journal.Type);
        Assert.Equal(0, journal.Entries.Sum(x => x.AmountAtoms));
        Assert.Contains(result.Id.ToString(), journal.Reference, StringComparison.Ordinal);

        var dispute = await fixture.Db.Set<MarketDispute>().SingleAsync();
        using var snapshot = JsonDocument.Parse(dispute.EligibilitySnapshotJson);
        Assert.Equal(fixture.Market.Id,
            snapshot.RootElement.GetProperty("marketId").GetGuid());
        Assert.Equal(2, snapshot.RootElement.GetProperty("positions").GetArrayLength());

        var outbox = await fixture.Db.Set<OutboxMessage>().ToListAsync();
        Assert.Equal(3, outbox.Count);
        var publicMessage = Assert.Single(outbox, x => x.Audience == OutboxAudience.PublicMarket);
        Assert.DoesNotContain("submittedByUserId", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("accountId", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("reason", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Submit_replays_same_client_request_without_a_second_reservation()
    {
        await using var fixture = await Fixture.CreateAsync(Now);

        var first = await fixture.SubmitAsync();
        var replay = await fixture.SubmitAsync();

        Assert.Equal(first, replay);
        Assert.Equal(1, await fixture.Db.Set<MarketDispute>().CountAsync());
        Assert.Equal(1, await fixture.Db.Set<LedgerJournal>()
            .CountAsync(x => x.Type == LedgerJournalType.DisputeBondReserve));
        Assert.Equal(60_000, fixture.UserWallet.ReservedAtoms);

        var conflict = await Assert.ThrowsAsync<DisputeWorkflowException>(() =>
            fixture.Service.SubmitAsync(fixture.Command with { Reason = "A materially different reason" }));
        Assert.Equal(DisputeWorkflowErrors.ClientRequestConflict, conflict.Code);

        var duplicate = await Assert.ThrowsAsync<DisputeWorkflowException>(() =>
            fixture.Service.SubmitAsync(fixture.Command with { ClientRequestId = Guid.NewGuid() }));
        Assert.Equal(DisputeWorkflowErrors.DisputeAlreadySubmitted, duplicate.Code);
    }

    [Fact]
    public async Task Blocked_user_is_ineligible_and_cannot_reserve_a_bond()
    {
        await using var fixture = await Fixture.CreateAsync(Now);
        fixture.User.Block(Now);
        await fixture.Db.SaveChangesAsync();

        var eligibility = await fixture.Service.GetEligibilityAsync(fixture.User.Id, fixture.Market.Id);
        var exception = await Assert.ThrowsAsync<DisputeWorkflowException>(fixture.SubmitAsync);

        Assert.False(eligibility.IsEligible);
        Assert.Equal(DisputeWorkflowErrors.UserBlocked, eligibility.IneligibilityReason);
        Assert.Equal(DisputeWorkflowErrors.UserBlocked, exception.Code);
        Assert.Equal(0, fixture.UserWallet.ReservedAtoms);
    }

    [Fact]
    public async Task Submit_rejects_the_exact_challenge_deadline_without_reserving_money()
    {
        await using var fixture = await Fixture.CreateAsync(ConfirmedAt.AddMinutes(5));

        var exception = await Assert.ThrowsAsync<DisputeWorkflowException>(fixture.SubmitAsync);

        Assert.Equal(DisputeWorkflowErrors.ChallengeWindowClosed, exception.Code);
        Assert.Equal(1_000_000, fixture.UserWallet.AvailableAtoms);
        Assert.Equal(0, fixture.UserWallet.ReservedAtoms);
        Assert.Empty(await fixture.Db.Set<MarketDispute>().ToListAsync());
        Assert.Empty(await fixture.Db.Set<LedgerJournal>().ToListAsync());
    }

    [Fact]
    public async Task Confirmed_correction_becomes_active_and_restarts_the_dispute_window()
    {
        var correctionConfirmedAt = ConfirmedAt.AddMinutes(4);
        await using var fixture = await Fixture.CreateAsync(ConfirmedAt.AddMinutes(6));
        var outcomes = await fixture.Db.Set<Outcome>().OrderBy(x => x.SortOrder).ToArrayAsync();
        var confirmingAdmin = TestAdmins.Platform($"confirm-{Guid.NewGuid():N}@example.test", "Confirming admin", ConfirmedAt.AddHours(-1));
        var incident = ResolutionIncident.OpenManually(
            fixture.Market.Id,
            fixture.Resolution.Id,
            fixture.Admin.Id,
            "Official source requires a corrected outcome",
            ConfirmedAt.AddMinutes(2));
        var correction = ResolutionCorrection.Propose(
            fixture.Market.Id,
            fixture.Resolution.Id,
            null,
            incident.Id,
            2,
            ResolutionCorrectionKind.Correction,
            ResolutionMethod.Manual,
            outcomes[1].Id,
            fixture.Admin.Id,
            "Official source requires a corrected outcome",
            "{\"source\":\"corrected-official\"}",
            "https://example.test/corrected-evidence",
            ConfirmedAt.AddMinutes(3));
        correction.AddPayout(outcomes[0].Id, 0);
        correction.AddPayout(outcomes[1].Id, MarketConstants.PayoutAtoms);
        fixture.Db.AddRange(confirmingAdmin, incident, correction);
        await fixture.Db.SaveChangesAsync();
        correction.Confirm(confirmingAdmin.Id, correctionConfirmedAt);
        incident.Resolve(correction.Id, correctionConfirmedAt);
        await fixture.Db.SaveChangesAsync();

        var eligibility = await fixture.Service.GetEligibilityAsync(fixture.User.Id, fixture.Market.Id);
        var submitted = await fixture.Service.SubmitAsync(fixture.Command with
        {
            ResolutionId = correction.Id,
            ClientRequestId = Guid.NewGuid()
        });

        Assert.True(eligibility.IsEligible);
        Assert.Equal(correction.Id, eligibility.ResolutionId);
        Assert.Equal(correctionConfirmedAt.AddMinutes(5), eligibility.ChallengeEndsAt);
        Assert.Equal(correction.Id, submitted.ResolutionId);
        var disputeModel = fixture.Db.Model.FindEntityType(typeof(MarketDispute))!;
        Assert.DoesNotContain(disputeModel.GetForeignKeys(), foreignKey =>
            foreignKey.Properties.Any(property => property.Name == nameof(MarketDispute.ResolutionId)));
        var stored = await fixture.Db.Set<MarketDispute>().SingleAsync();
        using var snapshot = JsonDocument.Parse(stored.EligibilitySnapshotJson);
        Assert.Equal(fixture.Resolution.Id,
            snapshot.RootElement.GetProperty("baselineResolutionId").GetGuid());
        await fixture.Service.DecideAsync(new DecideMarketDisputeCommand(
            submitted.Id,
            fixture.Admin.Id,
            DisputeDecisionKind.Accept,
            "The corrected publication still conflicts with official evidence"));
        var acceptedIncident = await fixture.Db.Set<ResolutionIncident>().SingleAsync(x =>
            x.Trigger == ResolutionIncidentTrigger.AcceptedDispute);
        Assert.Equal(fixture.Resolution.Id, acceptedIncident.BaselineResolutionId);
    }

    [Fact]
    public async Task Accept_releases_bond_and_opens_one_resolution_incident()
    {
        await using var fixture = await Fixture.CreateAsync(Now);
        var submitted = await fixture.SubmitAsync();

        var command = new DecideMarketDisputeCommand(
            submitted.Id,
            fixture.Admin.Id,
            DisputeDecisionKind.Accept,
            "Official evidence confirms a correction is required");
        var result = await fixture.Service.DecideAsync(command);
        var replay = await fixture.Service.DecideAsync(command);

        Assert.Equal(MarketDisputeStatus.Accepted, result.Status);
        Assert.Equal(result, replay);
        Assert.Equal(DisputeBondStatus.Released, result.BondStatus);
        Assert.Equal(1_000_000, fixture.UserWallet.AvailableAtoms);
        Assert.Equal(0, fixture.UserWallet.ReservedAtoms);
        var incident = await fixture.Db.Set<ResolutionIncident>().SingleAsync();
        Assert.Equal(ResolutionIncidentTrigger.AcceptedDispute, incident.Trigger);
        Assert.Equal(submitted.Id, incident.TriggerDisputeId);
        Assert.Equal(ResolutionIncidentStatus.Open, incident.Status);
        Assert.Equal(1, await fixture.Db.Set<LedgerJournal>()
            .CountAsync(x => x.Type == LedgerJournalType.DisputeBondRelease));
        Assert.Equal(1, await fixture.Db.Set<DisputeDecision>().CountAsync());
        foreach (var publicMessage in await fixture.Db.Set<OutboxMessage>().AsNoTracking()
                     .Where(x => x.Audience == OutboxAudience.PublicMarket).ToListAsync())
        {
            Assert.DoesNotContain("submittedByUserId", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("accountId", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("reason", publicMessage.PayloadJson, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Reject_forfeits_reserved_bond_to_treasury_with_balanced_journal()
    {
        await using var fixture = await Fixture.CreateAsync(Now);
        var submitted = await fixture.SubmitAsync();

        var command = new DecideMarketDisputeCommand(
            submitted.Id,
            fixture.Admin.Id,
            DisputeDecisionKind.Reject,
            "Submitted evidence does not contradict the final source");
        var result = await fixture.Service.DecideAsync(command);
        fixture.Db.Set<WalletAccount>().Add(WalletAccount.CreateSystem(
            WalletAccountKind.Treasury, "Secondary treasury", Now));
        await fixture.Db.SaveChangesAsync();
        var replay = await fixture.Service.DecideAsync(command);

        Assert.Equal(MarketDisputeStatus.Rejected, result.Status);
        Assert.Equal(result, replay);
        Assert.Equal(DisputeBondStatus.Forfeited, result.BondStatus);
        Assert.Equal(940_000, fixture.UserWallet.AvailableAtoms);
        Assert.Equal(0, fixture.UserWallet.ReservedAtoms);
        Assert.Equal(60_000, fixture.Treasury.AvailableAtoms);
        Assert.Empty(await fixture.Db.Set<ResolutionIncident>().ToListAsync());
        var journal = await fixture.Db.Set<LedgerJournal>().Include(x => x.Entries)
            .SingleAsync(x => x.Type == LedgerJournalType.DisputeBondForfeit);
        Assert.Equal(0, journal.Entries.Sum(x => x.AmountAtoms));
        Assert.Contains(journal.Entries, x =>
            x.AccountId == fixture.Treasury.Id && x.Bucket == LedgerBucket.Available && x.AmountAtoms == 60_000);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            PredictionMarketDbContext db,
            EfDisputeWorkflowService service,
            User user,
            PredictionMarket.Domain.Administration.AdminAccount admin,
            WalletAccount userWallet,
            WalletAccount treasury,
            Market market,
            MarketResolution resolution)
        {
            Db = db;
            Service = service;
            User = user;
            Admin = admin;
            UserWallet = userWallet;
            Treasury = treasury;
            Market = market;
            Resolution = resolution;
            Command = new SubmitMarketDisputeCommand(
                user.Id,
                market.Id,
                resolution.Id,
                Guid.NewGuid(),
                "The published outcome conflicts with the cited source");
        }

        public PredictionMarketDbContext Db { get; }
        public EfDisputeWorkflowService Service { get; }
        public User User { get; }
        public PredictionMarket.Domain.Administration.AdminAccount Admin { get; }
        public WalletAccount UserWallet { get; }
        public WalletAccount Treasury { get; }
        public Market Market { get; }
        public MarketResolution Resolution { get; }
        public SubmitMarketDisputeCommand Command { get; }

        public Task<MarketDisputeResult> SubmitAsync() => Service.SubmitAsync(Command);

        public static async Task<Fixture> CreateAsync(DateTimeOffset clockNow)
        {
            var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"dispute-workflow-{Guid.NewGuid():N}")
                .Options;
            var db = new PredictionMarketDbContext(options);
            var category = Category.Create("disputes", "Disputes");
            var predictionEvent = PredictionEvent.Create(
                category.Id,
                $"event-{Guid.NewGuid():N}",
                "Resolution event",
                null,
                ConfirmedAt.AddHours(-4));
            var market = Market.Create(
                predictionEvent.Id,
                $"market-{Guid.NewGuid():N}",
                "Resolution market",
                "Immutable public resolution rules",
                MarketTemplate.ManualBinary,
                ConfirmedAt.AddHours(-3),
                ConfirmedAt.AddHours(-1),
                ConfirmedAt.AddHours(-4));
            var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
            var no = market.AddOutcome("no", "No", 5_000, 1);
            market.Open(ConfirmedAt.AddHours(-2));
            market.BeginClosing(ConfirmedAt.AddHours(-1));
            market.CompleteClosing(ConfirmedAt.AddHours(-1));

            var user = User.Register(
                $"user-{Guid.NewGuid():N}@example.test",
                $"usr{Guid.NewGuid():N}"[..20],
                "Dispute user",
                ConfirmedAt.AddHours(-4));
            var admin = TestAdmins.Platform($"admin-{Guid.NewGuid():N}@example.test", "Dispute admin", ConfirmedAt.AddHours(-4));
            var userWallet = WalletAccount.CreateUser(user.Id, ConfirmedAt.AddHours(-4));
            userWallet.Credit(1_000_000, ConfirmedAt.AddHours(-3));
            var treasury = WalletAccount.CreateSystem(
                WalletAccountKind.Treasury,
                "Treasury",
                ConfirmedAt.AddHours(-4));
            var yesPosition = Position.Create(userWallet.Id, yes.Id);
            yesPosition.Acquire(600, 2_400_000);
            var noPosition = Position.Create(userWallet.Id, no.Id);
            noPosition.Acquire(200, 1_200_000);

            var resolution = MarketResolution.Propose(
                market.Id,
                ResolutionMethod.Manual,
                yes.Id,
                admin.Id,
                "{\"source\":\"official\"}",
                "https://example.test/evidence",
                ConfirmedAt.AddMinutes(-2));
            resolution.AddPayout(yes.Id, MarketConstants.PayoutAtoms);
            resolution.AddPayout(no.Id, 0);
            resolution.Confirm(ConfirmedAt);
            market.BeginResolving(ConfirmedAt);

            db.AddRange(category, predictionEvent, market, user, admin, userWallet, treasury,
                yesPosition, noPosition, resolution);
            await db.SaveChangesAsync();
            return new Fixture(db, new EfDisputeWorkflowService(db, new FixedTimeProvider(clockNow)),
                user, admin, userWallet, treasury, market, resolution);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
