using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Automatic_funding_is_idempotent_and_mode_switch_preserves_inventory_and_lmsr_configuration()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        var runtime = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["AutomaticMarketMaking:Enabled"] = "true" }).Build();
        var clock = new FixedTimeProvider(Now);
        await using var db = database.CreateDbContext();
        var admin = TestAdmins.Platform("automatic-control@example.test", "Automatic administrator", Now, true);
        var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Automatic test Treasury", Now);
        treasury.Credit(20_000_000, Now); db.AddRange(admin, treasury); await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, runtime);
        var controls = new EfAutomaticTradingControlService(db, commands, runtime, clock);
        var options = new AutomaticTradingOptions { TradingMode = "Automatic", AutomaticEnabled = true,
            CapitalAtoms = 10_000_000, GlobalRiskLimitAtoms = 10_000_000, CategoryRiskLimitAtoms = 10_000_000,
            DailyVolumeLimitAtoms = 10_000_000, MonthlyVolumeLimitAtoms = 100_000_000,
            DailyStopLossAtoms = 10_000_000, MonthlyStopLossAtoms = 10_000_000 };
        var overrides = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(options, AutomaticMarketPolicy.Json))!;
        var snapshot = await controls.SaveAsync(admin.Id, new(0, "Global", null, overrides, true, "Explicit Smart MM test authorization"));
        var funding = new AutomaticTradingFundingRequest(snapshot.Revision, Guid.NewGuid(), 4_000_000, 2_000_000, 200, "Fund isolated complete sets");
        await controls.FundAsync(admin.Id, seed.MarketId, funding);
        await controls.FundAsync(admin.Id, seed.MarketId, funding);
        db.ChangeTracker.Clear();
        var capital = await db.MarketMakerCapitals.SingleAsync(x => x.MarketId == seed.MarketId);
        Assert.Equal(4_000_000, capital.FundedAtoms);
        Assert.Equal(16_000_000, (await db.WalletAccounts.SingleAsync(x => x.Id == treasury.Id)).AvailableAtoms);
        Assert.Equal(200, (await db.MarketCollaterals.SingleAsync(x => x.MarketId == seed.MarketId)).OutstandingSets);
        Assert.Equal(2, await db.LedgerJournals.CountAsync(x => x.Reference.StartsWith("automatic:")));
        var bad = new AutomaticTradingSettingsRequest(snapshot.Revision, "Market", seed.MarketId,
            new Dictionary<string, JsonElement> { ["lmsrB"] = JsonSerializer.SerializeToElement(400) }, true, "Cannot reset funded LMSR state");
        await Assert.ThrowsAsync<DomainException>(() => controls.SaveAsync(admin.Id, bad));
        db.ChangeTracker.Clear();
        var switched = await controls.SaveAsync(admin.Id, bad with { Overrides = new Dictionary<string, JsonElement>
            { ["tradingMode"] = JsonSerializer.SerializeToElement("P2POnly") } });
        Assert.Equal("P2POnly", switched.Markets.Single(x => x.MarketId == seed.MarketId).TradingMode);
        Assert.Equal(400, await db.Positions.Where(x => x.AccountId == capital.AccountId).SumAsync(x => x.Quantity));
        Assert.Equal(200, (await db.AutomaticMarketStates.SingleAsync(x => x.MarketId == seed.MarketId)).B);
        await AssertBalancedJournalsAsync(db);
        var immutable = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM automatic_trading_settings_history"));
        Assert.Contains("append-only", immutable.MessageText);
        var rollback = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            db.Database.MigrateAsync("20261021202516_AutomaticMarketMakerValuations"));
        Assert.Contains("Cannot roll back SmartAutomaticTrading", rollback.MessageText);
        Assert.Equal(2, await db.AutomaticTradingSettingsHistories.CountAsync());
        Assert.Equal(400, await db.Positions.Where(x => x.AccountId == capital.AccountId).SumAsync(x => x.Quantity));
        var resumed = await controls.SaveAsync(admin.Id, bad with { ExpectedRevision = switched.Revision,
            Overrides = new Dictionary<string, JsonElement> { ["tradingMode"] = JsonSerializer.SerializeToElement("Automatic") } });
        var resumedMarket = resumed.Markets.Single(x => x.MarketId == seed.MarketId);
        Assert.Equal("Active", resumedMarket.MmStatus);
        Assert.DoesNotContain("automatic_disabled", resumedMarket.Blockers);
    }

    [Fact]
    public async Task Automatic_schema_upgrade_preserves_existing_order_reservation_and_financial_journals()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await using var db = database.CreateDbContext();
        var placed = await Service(db).PlaceAsync(new(seed.FirstWalletId, seed.MarketId, seed.YesOutcomeId,
            OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4000, 5, Guid.NewGuid()));
        var held = (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == placed.OrderId)).ReservedAtoms;
        var journalIds = await db.LedgerJournals.Select(x => x.Id).ToArrayAsync();
        await db.Database.MigrateAsync("20261021202516_AutomaticMarketMakerValuations");
        await db.Database.MigrateAsync(); db.ChangeTracker.Clear();
        var old = await db.Orders.SingleAsync(x => x.Id == placed.OrderId);
        Assert.Equal(held, old.ReservedAtoms); Assert.Null(old.FeeProfileId); Assert.Equal(OrderStatus.Open, old.Status);
        Assert.Empty(await db.AutomaticTradingProfiles.ToArrayAsync());
        Assert.Equal(journalIds.Order(), (await db.LedgerJournals.Select(x => x.Id).ToArrayAsync()).Order());
        Assert.Equal(held, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
        await AssertBalancedJournalsAsync(db);
    }
}
