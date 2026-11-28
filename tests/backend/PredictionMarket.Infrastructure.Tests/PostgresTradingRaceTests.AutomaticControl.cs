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
    public async Task Automatic_reported_costs_upgrade_and_corrections_preserve_financial_history()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync("20261104182518_SmartAutomaticTrading");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO automatic_trading_profiles ("ScopeKey","Scope","OverridesJson","Revision","UpdatedAt")
            VALUES ('Global','Global',jsonb_build_object(),1,now())
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(0, (await db.AutomaticTradingProfiles.SingleAsync()).OtherCostsAtoms);
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        var service = new EfAutomaticTradingControlService(db, new EfOrderCommandService(db, new(), clock, MakerRuntime), MakerRuntime, clock);
        var request = new AutomaticTradingSettingsRequest(1, "Market", seed.MarketId, SmartOverrides(new { }), false,
            "Record actual external market costs", 12345);
        var snapshot = await service.SaveAsync(seed.AdminId, request);
        var m = snapshot.Markets.Single(x => x.MarketId == seed.MarketId);
        Assert.Equal(12345, m.OtherCostsAtoms);
        Assert.Equal(m.RealizedPnlAtoms + m.FeesEarnedAtoms - 12345, m.NetCompanyPnlAtoms);
        Assert.Equal(Math.Min(m.ResultYesAtoms, m.ResultNoAtoms) + m.FeesEarnedAtoms - 12345, m.WorstCaseCompanyPnlAtoms);
        var kept = await service.SaveAsync(seed.AdminId, request with { ExpectedRevision = snapshot.Revision, OtherCostsAtoms = null });
        Assert.Equal(12345, kept.Markets.Single(x => x.MarketId == seed.MarketId).OtherCostsAtoms);
        await service.SaveAsync(seed.AdminId, request with { ExpectedRevision = kept.Revision, OtherCostsAtoms = 0 });
        Assert.Equal(2, await db.AutomaticTradingSettingsHistories.CountAsync(h => h.ScopeKey.StartsWith("MarketCosts:")));
        var rollback = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.MigrateAsync("20261104182518_SmartAutomaticTrading"));
        Assert.Contains("audited financial history", rollback.MessageText);
    }

    [Fact]
    public async Task Automatic_settings_keep_classic_quotes_until_market_leaves_classic()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var configured = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.Equal(12, configured.QuotesPlaced);

        var service = new EfAutomaticTradingControlService(db, new EfOrderCommandService(db, new(), clock, MakerRuntime), MakerRuntime, clock);
        var before = await service.GetAsync(seed.AdminId);
        Assert.Equal("ClassicMm", before.Markets.Single(m => m.MarketId == seed.MarketId).TradingMode);
        var ids = await db.Orders.AsNoTracking().Where(o => o.MarketId == seed.MarketId && o.Source == OrderSource.MarketMaker && o.Status == OrderStatus.Open).Select(o => o.Id).ToArrayAsync();
        Assert.Equal(12, ids.Length);
        var after = await service.SaveAsync(seed.AdminId, new(before.Revision, "Global", null, SmartOverrides(new { evaluationWindowSeconds = 1200 }), false, "Adjust Smart liquidity observation window only"));
        Assert.Equal("ClassicMm", after.Markets.Single(m => m.MarketId == seed.MarketId).TradingMode);
        Assert.Equal(12, await db.Orders.CountAsync(o => ids.Contains(o.Id) && o.Status == OrderStatus.Open));
        var command = new EfOrderCommandService(db, new(), clock, MakerRuntime);
        var traded = await command.PlaceAsync(SmartBuy(seed, 1) with { LimitPriceAtoms = 5100 });
        Assert.Equal(1, traded.FilledQuantity);
        var history = await service.HistoryAsync(seed.AdminId, seed.MarketId, "ClassicMM", 0, 20);
        Assert.Equal(traded.Fills.Single().FillId, Assert.Single(history.Items).FillId);
        Assert.Null(history.Items[0].RiskBeforeAtoms);
        Assert.Empty((await service.HistoryAsync(seed.AdminId, seed.MarketId, "SmartMM", 0, 20)).Items);
        await service.SaveAsync(seed.AdminId, new(after.Revision, "Market", seed.MarketId,
            SmartOverrides(new { tradingMode = "P2POnly" }), false, "Switch Classic market to participants"));
        Assert.False(await db.Orders.AnyAsync(o => ids.Contains(o.Id) && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)));
        Assert.False(await db.AutomaticMarketStates.AnyAsync(s => s.MarketId == seed.MarketId));
        var controls = new EfAutomaticTradingControlService(db, new EfOrderCommandService(db, new(), clock, SmartRuntime), SmartRuntime, clock);
        var settings = await controls.GetAsync(seed.AdminId);
        await controls.SaveAsync(seed.AdminId, new(settings.Revision, "Market", seed.MarketId,
            SmartOverrides(new { tradingMode = "Automatic", automaticEnabled = true }), true, "Reuse previously approved Classic collateral"));
        var initialState = await db.AutomaticMarketStates.AsNoTracking().SingleAsync(s => s.MarketId == seed.MarketId);
        Assert.Equal("Active", initialState.Status);
        Assert.Equal((seed.YesId, seed.NoId), (initialState.YesOutcomeId, initialState.NoOutcomeId));
        Assert.Equal(0, initialState.Revision);
    }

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
        var activate = new AutomaticTradingSettingsRequest(0, "Global", null, overrides, true, "Explicit Smart MM test authorization");
        var unfunded = await Assert.ThrowsAsync<DomainException>(() => controls.SaveAsync(admin.Id, activate));
        Assert.Equal("automatic_capital_required", unfunded.Message);
        db.ChangeTracker.Clear();
        var prepared = await controls.SaveAsync(admin.Id, activate with { Overrides = new Dictionary<string, JsonElement>(overrides)
            { ["tradingMode"] = JsonSerializer.SerializeToElement("P2POnly") } });
        var funding = new AutomaticTradingFundingRequest(prepared.Revision, Guid.NewGuid(), 4_000_000, 2_000_000, 200, "Fund isolated complete sets");
        await controls.FundAsync(admin.Id, seed.MarketId, funding);
        await controls.FundAsync(admin.Id, seed.MarketId, funding);
        var snapshot = await controls.SaveAsync(admin.Id, activate with { ExpectedRevision = prepared.Revision });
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
        await db.Database.MigrateAsync();
        Assert.Equal(3, await db.AutomaticTradingSettingsHistories.CountAsync());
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
        await using var oldWriter = TradingFeeTestModel.OpenPreReceiptWriter(db);
        var command = new PlaceOrderCommand(seed.FirstWalletId, seed.MarketId, seed.YesOutcomeId,
            OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4000, 5, Guid.NewGuid());
        var placed = await Service(oldWriter).PlaceAsync(command);
        var held = (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == placed.OrderId)).ReservedAtoms;
        var journalIds = await db.LedgerJournals.Select(x => x.Id).ToArrayAsync();
        await db.Database.MigrateAsync("20261021202516_AutomaticMarketMakerValuations");
        await db.Database.MigrateAsync(); db.ChangeTracker.Clear();
        var old = await db.Orders.SingleAsync(x => x.Id == placed.OrderId);
        Assert.Equal(held, old.ReservedAtoms); Assert.Null(old.FeeProfileId); Assert.Equal(OrderStatus.Open, old.Status);
        Assert.Null(old.PlacementStatus);
        var replay = await Service(db).PlaceAsync(command);
        Assert.Equal((placed.OrderId, placed.Status, placed.RemainingQuantity), (replay.OrderId, replay.Status, replay.RemainingQuantity));
        Assert.Empty(await db.AutomaticTradingProfiles.ToArrayAsync());
        Assert.Equal(journalIds.Order(), (await db.LedgerJournals.Select(x => x.Id).ToArrayAsync()).Order());
        Assert.Equal(held, (await db.WalletAccounts.SingleAsync(x => x.Id == seed.FirstWalletId)).ReservedAtoms);
        await AssertBalancedJournalsAsync(db);
    }
}
