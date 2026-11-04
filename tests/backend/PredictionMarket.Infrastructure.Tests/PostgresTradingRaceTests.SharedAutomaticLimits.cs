using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Funded_smart_budget_limits_classic_quote_risk_and_additional_classic_funding()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var classic = await SeedMakerAsync(database, clock);
        var smart = await SeedSmartAsync(database, clock);
        await using var db = database.CreateDbContext();
        var commands = new EfOrderCommandService(db, new(), clock, SmartRuntime);
        var control = new EfAutomaticTradingControlService(db, commands, SmartRuntime, clock);
        await control.SaveAsync(smart.AdminId, new(1, "Market", classic.MarketId,
            SmartOverrides(new { tradingMode = "ClassicMm" }), false, "Keep original Classic execution"));
        await control.SaveAsync(smart.AdminId, new(2, "Global", null, SmartOverrides(new
        {
            tradingMode = "Automatic", automaticEnabled = true, capitalAtoms = 6_500_000,
            globalRiskLimitAtoms = 100
        }), true, "Reduce shared company exposure ceiling"));

        var refreshed = await Maker(db, clock).ConfigureMarketAsync(classic.MarketId, MakerSettings(classic.AccountId), classic.AdminId);
        Assert.True(refreshed.Refreshed);
        Assert.False(await db.Orders.AnyAsync(x => x.MarketId == classic.MarketId && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        var capitalService = new EfMarketMakerCapitalService(db, new EfOrderCommandService(db, new(), clock, MakerRuntime), MakerRuntime, clock);
        var proposal = await capitalService.ProposeAsync(classic.MarketId, classic.AdminId,
            new MarketMakerCapitalRequest(Guid.NewGuid(), 1_600_000, 600_000, 0, 200, 3, 100, 10, 400_000, 100,
                "Cannot exceed Smart shared budget", FixtureFairValue(classic.YesId, classic.NoId, Now)));
        var error = await Assert.ThrowsAsync<DomainException>(() => capitalService.ConfirmAsync(classic.MarketId, proposal.Id, classic.ApproverId));
        Assert.Equal("mm_capital_limit_exceeded", error.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(1_500_000, (await db.MarketMakerCapitals.SingleAsync(x => x.MarketId == classic.MarketId)).FundedAtoms);
        Assert.Equal(5_000_000, (await db.MarketMakerCapitals.SingleAsync(x => x.MarketId == smart.MarketId)).FundedAtoms);
        await AssertBalancedJournalsAsync(db);
    }
}
