using PredictionMarket.Application.Settlement;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Application.Tests;

/// <summary>
/// Stress and multi-participant economics for binary hourly-style markets.
/// Verifies matching + settlement invariants when many independent accounts trade.
/// </summary>
public sealed class MultiParticipantEconomicsTests
{
    private readonly OrderMatchingEngine _engine = new();
    private readonly Guid _market = Guid.NewGuid();
    private readonly Guid _up = Guid.NewGuid();
    private readonly Guid _down = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Fifty_up_bidders_and_one_large_down_taker_mint_exact_collateral_and_settle_cleanly()
    {
        const int makers = 50;
        const long qtyPerMaker = 2;
        var makerOrders = Enumerable.Range(0, makers)
            .Select(i => NewBuy(Guid.NewGuid(), _up, price: 5_000 + (i % 10) * 50, qty: qtyPerMaker, sequence: i + 1))
            .ToArray();
        var totalQty = makers * qtyPerMaker;
        var taker = NewBuy(Guid.NewGuid(), _down, price: 5_000, qty: totalQty, sequence: makers + 1,
            tif: OrderTimeInForce.ImmediateOrCancel);

        var match = _engine.MatchBinaryBuy(taker, [], makerOrders, _now);

        Assert.Equal(makers, match.CompleteSetExecutions.Count);
        Assert.Empty(match.TradeFills);
        Assert.Equal(totalQty, taker.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, taker.Status);
        Assert.All(makerOrders, order => Assert.Equal(OrderStatus.Filled, order.Status));

        // Every mint pair is exactly 1 VUSD per set; taker improvement is non-negative.
        long mintedCollateral = 0;
        var holdings = new List<SettlementHolding>();
        var takerPaid = 0L;
        foreach (var execution in match.CompleteSetExecutions)
        {
            Assert.Equal(MarketConstants.PayoutAtoms * execution.Quantity,
                execution.MakerFill.GrossAtoms + execution.TakerFill.GrossAtoms);
            mintedCollateral = checked(mintedCollateral + execution.MakerFill.GrossAtoms + execution.TakerFill.GrossAtoms);
            takerPaid = checked(takerPaid + execution.TakerFill.GrossAtoms);
            holdings.Add(new SettlementHolding(execution.MakerOrder.AccountId, _up, execution.Quantity));
        }
        holdings.Add(new SettlementHolding(taker.AccountId, _down, totalQty));
        Assert.Equal(totalQty * MarketConstants.PayoutAtoms, mintedCollateral);

        // Include dormant system inventory of 50 complete sets (hourly default) held by MM.
        const long systemSets = 50;
        var systemAccount = Guid.NewGuid();
        holdings.Add(new SettlementHolding(systemAccount, _up, systemSets));
        holdings.Add(new SettlementHolding(systemAccount, _down, systemSets));
        var outstanding = totalQty + systemSets;
        var locked = outstanding * MarketConstants.PayoutAtoms;

        // UP wins (close > open).
        var payouts = new Dictionary<Guid, int> { [_up] = MarketConstants.PayoutAtoms, [_down] = 0 };
        var plan = SettlementCalculator.Build(outstanding, locked, payouts, holdings);

        Assert.Equal(locked, plan.TotalPayoutAtoms);
        Assert.Equal(systemSets * MarketConstants.PayoutAtoms, plan.AccountPayouts[systemAccount]);
        // Loser still appears in the plan with a zero credit; settlement credits only Value > 0.
        Assert.Equal(0, plan.AccountPayouts[taker.AccountId]);
        Assert.Equal(makers, plan.AccountPayouts.Count(x => x.Value > 0 && x.Key != systemAccount));
        Assert.Equal(makers * qtyPerMaker * MarketConstants.PayoutAtoms,
            plan.AccountPayouts.Where(x => x.Key != systemAccount && x.Key != taker.AccountId).Sum(x => x.Value));
        Assert.All(plan.OutcomeSupply.Values, supply => Assert.Equal(outstanding, supply));
        Assert.True(takerPaid > 0);
    }

