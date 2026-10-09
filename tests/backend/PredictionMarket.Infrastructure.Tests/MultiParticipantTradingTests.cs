using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Settlement;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Multi-participant service-level checks: many wallets mint, resell, and keep
/// collateral/supply/journals reconcilable as on a busy hourly binary market.
/// </summary>
public sealed class MultiParticipantTradingTests
{
    [Fact]
    public async Task Twenty_participants_mint_and_secondary_trade_keep_full_backing()
    {
        await using var fx = await Fixture.CreateAsync(userCount: 20);
        // 10 UP bids @ 0.55, then 10 DOWN IOC takers @ 0.50 qty=2 each → 20 complete sets.
        for (var i = 0; i < 10; i++)
        {
            await fx.Service.PlaceAsync(fx.Buy(fx.Wallets[i].Id, fx.Yes.Id, 5_500, 2, Guid.NewGuid()));
        }

        for (var i = 10; i < 20; i++)
        {
            var result = await fx.Service.PlaceAsync(fx.Buy(fx.Wallets[i].Id, fx.No.Id, 5_000, 2, Guid.NewGuid(),
                OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick));
            Assert.Equal(OrderStatus.Filled, result.Status);
            Assert.Equal(2, result.FilledQuantity);
            Assert.All(result.Fills, fill => Assert.Equal(4_500, fill.PriceAtoms));
        }

        var collateral = await fx.Db.MarketCollaterals.SingleAsync();
        Assert.Equal(20, collateral.OutstandingSets);
        Assert.Equal(200_000, collateral.LockedAtoms);
        var collateralWallet = await fx.Db.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
        Assert.Equal(collateral.LockedAtoms, collateralWallet.AvailableAtoms);

        var positions = await fx.Db.Positions.Where(x => x.Quantity > 0).ToListAsync();
        Assert.Equal(20, positions.Count); // 10 yes holders + 10 no holders
        Assert.Equal(20, positions.Where(x => x.OutcomeId == fx.Yes.Id).Sum(x => x.Quantity));
        Assert.Equal(20, positions.Where(x => x.OutcomeId == fx.No.Id).Sum(x => x.Quantity));
        Assert.Equal(200_000, positions.Sum(x => x.CostBasisAtoms));

        // Secondary: first YES holder sells 1 to a NO holder who wants YES.
        var seller = fx.Wallets[0];
        var buyer = fx.Wallets[10];
        await fx.Service.PlaceAsync(new PlaceOrderCommand(seller.Id, fx.Market.Id, fx.Yes.Id, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 1, Guid.NewGuid()));
        var buyResult = await fx.Service.PlaceAsync(new PlaceOrderCommand(buyer.Id, fx.Market.Id, fx.Yes.Id, OrderSide.Buy,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 6_500, 1, Guid.NewGuid()));
        Assert.Equal(OrderStatus.Filled, buyResult.Status);
        Assert.Equal(6_000, Assert.Single(buyResult.Fills).PriceAtoms);

        // Supply unchanged after pure transfer; collateral unchanged.
        collateral = await fx.Db.MarketCollaterals.SingleAsync();
        Assert.Equal(20, collateral.OutstandingSets);
        Assert.Equal(200_000, collateral.LockedAtoms);
        positions = await fx.Db.Positions.Where(x => x.Quantity > 0).ToListAsync();
        Assert.Equal(20, positions.Where(x => x.OutcomeId == fx.Yes.Id).Sum(x => x.Quantity));
        Assert.Equal(20, positions.Where(x => x.OutcomeId == fx.No.Id).Sum(x => x.Quantity));

        // Settlement plan on YES win reconciles exactly.
        var plan = SettlementCalculator.Build(collateral.OutstandingSets, collateral.LockedAtoms,
            new Dictionary<Guid, int> { [fx.Yes.Id] = MarketConstants.PayoutAtoms, [fx.No.Id] = 0 },
            positions.Select(p => new SettlementHolding(p.AccountId, p.OutcomeId, p.Quantity)));
        Assert.Equal(200_000, plan.TotalPayoutAtoms);
        // YES holders: wallets 1-9 still 2 each (18), wallet0 has 1, wallet10 has 1 → 20.
        Assert.Equal(20 * MarketConstants.PayoutAtoms, plan.AccountPayouts.Values.Sum());
        Assert.Equal(0, (await fx.Db.LedgerJournals.Include(x => x.Entries).ToListAsync())
            .Select(j => j.Entries.Sum(e => e.AmountAtoms)).Distinct().Single());

        var summary = await new EfMarketQueryService(fx.Db).GetMarketAsync(fx.Market.Id);
        Assert.NotNull(summary);
        Assert.Equal(20, summary.TraderCount);
        // 20 mints * 2 legs not counted as volume double? Volume is sum of fill gross.
        Assert.True(summary.VolumeAtoms >= 200_000);
    }

