using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Domain.Tests;

public sealed class EconomicInvariantTests
{
    [Fact]
    public void Wallet_reservation_never_spends_available_balance_twice()
    {
        var now = DateTimeOffset.UtcNow;
        var wallet = WalletAccount.CreateUser(Guid.NewGuid(), now);
        wallet.Credit(10_000, now);

        wallet.Reserve(4_000, now);
        wallet.Release(1_000, now);
        wallet.ConsumeReserved(1_000, now);

        Assert.Equal(7_000, wallet.AvailableAtoms);
        Assert.Equal(2_000, wallet.ReservedAtoms);
        Assert.Throws<DomainException>(() => wallet.Reserve(8_000, now));
    }

    [Fact]
    public void Position_sale_releases_proportional_cost_basis()
    {
        var position = Position.Create(Guid.NewGuid(), Guid.NewGuid());
        position.Acquire(10, 50_000);
        position.Reserve(4);

        var basis = position.SettleSale(4, 24_000);

        Assert.Equal(20_000, basis);
        Assert.Equal(6, position.Quantity);
        Assert.Equal(30_000, position.CostBasisAtoms);
        Assert.Equal(4_000, position.RealizedPnlAtoms);
        Assert.Equal(0, position.ReservedQuantity);
    }

    [Fact]
    public void Complete_sets_are_collateralized_at_exactly_one_vusd()
    {
        var collateral = MarketCollateral.Create(Guid.NewGuid(), Guid.NewGuid());
        collateral.Split(7);
        collateral.Merge(2);

        Assert.Equal(5, collateral.OutstandingSets);
        Assert.Equal(5 * MarketConstants.PayoutAtoms, collateral.LockedAtoms);
    }

    [Fact]
    public void Binary_market_opens_only_with_normalized_probability_vector()
    {
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "btc-hourly", "BTC/USDT hourly direction", "Binance Spot BTC/USDT close is above open.",
            MarketTemplate.PriceDirection, now.AddMinutes(-1), now.AddHours(1), now);
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.ConfigureBinance("BTC-USDT", "1h");

        market.Open(now);

        Assert.Equal(MarketStatus.Open, market.Status);
        Assert.Equal(10_000, market.Outcomes.Sum(x => x.InitialProbabilityBps));
    }

    [Fact]
    public void Position_settlement_burns_tokens_and_realizes_exact_pnl()
    {
        var position = Position.Create(Guid.NewGuid(), Guid.NewGuid());
        position.Acquire(3, 12_000);

        var result = position.Settle(30_000);

        Assert.Equal(3, result.Quantity);
        Assert.Equal(18_000, result.RealizedPnlAtoms);
        Assert.Equal(0, position.Quantity);
        Assert.Equal(0, position.CostBasisAtoms);
        Assert.Equal(18_000, position.RealizedPnlAtoms);
    }

    [Fact]
    public void Settlement_lifecycle_has_explicit_settling_state_and_void_terminal()
    {
        var now = DateTimeOffset.UtcNow;
        var market = Market.Create(Guid.NewGuid(), "void-demo", "Void demo", "Rules", MarketTemplate.ManualBinary,
            now.AddMinutes(-1), now.AddHours(1), now);
        market.AddOutcome("yes", "Yes", 5_000, 0); market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now); market.BeginClosing(now); market.CompleteClosing(now); market.BeginResolving(now); market.BeginSettlement(now);

        Assert.Equal(MarketStatus.Settling, market.Status);
        market.MarkCancelledAfterVoid(now);
        Assert.Equal(MarketStatus.Cancelled, market.Status);
    }

    [Fact]
    public void Trading_end_is_recorded_once_and_does_not_move_during_resolution()
    {
        var opensAt = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var scheduledClose = opensAt.AddHours(8);
        var earlyClose = opensAt.AddHours(2);
        var market = Market.Create(Guid.NewGuid(), "early-close", "Early close", "Rules",
            MarketTemplate.ManualBinary, opensAt, scheduledClose, opensAt.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0); market.AddOutcome("no", "No", 5_000, 1);
        market.Open(opensAt);

        market.BeginClosing(earlyClose);
        market.CompleteClosing(earlyClose.AddMinutes(1));
        market.BeginResolving(earlyClose.AddHours(1));
        market.BeginSettlement(earlyClose.AddHours(2));
        market.MarkSettled(earlyClose.AddHours(3));

        Assert.Equal(earlyClose, market.TradingEndedAt);
        Assert.Equal(earlyClose.AddHours(3), market.UpdatedAt);
    }

    [Fact]
    public void Expired_unopened_market_uses_scheduled_close_as_trading_end()
    {
        var opensAt = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var closesAt = opensAt.AddHours(1);
        var market = Market.Create(Guid.NewGuid(), "expired-market", "Expired market", "Rules",
            MarketTemplate.ManualBinary, opensAt, closesAt, opensAt.AddHours(-1));
        market.AddOutcome("yes", "Yes", 5_000, 0); market.AddOutcome("no", "No", 5_000, 1);

        market.CloseUnopened(closesAt.AddHours(5));

        Assert.Equal(closesAt, market.TradingEndedAt);
    }

    [Fact]
    public void One_vusd_and_default_welcome_grant_have_exact_atom_values()
    {
        Assert.Equal(10_000, MarketConstants.AtomsPerVusd);
        Assert.Equal(1m, MarketConstants.AtomsToVusd(MarketConstants.PayoutAtoms));
        Assert.Equal(100_000_000, MarketConstants.VusdToAtoms(10_000));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(9_900)]
    public void Contract_price_accepts_exact_launch_boundaries(int priceAtoms)
    {
        Assert.Equal(priceAtoms, MarketConstants.Notional(priceAtoms, 1));
    }

    [Theory]
    [InlineData(99)]
    [InlineData(9_901)]
    public void Contract_price_rejects_values_outside_point_zero_one_to_point_nine_nine_vusd(int priceAtoms)
    {
        var error = Assert.Throws<DomainException>(() => MarketConstants.Notional(priceAtoms, 1));

        Assert.Contains("0.01-0.99 VUSD", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OrderSource.Limit)]
    [InlineData(OrderSource.Quick)]
    public void User_order_notional_is_capped_at_twenty_five_vusd(OrderSource source)
    {
        var exactLimit = MarketConstants.ValidateOrderNotional(5_000, 50, source);

        Assert.Equal(250_000, exactLimit);
        var error = Assert.Throws<DomainException>(() =>
            MarketConstants.ValidateOrderNotional(5_001, 50, source));
        Assert.Contains("25 VUSD", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dormant_market_maker_orders_are_exempt_from_user_notional_cap()
    {
        var notional = MarketConstants.ValidateOrderNotional(5_001, 50, OrderSource.MarketMaker);

        Assert.Equal(250_050, notional);
    }
}
