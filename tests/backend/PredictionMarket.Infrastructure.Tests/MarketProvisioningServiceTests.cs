using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketProvisioningServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_atomically_creates_backed_complete_sets_and_is_idempotent(bool open)
    {
        await using var db = CreateDb();
        var marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now);
        marketMaker.Credit(2_000_000, Now);
        var market = CreateMarket();
        db.WalletAccounts.Add(marketMaker);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var first = open ? await service.OpenAsync(market.Id) : await service.ScheduleAsync(market.Id);
        var second = open ? await service.OpenAsync(market.Id) : await service.ScheduleAsync(market.Id);

        Assert.False(first.AlreadyApplied);
        Assert.True(second.AlreadyApplied);
        Assert.Equal(open ? MarketStatus.Open : MarketStatus.Scheduled, first.Status);
        Assert.Equal(first.Status, second.Status);
        Assert.Equal(marketMaker.Id, first.SystemAccountId);
        Assert.Equal(50, first.CompleteSets);
        Assert.Equal(500_000, first.CollateralAtoms);

        var collateral = Assert.Single(await db.MarketCollaterals.ToListAsync());
        Assert.Equal(50, collateral.OutstandingSets);
        Assert.Equal(500_000, collateral.LockedAtoms);
        var collateralWallet = await db.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
        Assert.Equal(WalletAccountKind.MarketCollateral, collateralWallet.Kind);
        Assert.Equal(collateral.LockedAtoms, collateralWallet.AvailableAtoms);
        Assert.Equal(0, collateralWallet.ReservedAtoms);
        Assert.Equal(1_500_000, marketMaker.AvailableAtoms);

        var outcomes = market.Outcomes.OrderBy(x => x.SortOrder).ToArray();
        var positions = await db.Positions.OrderBy(x => x.OutcomeId).ToListAsync();
        Assert.Equal(outcomes.Length, positions.Count);
        Assert.All(outcomes, outcome =>
        {
            var position = Assert.Single(positions, x => x.OutcomeId == outcome.Id);
            Assert.Equal(marketMaker.Id, position.AccountId);
            Assert.Equal(50, position.Quantity);
            Assert.Equal(0, position.ReservedQuantity);
        });
        Assert.Equal(outcomes.Length, await db.PositionMovements.CountAsync());

        var config = Assert.Single(await db.MarketMakerConfigs.ToListAsync());
        Assert.Equal(marketMaker.Id, config.SystemAccountId);
        Assert.False(config.Enabled);
        Assert.False(config.KillSwitch);
        Assert.Single(await db.MarketMakerStates.ToListAsync());
        var journal = Assert.Single(await db.LedgerJournals.Include(x => x.Entries).ToListAsync());
        Assert.Equal(LedgerJournalType.Split, journal.Type);
        Assert.Equal(0, journal.Entries.Sum(x => x.AmountAtoms));
        Assert.Equal(2, journal.Entries.Count);
        var lifecycleEvent = Assert.Single(await db.OutboxMessages.ToListAsync());
        using var payload = JsonDocument.Parse(lifecycleEvent.PayloadJson);
        Assert.Equal("market.lifecycle-changed", lifecycleEvent.Type);
        Assert.Equal(["marketId", "status", "action", "systemAccountId", "completeSets", "collateralAtoms"],
            payload.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(market.Id, payload.RootElement.GetProperty("marketId").GetGuid());
        Assert.Equal(open ? "Open" : "Scheduled", payload.RootElement.GetProperty("status").GetString());
        Assert.False(payload.RootElement.TryGetProperty("MarketId", out _));
    }

    [Fact]
    public async Task Insufficient_mm_funds_leave_draft_without_partial_supply_or_collateral()
    {
        await using var db = CreateDb();
        var marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "Underfunded MM", Now);
        marketMaker.Credit(499_999, Now);
        var market = CreateMarket();
        db.WalletAccounts.Add(marketMaker);
        db.Markets.Add(market);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<DomainException>(() => CreateService(db).ScheduleAsync(market.Id));

        Assert.Equal(MarketStatus.Draft, market.Status);
        Assert.Equal(499_999, marketMaker.AvailableAtoms);
        Assert.Empty(await db.MarketCollaterals.ToListAsync());
        Assert.Empty(await db.Positions.ToListAsync());
        Assert.Empty(await db.PositionMovements.ToListAsync());
        Assert.Empty(await db.MarketMakerConfigs.ToListAsync());
        Assert.Empty(await db.MarketMakerStates.ToListAsync());
        Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    [Fact]
    public async Task Platform_safe_stop_blocks_new_market_provisioning_without_partial_exposure()
    {
        await using var db = CreateDb();
        var marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now);
        marketMaker.Credit(2_000_000, Now);
        var market = CreateMarket();
        var safety = PlatformSafetyState.CreateOperational(Now);
        safety.StopForReconciliationDrift(Guid.NewGuid(), ["Collateral differs."], Now);
        db.AddRange(marketMaker, market, safety);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<DomainException>(() => CreateService(db).ScheduleAsync(market.Id));

        Assert.Equal(MarketStatus.Draft, market.Status);
        Assert.Equal(2_000_000, marketMaker.AvailableAtoms);
        Assert.Empty(await db.MarketCollaterals.ToListAsync());
        Assert.Empty(await db.Positions.ToListAsync());
        Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hourly_zero_inventory_is_a_valid_idempotent_provisioning_state(bool open)
    {
        await using var db = CreateDb();
        var marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", Now);
        marketMaker.Credit(2_000_000, Now);
        var market = CreateMarket();
        market.Schedule(Now);
        var collateralWallet = WalletAccount.CreateSystem(
            WalletAccountKind.MarketCollateral, $"Hourly collateral {market.Id}", Now);
        var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
        db.AddRange(
            marketMaker,
            market,
            collateralWallet,
            collateral,
            MarketMakerConfig.Create(market.Id, marketMaker.Id, Now),
            MarketMakerState.Create(market.Id, Now));
        await db.SaveChangesAsync();

        var result = open
            ? await CreateService(db).OpenAsync(market.Id)
            : await CreateService(db).ScheduleAsync(market.Id);

        Assert.Equal(open ? MarketStatus.Open : MarketStatus.Scheduled, result.Status);
        Assert.Equal(!open, result.AlreadyApplied);
        Assert.Equal(0, result.CompleteSets);
        Assert.Equal(0, result.CollateralAtoms);
        Assert.Equal(0, collateral.OutstandingSets);
        Assert.Equal(0, collateral.LockedAtoms);
        Assert.Equal(0, collateralWallet.AvailableAtoms);
        Assert.Empty(await db.Positions.ToListAsync());
        Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    private static PredictionMarketDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"provisioning-{Guid.NewGuid():N}").Options;
        return new PredictionMarketDbContext(options);
    }

    private static EfMarketProvisioningService CreateService(PredictionMarketDbContext db)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketProvisioning:CompleteSets"] = "50"
        }).Build();
        return new EfMarketProvisioningService(db, configuration, new FixedTimeProvider(Now));
    }

    private static Market CreateMarket()
    {
        var market = Market.Create(Guid.NewGuid(), $"market-{Guid.NewGuid():N}", "Admin market", "Immutable rules",
            MarketTemplate.MutuallyExclusive, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        market.AddOutcome("earth", "Earth", 4_000, 0);
        market.AddOutcome("moon", "Moon", 3_500, 1);
        market.AddOutcome("orbit", "Orbit", 2_500, 2);
        return market;
    }

    private static readonly DateTimeOffset Now = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
