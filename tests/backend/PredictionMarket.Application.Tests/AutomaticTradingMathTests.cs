using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using System.Text.Json;
using System.Diagnostics;
using Xunit.Abstractions;

namespace PredictionMarket.Application.Tests;

public sealed class AutomaticTradingMathTests(ITestOutputHelper output)
{
    [Fact]
    public void P2p_share_uses_gross_notional_and_does_not_confuse_cheap_contract_count_with_liquidity_share()
    {
        Assert.Equal(.10m, AutomaticLiquidityMetrics.P2pFillRate(10 * 100, 1 * 9000));
        Assert.Equal(0, AutomaticLiquidityMetrics.P2pFillRate(0, 0));
        Assert.Equal(1, AutomaticLiquidityMetrics.P2pFillRate(1000, 0));
    }
    [Fact]
    public void Integrated_cost_moves_prices_and_is_not_first_contract_price_times_quantity()
    {
        var cost = LmsrQuoteEngine.TradeCost(200, 5000, 0, 0, true, 100);
        Assert.InRange(cost, 56.18, 56.19);
        Assert.True(cost > 50);
        Assert.InRange(LmsrQuoteEngine.YesProbability(200, 5000, 100, 0), 0.6224, 0.6225);
        Assert.InRange(LmsrQuoteEngine.TheoreticalMaximumLoss(200), 138.629m, 138.630m);
    }

    [Theory]
    [InlineData(100)] [InlineData(200)] [InlineData(400)] [InlineData(700)]
    public void Non_half_initial_price_and_large_state_are_numerically_stable(int b)
    {
        Assert.Equal(0.73, LmsrQuoteEngine.YesProbability(b, 7300, 0, 0), 12);
        var cost = LmsrQuoteEngine.TradeCost(b, 7300, 0, 0, true, 17);
        var reversed = LmsrQuoteEngine.TradeCost(b, 7300, 17, 0, true, -17);
        Assert.Equal(cost, -reversed, 10);
        Assert.True(double.IsFinite(LmsrQuoteEngine.Cost(b, 5000, 1_000_000_000, -1_000_000_000)));
        Assert.Equal(1d, LmsrQuoteEngine.TradeCost(b, 5000, 1_000_000_000, -1_000_000_000, true, 1), 7);
    }

    [Fact]
    public void Mathematical_boundary_stops_before_unbounded_clamped_trading()
    {
        long q = 0;
        while (LmsrQuoteEngine.NextContractPrice(200, 5000, q, 0, true, OrderSide.Buy, 100, 9900, 100).HasValue) q++;
        Assert.InRange(q, 918, 919);
        Assert.Null(LmsrQuoteEngine.NextContractPrice(200, 5000, q, 0, true, OrderSide.Buy, 100, 9900, 100));
        Assert.NotNull(LmsrQuoteEngine.NextContractPrice(200, 5000, q, 0, true, OrderSide.Sell, 100, 9900, 100));
    }

    [Fact]
    public void Reducing_worst_risk_may_still_create_guaranteed_loss()
    {
        var before = new AutomaticRiskSnapshot(-100_000, 20_000);
        var after = AutomaticRiskEngine.Apply(before, false, OrderSide.Buy, 5000, 5);
        Assert.True(after.TradingRiskAtoms < before.TradingRiskAtoms);
        Assert.False(AutomaticRiskEngine.Allows(before, after, 100_000, true));
        Assert.True(AutomaticRiskEngine.Allows(before, after, 100_000, false));
        Assert.False(AutomaticRiskEngine.Allows(new(-100, -50), new(-90, -60), 100, true));
        Assert.True(AutomaticRiskEngine.Allows(new(-100, -50), new(-90, -40), 100, true));
    }

