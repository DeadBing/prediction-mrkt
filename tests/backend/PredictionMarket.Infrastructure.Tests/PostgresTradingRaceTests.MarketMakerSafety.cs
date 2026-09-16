using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Theory]
    [InlineData(14999, "normal", 1)]
    [InlineData(15000, "normal", 0)]
    [InlineData(15001, "normal", 0)]
    [InlineData(30000, "normal", 0)]
    [InlineData(0, "missing", 0)]
    [InlineData(0, "future", 0)]
    [InlineData(30000, "renewed-heartbeat", 0)]
    public async Task Mm_lease_excludes_stale_quotes_and_preserves_cleanup(int ageMs, string heartbeat, long filled)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        Assert.True((await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        clock.SetUtcNow(Now.AddMilliseconds(ageMs));
        db.ChangeTracker.Clear();
        var state = await db.MarketMakerStates.SingleAsync();
        if (heartbeat == "missing") db.MarketMakerStates.Remove(state);
        if (heartbeat == "future") state.RecordSuccess(0, clock.GetUtcNow().AddMilliseconds(1));
        if (heartbeat == "renewed-heartbeat") state.RecordSuccess(0, clock.GetUtcNow());
        await db.SaveChangesAsync();
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        var result = await commands.PlaceAsync(MakerTaker(seed));
        Assert.Equal(filled, result.FilledQuantity);
        Assert.Equal(filled, await db.Fills.SumAsync(x => x.Quantity));
        await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId) with { Enabled = false, Reason = null }, seed.AdminId);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
        Assert.Equal(0, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == seed.AccountId)).ReservedAtoms);
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_lease_is_rechecked_after_waiting_for_a_wallet_lock()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var setup = database.CreateDbContext();
        Assert.True((await Maker(setup, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId)).Refreshed);
        await using var blocker = database.CreateDbContext();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.WalletAccounts.FromSqlInterpolated($"SELECT * FROM wallet_accounts WHERE \"Id\" = {seed.AccountId} FOR UPDATE").SingleAsync();
        await using var takerDb = database.CreateDbContext("mm-lease-wait");
        var task = new EfOrderCommandService(takerDb, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(MakerTaker(seed));
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-lease-wait", "Lock", null));
            clock.SetUtcNow(Now.AddSeconds(15));
        }
        finally { await tx.RollbackAsync(); }
        Assert.Equal(0, (await task.WaitAsync(TimeSpan.FromSeconds(20))).FilledQuantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mm_single_token_book_and_blocked_owner_cannot_change_approved_value(bool blocked)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal(1, (await commands.PlaceAsync(MakerTaker(seed))).FilledQuantity);
        await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId) with { Enabled = false }, seed.AdminId);
        await commands.PlaceAsync(MakerTaker(seed) with { TimeInForce = OrderTimeInForce.GoodTillCancelled, Source = OrderSource.Limit, LimitPriceAtoms = 100 });
        await commands.PlaceAsync(MakerTaker(seed) with { TimeInForce = OrderTimeInForce.GoodTillCancelled, Source = OrderSource.Limit, Side = OrderSide.Sell, LimitPriceAtoms = 200 });
        db.ChangeTracker.Clear();
        var wallet = await db.WalletAccounts.SingleAsync(x => x.Id == seed.ParticipantAccountId);
        var user = await db.Users.SingleAsync(x => x.Id == wallet.OwnerUserId);
        if (blocked) user.Block(Now);
        await db.SaveChangesAsync();
        var fillsBefore = await db.Fills.CountAsync();
        var refreshed = await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        Assert.True(refreshed.Refreshed, refreshed.Error);
        Assert.Equal(blocked ? fillsBefore : fillsBefore + 1, await db.Fills.CountAsync());
        Assert.Equal(5100, await db.Orders.Where(x => x.Source == OrderSource.MarketMaker && x.OutcomeId == seed.YesId &&
            x.Side == OrderSide.Sell && x.Status == OrderStatus.Open).MinAsync(x => x.LimitPriceAtoms));
        // An unblocked 200-atom fill is also not a future fair-value input.
        Assert.True((await maker.RefreshMarketAsync(seed.MarketId)).Refreshed);
        Assert.Equal(5100, await db.Orders.Where(x => x.Source == OrderSource.MarketMaker && x.OutcomeId == seed.YesId &&
            x.Side == OrderSide.Sell && x.Status == OrderStatus.Open).MinAsync(x => x.LimitPriceAtoms));
        await AssertBalancedJournalsAsync(db);
    }

    [Fact]
    public async Task Mm_evidence_expires_even_with_fresh_quotes_and_cannot_be_renewed_by_worker()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock);
        await using var db = database.CreateDbContext();
        var maker = Maker(db, clock);
        await maker.ConfigureMarketAsync(seed.MarketId, MakerSettings(seed.AccountId), seed.AdminId);
        clock.SetUtcNow(Now.AddMinutes(15).AddTicks(-1));
        Assert.True((await maker.RefreshMarketAsync(seed.MarketId)).Refreshed);
        clock.SetUtcNow(Now.AddMinutes(15));
        Assert.Equal(0, (await new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime).PlaceAsync(MakerTaker(seed))).FilledQuantity);
        var refresh = await maker.RefreshMarketAsync(seed.MarketId);
        Assert.True(refresh.Halted);
        Assert.Equal("mm_fair_value_expired", refresh.Error);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker && x.Status == OrderStatus.Open));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mm_legacy_approval_without_evidence_or_automated_family_cannot_quote(bool automated)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false);
        await using var db = database.CreateDbContext();
        var service = CapitalService(db, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest());
        await service.ConfirmAsync(seed.MarketId, proposal.Id, seed.ApproverId);
        var capital = (await service.GetAsync(seed.MarketId)).Capital!;
        if (automated)
        {
            var market = await db.Markets.SingleAsync(x => x.Id == seed.MarketId);
            db.Entry(market).Property(x => x.Template).CurrentValue = MarketTemplate.NaturalEarthquake;
            await db.SaveChangesAsync();
        }
        var result = await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(capital.AccountId), seed.AdminId);
        Assert.True(result.Halted);
        Assert.Equal(automated ? "mm_family_not_allowed" : "mm_fair_value_required", result.Error);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker));
    }

    private static PlaceOrderCommand MakerTaker(MakerMarket seed) => new(seed.ParticipantAccountId, seed.MarketId, seed.YesId,
        OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5100, 1, Guid.NewGuid());
}