    [Fact]
    public void Mixed_direct_sells_and_complementary_mints_preserve_price_time_and_one_vusd_backing()
    {
        // Book: two UP bids (mint sources), one DOWN ask (direct sell inventory), large DOWN taker.
        var earlyUpBid = NewBuy(Guid.NewGuid(), _up, 6_000, 3, sequence: 1);
        var lateUpBid = NewBuy(Guid.NewGuid(), _up, 5_500, 4, sequence: 2);
        var seller = Guid.NewGuid();
        var downAsk = NewSell(seller, _down, 4_200, 5, sequence: 3);
        var taker = NewBuy(Guid.NewGuid(), _down, 5_000, 10, sequence: 4,
            tif: OrderTimeInForce.ImmediateOrCancel);

        var match = _engine.MatchBinaryBuy(taker, [downAsk], [earlyUpBid, lateUpBid], _now);

        // Unified queue ranks by effective taker price: mint@4000, direct@4200, mint@4500.
        Assert.Equal([4_000, 4_200, 4_500],
            match.Fills.Where(f => f.BuyerAccountId == taker.AccountId).Select(f => f.PriceAtoms));
        Assert.Equal(2, match.CompleteSetExecutions.Count);
        Assert.Single(match.TradeFills);
        // taker qty 10: 3 mint + 5 direct + 2 of 4 mint = 10
        Assert.Equal(10, taker.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, taker.Status);
        Assert.Equal(0, downAsk.RemainingQuantity);
        Assert.Equal(OrderStatus.Filled, downAsk.Status);
        Assert.Equal(2, lateUpBid.RemainingQuantity);
        Assert.Equal(OrderStatus.PartiallyFilled, lateUpBid.Status);

        // Minted qty: 3 (early) + 2 (partial late) = 5 sets; direct transfer does not mint.
        long mintCollateral = match.CompleteSetExecutions.Sum(x =>
            x.MakerFill.GrossAtoms + x.TakerFill.GrossAtoms);
        Assert.Equal(5 * MarketConstants.PayoutAtoms, mintCollateral);

        // Holdings after: early UP 3, late UP 2 filled (+2 resting bid not a position),
        // taker DOWN 5 mint + 5 bought = 10, seller started with 5 DOWN sold all 5 → 0 DOWN,
        // seller still holds 5 UP from the original inventory set that backed the sold DOWN.
        var holdings = new List<SettlementHolding>
        {
            new(earlyUpBid.AccountId, _up, 3),
            new(lateUpBid.AccountId, _up, 2),
            new(taker.AccountId, _down, 10),
            new(seller, _up, 5),
        };

        var plan = SettlementCalculator.Build(10, 10 * MarketConstants.PayoutAtoms,
            new Dictionary<Guid, int> { [_up] = 0, [_down] = MarketConstants.PayoutAtoms }, holdings);

        Assert.Equal(10 * MarketConstants.PayoutAtoms, plan.TotalPayoutAtoms);
        Assert.Equal(10 * MarketConstants.PayoutAtoms, plan.AccountPayouts[taker.AccountId]);
        Assert.Equal(0, plan.AccountPayouts.GetValueOrDefault(seller));
        Assert.Equal(0, plan.AccountPayouts.GetValueOrDefault(earlyUpBid.AccountId));
        Assert.Equal(0, plan.AccountPayouts.GetValueOrDefault(lateUpBid.AccountId));
    }