    [Theory]
    [InlineData(100)] [InlineData(200)] [InlineData(400)] [InlineData(700)]
    public void Ten_thousand_seeded_market_scenarios_preserve_cash_obligations_and_risk_bounds(int b)
    {
        // 2,500 independent markets for each b = 10,000, with random 10..1,000 VUSD orders,
        // both outcomes, resale, partial execution, a 100 VUSD original-order cap, and fresh risk after every token.
        var random = new Random(9017 + b);
        var workload = Stopwatch.StartNew();
        long requestedContracts = 0, p2pContracts = 0, mmContracts = 0, p2pVolume = 0, mmVolume = 0, fees = 0;
        long realizedPnl = 0, realizedLosses = 0, maximumRisk = 0, companyYes = 0, companyNo = 0, companyWorst = 0;
        long activeOrderSteps = 0, unfilledContracts = 0;
        for (var scenario = 0; scenario < 2500; scenario++)
        {
            long qy = 0, qn = 0, cash = 20_000_000, yesInventory = 1000, noInventory = 1000;
            long yesBasis = 5_000_000, noBasis = 5_000_000, scenarioFees = 0;
            const long funding = 30_000_000;
            var risk = AutomaticRiskEngine.Calculate(funding, cash, yesInventory, noInventory);
            for (var order = 0; order < 12; order++)
            {
                var yes = random.Next(2) == 0; var side = random.Next(5) == 0 ? OrderSide.Sell : OrderSide.Buy;
                var requested = random.Next(10, 1001) * 10_000L; long executed = 0;
                // Synthetic eligible participant counterparties own their sale inventory. Their price/time
                // ordering is covered by separate matcher/PostgreSQL tests; this measures the pricing/risk curve.
                var requestedQuantity = requested / 5000;
                var p2pPrice = random.Next(40, 61) * 100;
                var p2pQuantity = random.Next(3) == 0 ? 0 : Math.Min(Math.Min(requestedQuantity, requested / p2pPrice), random.Next(1, 81));
                var p2pGross = p2pQuantity * p2pPrice;
                var p2pFees = p2pGross * 4 / 100; // 2% on each actual participant side; no fee credited to MM cash.
                requestedContracts += requestedQuantity; p2pContracts += p2pQuantity; p2pVolume += p2pGross;
                scenarioFees += p2pFees; long smartQuantity = 0;
                for (var contract = 0; contract < requestedQuantity - p2pQuantity; contract++)
                {
                    var price = LmsrQuoteEngine.NextContractPrice(b, 5000, qy, qn, yes, side, 100, 9900, 100);
                    if (price is null || executed + price > Math.Min(requested - p2pGross, 1_000_000)) break;
                    if (side == OrderSide.Buy && (yes ? yesInventory : noInventory) == 0) break;
                    if (side == OrderSide.Sell && cash < price) break;
                    var after = AutomaticRiskEngine.Apply(risk, yes, side, price.Value, 1);
                    if (!AutomaticRiskEngine.Allows(risk, after, 5_000_000, true)) break;
                    var change = side == OrderSide.Buy ? 1 : -1;
                    if (side == OrderSide.Buy)
                    {
                        var inventory = yes ? yesInventory : noInventory; var basis = yes ? yesBasis : noBasis;
                        var released = inventory == 1 ? basis : (long)((decimal)basis / inventory);
                        if (yes) yesBasis -= released; else noBasis -= released;
                        var realized = price.Value - released; realizedPnl += realized; realizedLosses += Math.Max(0, -realized);
                    }
                    else if (yes) yesBasis += price.Value; else noBasis += price.Value;
                    cash += change * price.Value;
                    if (yes) { qy += change; yesInventory -= change; } else { qn += change; noInventory -= change; }
                    executed += price.Value; smartQuantity++; scenarioFees += price.Value * 2 / 100;
                    risk = after; maximumRisk = Math.Max(maximumRisk, risk.TradingRiskAtoms);
                }
                if (smartQuantity > 0) activeOrderSteps++;
                mmContracts += smartQuantity; mmVolume += executed;
                unfilledContracts += requestedQuantity - p2pQuantity - smartQuantity;
                Assert.Equal(risk, AutomaticRiskEngine.Calculate(funding, cash, yesInventory, noInventory));
                Assert.InRange(risk.TradingRiskAtoms, 0, 5_000_000);
                Assert.Equal(0, risk.GuaranteedLossAtoms);
                Assert.InRange(executed, 0, Math.Min(requested, 1_000_000));
                Assert.True(cash >= 0 && yesInventory >= 0 && noInventory >= 0);
            }
            fees += scenarioFees; companyYes += risk.ResultYesAtoms + scenarioFees;
            companyNo += risk.ResultNoAtoms + scenarioFees;
            companyWorst += Math.Min(risk.ResultYesAtoms, risk.ResultNoAtoms) + scenarioFees;
        }
        workload.Stop();
        var report = JsonSerializer.Serialize(new
        {
            model = "deterministic_lmsr_risk_simulation_v1", b, markets = 2500, orders = 30_000, seed = 9017 + b,
            assumption = "Synthetic P2P depth 0..80 contracts at 0.40..0.60; 12 orders/market, budgets 10..1000 VUSD; no latency/load claim",
            requestedContracts, mmContracts, p2pContracts, unfilledContracts, mmVolumeAtoms = mmVolume, p2pVolumeAtoms = p2pVolume,
            fillRate = (mmContracts + p2pContracts) / (decimal)requestedContracts,
            p2pFillRate = AutomaticLiquidityMetrics.P2pFillRate(p2pVolume, mmVolume), maximumRiskAtoms = maximumRisk,
            realizedPnlAtoms = realizedPnl, realizedLossesAtoms = realizedLosses, feesAtoms = fees,
            companyAllYesAtoms = companyYes, companyAllNoAtoms = companyNo, companyWorstCaseAtoms = companyWorst,
            activeOrderSteps, totalOrderSteps = 30_000, allocatedCapitalAtoms = 2500L * 30_000_000,
            capitalTurnoverRatio = mmVolume / (decimal)(2500L * 30_000_000),
            elapsedMs = workload.Elapsed.TotalMilliseconds,
            processedOrdersPerSecond = 30_000 / Math.Max(workload.Elapsed.TotalSeconds, .000001),
            throughputScope = "Pure mathematical workload including assertions; excludes database/HTTP/worker latency"
        });
        output.WriteLine("SMART_SIMULATION_METRICS " + report);
        if (Environment.GetEnvironmentVariable("SMART_MM_SIMULATION_REPORT") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.AppendAllText(path, report + Environment.NewLine);
        }
    }

    [Fact]
    public void Fill_or_kill_never_mutates_partial_direct_or_complementary_makers()
    {
        var market = Guid.NewGuid(); var yes = Guid.NewGuid(); var no = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var maker = PredictionMarket.Domain.Trading.Order.Create(Guid.NewGuid(), market, no, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4000, 2, Guid.NewGuid(), 1, now);
        var taker = PredictionMarket.Domain.Trading.Order.Create(Guid.NewGuid(), market, yes, OrderSide.Buy,
            OrderTimeInForce.FillOrKill, OrderSource.Limit, 6000, 3, Guid.NewGuid(), 2, now);
        var result = new OrderMatchingEngine().MatchBinaryBuy(taker, [], [maker], now);
        Assert.Empty(result.Fills); Assert.Equal(0, maker.FilledQuantity); Assert.Equal(0, taker.FilledQuantity);
        Assert.Equal(OrderStatus.Cancelled, taker.Status);
    }
}
