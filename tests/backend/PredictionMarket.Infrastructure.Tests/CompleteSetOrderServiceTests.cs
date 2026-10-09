using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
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

public sealed class CompleteSetOrderServiceTests
{
    [Fact]
    public async Task Fresh_users_with_only_vusd_mint_fully_backed_binary_positions_exactly_once()
    {
        await using var fixture = await TradingFixture.CreateAsync();
        var makerClientId = Guid.NewGuid();
        var takerClientId = Guid.NewGuid();
        var makerCommand = fixture.Command(fixture.FirstWallet.Id, fixture.Yes.Id, 5_200, 3, makerClientId);
        var takerCommand = fixture.Command(fixture.SecondWallet.Id, fixture.No.Id, 5_000, 3, takerClientId,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick);

        var makerResult = await fixture.Service.PlaceAsync(makerCommand);
        var takerResult = await fixture.Service.PlaceAsync(takerCommand);

        Assert.Equal(OrderStatus.Open, makerResult.Status);
        Assert.Equal(OrderStatus.Filled, takerResult.Status);
        var takerFill = Assert.Single(takerResult.Fills);
        Assert.Equal(4_800, takerFill.PriceAtoms);
        Assert.Equal(3, takerFill.Quantity);

        var fills = await fixture.Db.Fills.OrderBy(x => x.ExecutionIndex).ToListAsync();
        Assert.Equal(2, fills.Count);
        Assert.Equal([5_200, 4_800], fills.Select(x => x.PriceAtoms));
        Assert.Equal(30_000, fills.Sum(x => x.GrossAtoms));
        Assert.All(fills, fill => Assert.Equal(FillKind.CompleteSetMint, fill.Kind));
        Assert.Single(fills.Select(x => x.ExecutionGroupId).Distinct());
        Assert.Equal([0, 1], fills.Select(x => x.ExecutionIndex));

        var collateral = await fixture.Db.MarketCollaterals.SingleAsync();
        var collateralWallet = await fixture.Db.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
        Assert.Equal(3, collateral.OutstandingSets);
        Assert.Equal(30_000, collateral.LockedAtoms);
        Assert.Equal(collateral.LockedAtoms, collateralWallet.AvailableAtoms);
        Assert.Equal(0, collateralWallet.ReservedAtoms);

        var positions = await fixture.Db.Positions.Where(x => x.AccountId == fixture.FirstWallet.Id || x.AccountId == fixture.SecondWallet.Id)
            .OrderBy(x => x.OutcomeId).ToListAsync();
        Assert.Equal(2, positions.Count);
        Assert.Equal(15_600, Assert.Single(positions, x => x.AccountId == fixture.FirstWallet.Id).CostBasisAtoms);
        Assert.Equal(14_400, Assert.Single(positions, x => x.AccountId == fixture.SecondWallet.Id).CostBasisAtoms);
        Assert.All(positions, position => Assert.Equal(3, position.Quantity));
        Assert.Equal(2, await fixture.Db.PositionMovements.CountAsync(x => x.Type == PositionMovementType.Mint));

        Assert.Equal(0, fixture.FirstWallet.ReservedAtoms);
        Assert.Equal(0, fixture.SecondWallet.ReservedAtoms);
        Assert.Equal(TradingFixture.StartingAtoms - 15_600, fixture.FirstWallet.AvailableAtoms);
        Assert.Equal(TradingFixture.StartingAtoms - 14_400, fixture.SecondWallet.AvailableAtoms);
        var journals = await fixture.Db.LedgerJournals.Include(x => x.Entries).ToListAsync();
        Assert.All(journals, journal => Assert.Equal(0, journal.Entries.Sum(entry => entry.AmountAtoms)));
        var publicPayloads = await fixture.Db.OutboxMessages.Select(x => x.PayloadJson).ToListAsync();
        Assert.All(publicPayloads, payload =>
        {
            Assert.DoesNotContain("\"MarketId\"", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("\"OutcomeId\"", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("\"BookVersion\"", payload, StringComparison.Ordinal);
        });

        fixture.Market.BeginClosing(TradingFixture.Now);
        fixture.Market.CompleteClosing(TradingFixture.Now);
        await fixture.Db.SaveChangesAsync();
        var countsBeforeRetry = (await fixture.Db.Fills.CountAsync(), await fixture.Db.LedgerJournals.CountAsync(), collateral.OutstandingSets);
        var replay = await fixture.Service.PlaceAsync(takerCommand);
        Assert.Equal(takerResult.OrderId, replay.OrderId);
        Assert.Equal(takerResult.Fills, replay.Fills);
        Assert.Equal(countsBeforeRetry, (await fixture.Db.Fills.CountAsync(), await fixture.Db.LedgerJournals.CountAsync(), collateral.OutstandingSets));

        var summary = await new EfMarketQueryService(fixture.Db).GetMarketAsync(fixture.Market.Id);
        Assert.NotNull(summary);
        Assert.Equal(30_000, summary.VolumeAtoms);
        Assert.Equal(2, summary.TraderCount);
    }

    [Fact]
    public async Task Multi_level_complementary_bids_fill_in_implied_price_order_and_release_ioc_remainder()
    {
        await using var fixture = await TradingFixture.CreateAsync(includeThirdUser: true);
        await fixture.Service.PlaceAsync(fixture.Command(fixture.FirstWallet.Id, fixture.Yes.Id, 6_000, 2, Guid.NewGuid()));
        await fixture.Service.PlaceAsync(fixture.Command(fixture.SecondWallet.Id, fixture.Yes.Id, 5_500, 3, Guid.NewGuid()));
        var takerCommand = fixture.Command(fixture.ThirdWallet!.Id, fixture.No.Id, 5_000, 6, Guid.NewGuid(),
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick);

        var result = await fixture.Service.PlaceAsync(takerCommand);

        Assert.Equal(OrderStatus.Cancelled, result.Status);
        Assert.Equal(5, result.FilledQuantity);
        Assert.Equal(1, result.RemainingQuantity);
        Assert.Equal([4_000, 4_500], result.Fills.Select(x => x.PriceAtoms));
        Assert.Equal([2L, 3L], result.Fills.Select(x => x.Quantity));
        var collateral = await fixture.Db.MarketCollaterals.SingleAsync();
        Assert.Equal(5, collateral.OutstandingSets);
        Assert.Equal(50_000, collateral.LockedAtoms);
        Assert.Equal(0, fixture.ThirdWallet.ReservedAtoms);
        Assert.Equal(TradingFixture.StartingAtoms - 21_500, fixture.ThirdWallet.AvailableAtoms);

        var userPositions = await fixture.Db.Positions.Where(x => x.AccountId == fixture.FirstWallet.Id ||
            x.AccountId == fixture.SecondWallet.Id || x.AccountId == fixture.ThirdWallet.Id).ToListAsync();
        Assert.Equal((2L, 12_000L), PositionValue(userPositions, fixture.FirstWallet.Id, fixture.Yes.Id));
        Assert.Equal((3L, 16_500L), PositionValue(userPositions, fixture.SecondWallet.Id, fixture.Yes.Id));
        Assert.Equal((5L, 21_500L), PositionValue(userPositions, fixture.ThirdWallet.Id, fixture.No.Id));
        Assert.Equal(50_000, userPositions.Sum(x => x.CostBasisAtoms));
    }

    [Fact]
    public async Task Own_complementary_bid_cancels_ioc_taker_without_mint_or_losing_resting_reserve()
    {
        await using var fixture = await TradingFixture.CreateAsync();
        await fixture.Service.PlaceAsync(fixture.Command(fixture.FirstWallet.Id, fixture.Yes.Id, 5_500, 2, Guid.NewGuid()));

        var result = await fixture.Service.PlaceAsync(fixture.Command(fixture.FirstWallet.Id, fixture.No.Id, 5_000, 2,
            Guid.NewGuid(), OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick));

        Assert.True(result.SelfTradePrevented);
        Assert.Equal(OrderStatus.Cancelled, result.Status);
        Assert.Empty(result.Fills);
        Assert.Empty(await fixture.Db.Fills.ToListAsync());
        Assert.Equal(0, (await fixture.Db.MarketCollaterals.SingleAsync()).OutstandingSets);
        Assert.Equal(11_000, fixture.FirstWallet.ReservedAtoms);
        Assert.Equal(TradingFixture.StartingAtoms - 11_000, fixture.FirstWallet.AvailableAtoms);
        var replay = await fixture.Service.PlaceAsync(new PlaceOrderCommand(fixture.FirstWallet.Id, fixture.Market.Id,
            fixture.No.Id, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 5_000, 2,
            (await fixture.Db.Orders.SingleAsync(x => x.OutcomeId == fixture.No.Id)).ClientOrderId));
        Assert.True(replay.SelfTradePrevented);
    }

    [Fact]
    public async Task Binary_read_model_exposes_opposite_participant_bid_as_implied_best_ask()
    {
        await using var fixture = await TradingFixture.CreateAsync();
        await fixture.Service.PlaceAsync(fixture.Command(fixture.FirstWallet.Id, fixture.Yes.Id, 5_500, 2, Guid.NewGuid()));

        var summary = await new EfMarketQueryService(fixture.Db).GetMarketAsync(fixture.Market.Id);

        Assert.NotNull(summary);
        Assert.Null(Assert.Single(summary.Outcomes, x => x.OutcomeId == fixture.Yes.Id).BestAskAtoms);
        Assert.Equal(4_500, Assert.Single(summary.Outcomes, x => x.OutcomeId == fixture.No.Id).BestAskAtoms);
    }

    private static (long Quantity, long CostAtoms) PositionValue(
        IEnumerable<Position> positions,
        Guid accountId,
        Guid outcomeId)
    {
        var position = Assert.Single(positions, x => x.AccountId == accountId && x.OutcomeId == outcomeId);
        return (position.Quantity, position.CostBasisAtoms);
    }

    private sealed class TradingFixture : IAsyncDisposable
    {
        public const long StartingAtoms = 100_000;
        internal static readonly DateTimeOffset Now = new(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);

        private TradingFixture(
            PredictionMarketDbContext db,
            EfOrderCommandService service,
            Market market,
            Outcome yes,
            Outcome no,
            WalletAccount firstWallet,
            WalletAccount secondWallet,
            WalletAccount? thirdWallet)
        {
            Db = db; Service = service; Market = market; Yes = yes; No = no;
            FirstWallet = firstWallet; SecondWallet = secondWallet; ThirdWallet = thirdWallet;
        }

        public PredictionMarketDbContext Db { get; }
        public EfOrderCommandService Service { get; }
        public Market Market { get; }
        public Outcome Yes { get; }
        public Outcome No { get; }
        public WalletAccount FirstWallet { get; }
        public WalletAccount SecondWallet { get; }
        public WalletAccount? ThirdWallet { get; }

        public static async Task<TradingFixture> CreateAsync(bool includeThirdUser = false)
        {
            var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"complete-set-{Guid.NewGuid():N}").Options;
            var db = new PredictionMarketDbContext(options);
            var market = Market.Create(Guid.NewGuid(), $"complete-set-{Guid.NewGuid():N}", "Complete-set market",
                "Participant collateral mint rules", MarketTemplate.ManualBinary, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
            var no = market.AddOutcome("no", "No", 5_000, 1);
            market.Open(Now);

            var (firstUser, firstWallet) = NewUserWallet("first", Now);
            var (secondUser, secondWallet) = NewUserWallet("second", Now);
            var third = includeThirdUser ? NewUserWallet("third", Now) : default((User User, WalletAccount Wallet)?);
            var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Participant collateral", Now);
            var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
            db.Markets.Add(market);
            db.Users.AddRange(firstUser, secondUser);
            db.WalletAccounts.AddRange(firstWallet, secondWallet, collateralWallet);
            if (third.HasValue)
            {
                db.Users.Add(third.Value.User);
                db.WalletAccounts.Add(third.Value.Wallet);
            }
            db.MarketCollaterals.Add(collateral);
            await TradingFeeTestModel.UseZeroFeesAsync(db, Now);
            await db.SaveChangesAsync();
            return new TradingFixture(db, new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedTimeProvider(Now),
                    new ConfigurationBuilder().Build()),
                market, yes, no, firstWallet, secondWallet, third?.Wallet);
        }

        public PlaceOrderCommand Command(
            Guid accountId,
            Guid outcomeId,
            int priceAtoms,
            long quantity,
            Guid clientOrderId,
            OrderTimeInForce tif = OrderTimeInForce.GoodTillCancelled,
            OrderSource source = OrderSource.Limit) =>
            new(accountId, Market.Id, outcomeId, OrderSide.Buy, tif, source, priceAtoms, quantity, clientOrderId);

        public ValueTask DisposeAsync() => Db.DisposeAsync();

        private static (User User, WalletAccount Wallet) NewUserWallet(string name, DateTimeOffset now)
        {
            var user = User.Register($"{name}-{Guid.NewGuid():N}@example.com", $"{name}_{Guid.NewGuid():N}"[..12], name, now);
            var wallet = WalletAccount.CreateUser(user.Id, now);
            wallet.Credit(StartingAtoms, now);
            return (user, wallet);
        }

        private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }
    }
}