    [Fact]
    public void Hundred_holders_void_payout_has_no_rounding_leak_or_supply_drift()
    {
        const int participants = 100;
        const long sets = participants; // each holds 1 of each outcome via complete sets
        var up = Guid.NewGuid();
        var down = Guid.NewGuid();
        var holdings = new List<SettlementHolding>();
        for (var i = 0; i < participants; i++)
        {
            var account = Guid.NewGuid();
            holdings.Add(new SettlementHolding(account, up, 1));
            holdings.Add(new SettlementHolding(account, down, 1));
        }

        // Binary void: 5000/5000.
        var payouts = new Dictionary<Guid, int> { [up] = 5_000, [down] = 5_000 };
        var locked = sets * MarketConstants.PayoutAtoms;
        var plan = SettlementCalculator.Build(sets, locked, payouts, holdings);

        Assert.Equal(locked, plan.TotalPayoutAtoms);
        Assert.Equal(participants, plan.AccountPayouts.Count);
        Assert.All(plan.AccountPayouts.Values, payout => Assert.Equal(10_000, payout)); // 1 UP + 1 DOWN
        Assert.Equal(sets, plan.OutcomeSupply[up]);
        Assert.Equal(sets, plan.OutcomeSupply[down]);
    }

    [Fact]
    public void Concentrated_winner_with_many_losers_pays_only_from_locked_collateral()
    {
        const int losers = 80;
        const long winnerQty = 80;
        var winner = Guid.NewGuid();
        var holdings = new List<SettlementHolding> { new(winner, _up, winnerQty) };
        for (var i = 0; i < losers; i++)
            holdings.Add(new SettlementHolding(Guid.NewGuid(), _down, 1));

        var outstanding = winnerQty;
        var locked = outstanding * MarketConstants.PayoutAtoms;
        var plan = SettlementCalculator.Build(outstanding, locked,
            new Dictionary<Guid, int> { [_up] = MarketConstants.PayoutAtoms, [_down] = 0 }, holdings);

        Assert.Equal(locked, plan.TotalPayoutAtoms);
        Assert.Equal(locked, plan.AccountPayouts[winner]);
        Assert.Equal(losers + 1, plan.AccountPayouts.Count); // losers retained with zero credit
        Assert.Equal(locked, plan.AccountPayouts.Where(x => x.Value > 0).Sum(x => x.Value));
        Assert.All(plan.AccountPayouts.Where(x => x.Key != winner), x => Assert.Equal(0, x.Value));
    }

    [Fact]
    public void Self_trade_in_deep_book_does_not_mint_against_own_bid_after_external_fills()
    {
        var account = Guid.NewGuid();
        var external = NewBuy(Guid.NewGuid(), _up, 6_000, 2, sequence: 1);
        var own = NewBuy(account, _up, 5_500, 5, sequence: 2);
        var taker = NewBuy(account, _down, 5_000, 5, sequence: 3);

        var match = _engine.MatchBinaryBuy(taker, [], [external, own], _now);

        Assert.True(match.SelfTradePrevented);
        Assert.Single(match.CompleteSetExecutions);
        Assert.Equal(2, taker.FilledQuantity);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
        Assert.Equal(OrderStatus.Open, own.Status);
        Assert.Equal(5, own.RemainingQuantity);
        Assert.Equal(MarketConstants.PayoutAtoms * 2,
            match.CompleteSetExecutions.Sum(x => x.MakerFill.GrossAtoms + x.TakerFill.GrossAtoms));
    }

    [Theory]
    [InlineData(100, 100)]   // equal => NOT_UP
    [InlineData(100, 100.01)]
    [InlineData(99.99, 99.99)]
    public void Hourly_direction_boundary_is_strict_close_gt_open(decimal open, decimal close)
    {
        var decision = Application.Automation.HourlyCandleResolver.Decide(open, close);
        var expected = close > open
            ? Application.Automation.HourlyCandleDecision.Up
            : Application.Automation.HourlyCandleDecision.Down;
        Assert.Equal(expected, decision);
    }

    private Order NewBuy(Guid account, Guid outcome, int price, long qty, long sequence,
        OrderTimeInForce tif = OrderTimeInForce.GoodTillCancelled) =>
        Order.Create(account, _market, outcome, OrderSide.Buy, tif, OrderSource.Limit, price, qty,
            Guid.NewGuid(), sequence, _now.AddSeconds(-sequence));

    private Order NewSell(Guid account, Guid outcome, int price, long qty, long sequence) =>
        Order.Create(account, _market, outcome, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, price, qty, Guid.NewGuid(), sequence, _now.AddSeconds(-sequence));
}
