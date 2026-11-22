using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Mm_capital_legacy_quotes_without_approval_cannot_trade_and_worker_cleans_them()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false);
        await using var db = database.CreateDbContext();
        var position = await db.Positions.SingleAsync(x => x.AccountId == seed.AccountId && x.OutcomeId == seed.YesId);
        position.Reserve(1);
        db.Orders.Add(Order.Create(seed.AccountId, seed.MarketId, seed.YesId, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.MarketMaker, 5_100, 1, Guid.NewGuid(), 1, Now));
        await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal("mm_capital_approval_required", (await Assert.ThrowsAsync<DomainException>(() => commands.PlaceAsync(
            new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
                OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5_100, 1, Guid.NewGuid())))).Message);
        Assert.Empty(await db.Fills.ToListAsync());
        Assert.Equal(MarketStatus.Suspended, (await db.Markets.SingleAsync()).Status);
        await Maker(db, clock).RefreshConfiguredMarketsAsync(10);
        Assert.Equal(OrderStatus.Cancelled, (await db.Orders.SingleAsync()).Status);
        Assert.Equal(0, (await db.Positions.SingleAsync(x => x.Id == position.Id)).ReservedQuantity);
    }

    private static EfMarketMakerCapitalService CapitalService(PredictionMarketDbContext db, TimeProvider clock, IConfiguration? runtime = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, runtime ?? MakerRuntime), runtime ?? MakerRuntime, clock);
    private static MarketMakerCapitalRequest CapitalRequest(long loss = 600_000, long sets = 50) =>
        new(Guid.NewGuid(), 1_500_000, loss, sets, 200, 3, 100, 10, 400_000, 100, "Approved isolated pilot budget");

    [Fact]
    public async Task Mm_capital_upgrade_preserves_legacy_supply_orders_and_audit_and_rollback_fails_closed()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync("20260908141357_WhiteLabelOwner");
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, legacySchema: true);
        Guid positionId;
        Guid[] journals;
        await using (var old = database.CreateDbContext(legacySchema: true))
        {
            var position = await old.Positions.SingleAsync(x => x.AccountId == seed.AccountId && x.OutcomeId == seed.YesId);
            position.Reserve(2); positionId = position.Id;
            var legacy = Order.Create(seed.AccountId, seed.MarketId, seed.YesId, OrderSide.Sell,
                OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 5_100, 2, Guid.NewGuid(), 1, Now);
            old.Orders.Add(legacy); await old.SaveChangesAsync();
            journals = await old.LedgerJournals.Select(x => x.Id).ToArrayAsync();
        }
        await db.Database.MigrateAsync();
        (await db.AdminAccounts.SingleAsync(x => x.Id == seed.AdminId)).PromoteToSuperAdmin(Now);
        (await db.AdminAccounts.SingleAsync(x => x.Id == seed.ApproverId)).PromoteToSuperAdmin(Now);
        await db.SaveChangesAsync();
        Assert.Empty(await db.MarketMakerCapitals.ToListAsync());
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(50, (await db.Positions.AsNoTracking().SingleAsync(x => x.Id == positionId)).Quantity);
        var service = CapitalService(db, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with
            { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) });
        await service.ConfirmAsync(seed.MarketId, proposal.Id, seed.ApproverId);
        db.ChangeTracker.Clear();
        Assert.Equal(OrderStatus.Cancelled, (await db.Orders.SingleAsync()).Status);
        Assert.Equal(50, (await db.Positions.SingleAsync(x => x.Id == positionId)).Quantity);
        Assert.Equal(0, (await db.Positions.SingleAsync(x => x.Id == positionId)).ReservedQuantity);
        Assert.Equal(journals.Length, await db.LedgerJournals.CountAsync(x => journals.Contains(x.Id)));
        Assert.NotEqual(seed.AccountId, (await db.MarketMakerCapitals.SingleAsync()).AccountId);
        Assert.Equal(100, (await db.MarketCollaterals.SingleAsync()).OutstandingSets);
        var rollback = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync("20260908141357_WhiteLabelOwner"));
        Assert.Contains("Cannot roll back MarketMakingControl", rollback.MessageText);
        Assert.Contains("accounting or approval history exists", rollback.MessageText);
        Assert.Contains("20261009095628_MarketMakingControl", await db.Database.GetAppliedMigrationsAsync());
        Assert.Single(await db.MarketMakerCapitals.ToListAsync());
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_capital_requires_super_admin_exact_pending_version_and_idempotent_self_confirmation()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false);
        await using var db = database.CreateDbContext();
        var service = CapitalService(db, clock);
        var request = CapitalRequest() with { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) };
        var proposed = await service.ProposeAsync(seed.MarketId, seed.AdminId, request);
        Assert.Equal(proposed.Id, (await service.ProposeAsync(seed.MarketId, seed.AdminId, request)).Id);
        await Assert.ThrowsAsync<DomainException>(() => service.ProposeAsync(seed.MarketId, seed.AdminId, request with { CapitalAtoms = 2_000_000 }));
        var plainAdmin = await db.AdminAccounts.SingleAsync(x => x.Id == seed.ApproverId);
        db.Entry(plainAdmin).Property(x => x.IsSuperAdmin).CurrentValue = false;
        await db.SaveChangesAsync();
        Assert.Equal("mm_super_admin_required", (await Assert.ThrowsAsync<DomainException>(() =>
            service.ConfirmAsync(seed.MarketId, proposed.Id, seed.ApproverId))).Message);
        var replacement = await service.ProposeAsync(seed.MarketId, seed.AdminId, request with { Id = Guid.NewGuid(), Reason = "Replace the exact proposal" });
        Assert.Equal("mm_capital_proposal_stale", (await Assert.ThrowsAsync<DomainException>(() =>
            service.ConfirmAsync(seed.MarketId, proposed.Id, seed.AdminId))).Message);
        await using var secondDb = database.CreateDbContext();
        await Task.WhenAll(service.ConfirmAsync(seed.MarketId, replacement.Id, seed.AdminId),
            CapitalService(secondDb, clock).ConfirmAsync(seed.MarketId, replacement.Id, seed.AdminId)).WaitAsync(TimeSpan.FromSeconds(20));
        db.ChangeTracker.Clear();
        var snapshot = await service.GetAsync(seed.MarketId);
        Assert.Null(snapshot.PendingProposal);
        Assert.Equal(1, snapshot.Capital!.Revision);
        Assert.Equal(1_500_000, snapshot.Capital.FundedAtoms);
        Assert.Equal(0, snapshot.Capital.Risk.WorstLossAtoms);
        Assert.False((await db.MarketMakerConfigs.SingleAsync()).Enabled);
        Assert.Equal(1, await db.LedgerJournals.CountAsync(x => x.IdempotencyKey == $"mm-capital:fund:{replacement.Id}"));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(x => x.Type == "admin.mm-capital-confirmed"));
        Assert.Equal(seed.AdminId, (await db.MarketMakerCapitalProposals.SingleAsync(x => x.Id == replacement.Id)).ConfirmedBy);
        await Assert.ThrowsAsync<DomainException>(() => Maker(db, clock).ConfigureMarketAsync(seed.MarketId,
            MakerSettings(snapshot.Capital.AccountId) with { QuoteSize = 99 }, seed.AdminId));
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_capital_concurrent_market_approvals_cannot_oversubscribe_pilot_limit()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var first = await SeedMakerAsync(database, clock, approveCapital: false);
        var second = await SeedMakerAsync(database, clock, approveCapital: false);
        var runtime = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["MarketMaker:Enabled"] = "true", ["MarketMaker:MaxPilotLossAtoms"] = "600000" }).Build();
        await using var firstDb = database.CreateDbContext();
        await using var secondDb = database.CreateDbContext();
        var firstService = CapitalService(firstDb, clock, runtime);
        var secondService = CapitalService(secondDb, clock, runtime);
        var a = await firstService.ProposeAsync(first.MarketId, first.AdminId, CapitalRequest(500_000) with
            { FairValue = FixtureFairValue(first.YesId, first.NoId, clock.GetUtcNow()) });
        var b = await secondService.ProposeAsync(second.MarketId, second.AdminId, CapitalRequest(500_000) with
            { FairValue = FixtureFairValue(second.YesId, second.NoId, clock.GetUtcNow()) });
        async Task<string?> Confirm(EfMarketMakerCapitalService service, MakerMarket seed, Guid id)
        {
            try { await service.ConfirmAsync(seed.MarketId, id, seed.ApproverId); return null; }
            catch (DomainException exception) { return exception.Message; }
        }
        var results = await Task.WhenAll(Confirm(firstService, first, a.Id), Confirm(secondService, second, b.Id)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(results, x => x is null);
        Assert.Single(results, x => x == "mm_capital_pilot_limit_exceeded");
        firstDb.ChangeTracker.Clear();
        Assert.Equal(500_000, (await firstService.GetAsync(first.MarketId)).PilotUsedRiskAtoms);
        Assert.Equal(1_500_000, (await firstDb.WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury)).AvailableAtoms);
        Assert.Single(await firstDb.MarketMakerCapitals.ToListAsync());
        Assert.Equal(1, await firstDb.MarketMakerCapitalProposals.CountAsync(x => x.ConfirmedAt != null));
        await AssertBalancedJournalsAsync(firstDb);
    }

    [Fact]
    public async Task Mm_capital_clips_quotes_rejects_bypasses_and_keeps_existing_exposure_when_limit_is_lowered()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var service = CapitalService(db, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest(50_000, 0) with { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) });
        await service.ConfirmAsync(seed.MarketId, proposal.Id, seed.ApproverId);
        var start = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(start.Refreshed, start.Error);
        Assert.InRange(start.QuotesPlaced, 1, 11);
        var snapshot = await service.GetAsync(seed.MarketId);
        Assert.InRange(snapshot.Capital!.Risk.WorstLossAtoms, 1, 50_000);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        var attempted = new PlaceOrderCommand(seed.AccountId, seed.MarketId, seed.YesId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 4_900, 100, Guid.NewGuid());
        Assert.Equal("mm_capital_risk_limit", (await Assert.ThrowsAsync<DomainException>(() => commands.PlaceAsync(attempted))).Message);
        Assert.Equal("mm_capital_account_mismatch", (await Assert.ThrowsAsync<DomainException>(() => commands.PlaceAsync(
            attempted with { Source = OrderSource.Limit, Quantity = 1, ClientOrderId = Guid.NewGuid() }))).Message);
        Assert.False(await db.Orders.AnyAsync(x => x.ClientOrderId == attempted.ClientOrderId));
        var ask = await db.Orders.AsNoTracking().FirstAsync(x => x.Source == OrderSource.MarketMaker && x.Side == OrderSide.Sell && x.Status == OrderStatus.Open);
        var purchase = await commands.PlaceAsync(new PlaceOrderCommand(seed.ParticipantAccountId, seed.MarketId, ask.OutcomeId,
            OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, ask.LimitPriceAtoms, 1, Guid.NewGuid()));
        Assert.Equal(1, purchase.FilledQuantity);
        var lower = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest(0, 0) with
            { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) });
        await service.ConfirmAsync(seed.MarketId, lower.Id, seed.ApproverId);
        db.ChangeTracker.Clear();
        snapshot = await service.GetAsync(seed.MarketId);
        Assert.InRange(snapshot.Capital!.Risk.WorstLossAtoms, 1, 50_000);
        Assert.Equal(snapshot.Capital.Risk.WorstLossAtoms, snapshot.Capital.ReservedRiskAtoms);
        Assert.Equal(1_500_000, snapshot.Capital.FundedAtoms);
        Assert.False((await db.MarketMakerConfigs.SingleAsync()).Enabled);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        var restarted = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(restarted.Refreshed, restarted.Error);
        Assert.False(restarted.Halted);
        var resumed = (await service.GetAsync(seed.MarketId)).Capital!;
        Assert.True(resumed.Risk.WorstLossAtoms <= snapshot.Capital.Risk.WorstLossAtoms);
        Assert.Equal(snapshot.Capital.FundedAtoms, resumed.FundedAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Theory]
    [InlineData("safe-stop")]
    [InlineData("cutoff")]
    [InlineData("runtime-off")]
    [InlineData("treasury")]
    public async Task Mm_capital_funding_rechecks_runtime_time_safety_and_treasury_without_partial_writes(string scenario)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false);
        await using var db = database.CreateDbContext();
        var service = CapitalService(db, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with
            { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) });
        if (scenario == "cutoff") clock.SetUtcNow(Now.AddHours(1));
        if (scenario == "runtime-off") service = CapitalService(db, clock, new ConfigurationBuilder().Build());
        if (scenario == "safe-stop")
        {
            var safety = await db.PlatformSafetyStates.SingleAsync();
            safety.StopForReconciliationDrift(seed.MarketId, ["test stop"], Now);
        }
        if (scenario == "treasury") (await db.WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury)).Debit(1_500_000, Now);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => service.ConfirmAsync(seed.MarketId, proposal.Id, seed.ApproverId));
        db.ChangeTracker.Clear();
        Assert.Empty(await db.MarketMakerCapitals.ToListAsync());
        Assert.Null((await db.MarketMakerCapitalProposals.SingleAsync()).ConfirmedAt);
        Assert.False(await db.WalletAccounts.AnyAsync(x => x.Kind == WalletAccountKind.MarketMakerRisk));
        Assert.False(await db.LedgerJournals.AnyAsync(x => x.IdempotencyKey.StartsWith("mm-capital:")));
    }
}