    [Fact]
    public async Task Partial_book_exhaustion_releases_ioc_remainder_without_leaking_reserves()
    {
        await using var fx = await Fixture.CreateAsync(userCount: 6);
        await fx.Service.PlaceAsync(fx.Buy(fx.Wallets[0].Id, fx.Yes.Id, 5_200, 3, Guid.NewGuid()));
        await fx.Service.PlaceAsync(fx.Buy(fx.Wallets[1].Id, fx.Yes.Id, 5_100, 2, Guid.NewGuid()));

        var taker = fx.Wallets[5];
        var before = taker.AvailableAtoms;
        var result = await fx.Service.PlaceAsync(fx.Buy(taker.Id, fx.No.Id, 5_000, 10, Guid.NewGuid(),
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick));

        Assert.Equal(OrderStatus.Cancelled, result.Status);
        Assert.Equal(5, result.FilledQuantity);
        Assert.Equal(5, result.RemainingQuantity);
        Assert.Equal(0, taker.ReservedAtoms);
        // Paid 4800*3 + 4900*2 = 14400+9800 = 24200
        Assert.Equal(before - 24_200, taker.AvailableAtoms);
        Assert.Equal(5, (await fx.Db.MarketCollaterals.SingleAsync()).OutstandingSets);
        Assert.Equal(50_000, (await fx.Db.MarketCollaterals.SingleAsync()).LockedAtoms);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private static readonly DateTimeOffset Now = new(2026, 8, 12, 15, 0, 0, TimeSpan.Zero);

        private Fixture(PredictionMarketDbContext db, EfOrderCommandService service, Market market, Outcome yes, Outcome no,
            IReadOnlyList<WalletAccount> wallets)
        {
            Db = db; Service = service; Market = market; Yes = yes; No = no; Wallets = wallets;
        }

        public PredictionMarketDbContext Db { get; }
        public EfOrderCommandService Service { get; }
        public Market Market { get; }
        public Outcome Yes { get; }
        public Outcome No { get; }
        public IReadOnlyList<WalletAccount> Wallets { get; }

        public static async Task<Fixture> CreateAsync(int userCount)
        {
            var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"multi-participant-{Guid.NewGuid():N}").Options;
            var db = new PredictionMarketDbContext(options);
            var market = Market.Create(Guid.NewGuid(), $"mp-{Guid.NewGuid():N}", "Multi participant",
                "Busy hourly-style binary", MarketTemplate.PriceDirection, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
            market.ConfigureBinance("BTC-USDT", "1h", Now.AddHours(2));
            var yes = market.AddOutcome("up", "UP", 5_000, 0);
            var no = market.AddOutcome("down", "NOT_UP", 5_000, 1);
            market.Open(Now);

            var wallets = new List<WalletAccount>();
            for (var i = 0; i < userCount; i++)
            {
                var user = User.Register($"u{i}-{Guid.NewGuid():N}@ex.com", $"u{i}_{Guid.NewGuid():N}"[..12], $"User{i}", Now);
                var wallet = WalletAccount.CreateUser(user.Id, Now);
                wallet.Credit(1_000_000, Now); // 100 VUSD each
                db.Users.Add(user);
                db.WalletAccounts.Add(wallet);
                wallets.Add(wallet);
            }

            var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "mp collateral", Now);
            var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
            db.Markets.Add(market);
            db.WalletAccounts.Add(collateralWallet);
            db.MarketCollaterals.Add(collateral);
            await TradingFeeTestModel.UseZeroFeesAsync(db, Now);
            await db.SaveChangesAsync();
            var service = new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedClock(Now),
                new ConfigurationBuilder().Build());
            return new Fixture(db, service, market, yes, no, wallets);
        }

        public PlaceOrderCommand Buy(Guid accountId, Guid outcomeId, int price, long qty, Guid clientId,
            OrderTimeInForce tif = OrderTimeInForce.GoodTillCancelled, OrderSource source = OrderSource.Limit) =>
            new(accountId, Market.Id, outcomeId, OrderSide.Buy, tif, source, price, qty, clientId);

        public ValueTask DisposeAsync() => Db.DisposeAsync();

        private sealed class FixedClock(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }
    }
}
