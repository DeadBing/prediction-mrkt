using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfOrderCommandService
{
    private sealed record AutomaticTrace(int PriceBefore, int PriceAfter, long RiskBefore, long RiskAfter);
    private sealed record AutomaticMatchResult(MatchingResult Match, IReadOnlyList<Order> Makers,
        AutomaticMarketState State, IReadOnlyDictionary<Guid, AutomaticTrace> Traces,
        int InitialPrice, long InitialRisk, string? Reason, DateTimeOffset ExecutedAt);
    private sealed record AutomaticBand(int Price, long Quantity, AutomaticTrace Trace);

    // Caller owns safety -> market -> central settings -> collateral/sorted wallets/users/positions.
    // Planning uses detached orders. FOK/partial-disabled failure never mutates a maker or LMSR state.
    private async Task<AutomaticMatchResult> MatchAutomaticAsync(Market market, Order order,
        Order[] directMakers, Order[] complementaryMakers, bool supportsMint, AutomaticResolvedPolicy policy,
        MarketMakerCapital? capital, Dictionary<Guid, WalletAccount> wallets,
        Dictionary<(Guid AccountId, Guid OutcomeId), Position> positions, Dictionary<Guid, long> reservations,
        TradingFeeProfile fees, Action<HashSet<Guid>> prepareMakers, DateTimeOffset now, CancellationToken ct)
    {
        var options = policy.Options;
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == market.Id)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => x.Id).ToArrayAsync(ct);
        if (outcomes.Length != 2) throw new DomainException("automatic_binary_market_required");
        var state = db.AutomaticMarketStates.Local.SingleOrDefault(x => x.MarketId == market.Id) ??
            await db.AutomaticMarketStates.SingleOrDefaultAsync(x => x.MarketId == market.Id, ct);
        if (state is null)
        {
            state = AutomaticMarketState.Create(market.Id, outcomes[0], outcomes[1], options.LmsrB,
                options.InitialYesPriceAtoms, now);
            db.AutomaticMarketStates.Add(state);
        }
        if (state.YesOutcomeId != outcomes[0] || state.NoOutcomeId != outcomes[1])
            throw new DomainException("automatic_outcome_binding_changed");
        var savedLatch = IsAutomaticStop(state.StopReason) || state.StopReason is "automatic_lmsr_calculation_failed" or
            "automatic_risk_calculation_failed" ? state.StopReason : null;
        var initialPrice = ProbabilityAtoms(state.B, state.InitialYesPriceBps, state.NetYesContracts, state.NetNoContracts);
        var trial = order.CopyForMatching();
        var trialDirect = directMakers.Select(x => x.CopyForMatching()).ToArray();
        var trialOpposite = complementaryMakers.Select(x => x.CopyForMatching()).ToArray();
        var p2p = supportsMint
            ? matcher.MatchBinaryBuy(trial, trialDirect, trialOpposite, now, finalizeRemainder: false)
            : matcher.Match(trial, trialDirect, now, finalizeRemainder: false);
        var initialRisk = capital is not null && wallets.TryGetValue(capital.AccountId, out var mmWallet)
            ? AutomaticRiskEngine.Calculate(capital.FundedAtoms, checked(mmWallet.AvailableAtoms + mmWallet.ReservedAtoms + capital.ReturnedAtoms),
                positions.GetValueOrDefault((capital.AccountId, outcomes[0]))?.Quantity ?? 0,
                positions.GetValueOrDefault((capital.AccountId, outcomes[1]))?.Quantity ?? 0)
            : new AutomaticRiskSnapshot(0, 0);
        var reason = !configuration.GetValue<bool>("AutomaticMarketMaking:Enabled") ? "automatic_runtime_disabled" :
            !options.AutomaticEnabled ? "automatic_disabled" : capital is null ? "automatic_capital_required" :
            capital.PnlBasisVersion < 1 ? "mm_pnl_basis_legacy" :
            state.B != options.LmsrB || state.InitialYesPriceBps != options.InitialYesPriceAtoms ? "automatic_lmsr_state_in_use" :
            state.StopReason is "automatic_lmsr_calculation_failed" or "automatic_risk_calculation_failed" ||
                IsAutomaticStop(state.StopReason) ? state.StopReason : null;
        if (reason is null)
        {
            var stopped = await (from s in db.AutomaticMarketStates.AsNoTracking()
                join m in db.Markets on s.MarketId equals m.Id join e in db.Events on m.EventId equals e.Id
                where s.StopReason != null select new { s.StopReason, e.CategoryId }).ToArrayAsync(ct);
            reason = stopped.Where(x => IsAutomaticStop(x.StopReason) &&
                (x.StopReason!.StartsWith("automatic_global_", StringComparison.Ordinal) || x.CategoryId == policy.CategoryId))
                .Select(x => x.StopReason).FirstOrDefault();
        }
        if (reason is null && await db.MarketMakerConfigs.AsNoTracking().AnyAsync(x => x.MarketId == market.Id && x.KillSwitch, ct))
            reason = "automatic_kill_switch";
        if (reason is null && !await db.Categories.AsNoTracking().AnyAsync(x => x.Id == policy.CategoryId && x.IsActive, ct))
            reason = "automatic_category_disabled";
        if (reason is null && await MarketMakingControlReadModel.HasIncompletePnlAsync(db, now, ct))
            reason = "mm_pnl_history_incomplete";

        var bands = new List<AutomaticBand>();
        var previouslyStandby = state.Status == "Standby";
        var historyStart = now.AddSeconds(-options.EvaluationWindowSeconds);
        var recent = await db.AutomaticExecutionRecords.AsNoTracking().Where(x => x.MarketId == market.Id &&
            x.CreatedAt >= historyStart && x.CreatedAt <= now).Select(x => new { x.OrderId, x.LiquiditySource, x.GrossAtoms }).ToArrayAsync(ct);
        var p2pRate = AutomaticLiquidityMetrics.P2pFillRate(recent.Where(x => x.LiquiditySource == "P2P").Sum(x => x.GrossAtoms),
            recent.Where(x => x.LiquiditySource == "SmartMM").Sum(x => x.GrossAtoms));
        var enoughHistory = recent.Select(x => x.OrderId).Distinct().Count() >= options.MinimumOrdersForEvaluation;
        var (depth, spread) = await ReadAutomaticLiquidityAsync(order, p2p, ct);
        var healthyBook = options.P2pEnabled && depth >= options.MinimumP2pDepth && spread.HasValue && spread <= options.MaximumSpreadAtoms;
        var reactivation = !healthyBook || (enoughHistory && p2pRate <= options.P2pReactivationThreshold) ||
            trial.IsOpen; // Exhausted locked matching is authoritative over any historical/book estimate.
        var standby = options.AutoSwitching && options.AutoMmDeactivation && !trial.IsOpen && healthyBook &&
            ((enoughHistory && p2pRate >= options.P2pStandbyThreshold) || (previouslyStandby && !reactivation));
        if (reason is null && trial.IsOpen && previouslyStandby &&
            (!options.AutomaticReentry || !options.AutoMmActivation || (options.AutoSwitching && !reactivation)))
            reason = "automatic_standby";
        if (reason is null && trial.IsOpen && !previouslyStandby && !options.AutoMmActivation && state.Status != "Active")
            reason = "automatic_activation_disabled";
        if (reason is null && trial.IsOpen && capital is not null)
        {
            try
            {
                while (true)
                {
                    var observedAt = clock.GetUtcNow();
                    (bands, reason) = await PlanAutomaticBandsAsync(market, trial, policy, capital, state, initialRisk,
                        wallets[capital.AccountId], positions, observedAt, ct);
                    if (MarketMakingControlReadModel.DayStart(observedAt) == MarketMakingControlReadModel.DayStart(clock.GetUtcNow())) break;
                    // No order/state mutation occurred; re-read UTC usage under the same locks after a slow query.
                }
            }
            catch (Exception exception) when (exception is OverflowException or ArithmeticException ||
                exception is DomainException { Message: "automatic_lmsr_calculation_failed" or "automatic_lmsr_parameters_invalid" or "automatic_risk_calculation_failed" })
            {
                bands.Clear(); reason = "automatic_lmsr_calculation_failed";
            }
        }

        var validatedAt = clock.GetUtcNow();
        if (!market.AcceptsOrdersAt(validatedAt)) throw new DomainException("Market is not open for trading.");
        if (MarketMakingControlReadModel.DayStart(now) != MarketMakingControlReadModel.DayStart(validatedAt))
            return await MatchAutomaticAsync(market, order, directMakers, complementaryMakers, supportsMint, policy,
                capital, wallets, positions, reservations, fees, prepareMakers, validatedAt, ct);
        var plannedQuantity = trial.FilledQuantity + bands.Sum(x => x.Quantity);
        var allOrNothing = order.TimeInForce == OrderTimeInForce.FillOrKill || !options.PartialFill;
        if (allOrNothing && plannedQuantity != order.Quantity)
        {
            if (p2p.SelfTradePrevented) order.PreventSelfTrade(now); else order.Cancel(now);
            state.SetStatus(reason is null ? "Active" : "RiskLimited", savedLatch ?? reason, now);
            return new(new([], [], p2p.SelfTradePrevented), [], state, new Dictionary<Guid, AutomaticTrace>(),
                initialPrice, initialRisk.TradingRiskAtoms, "automatic_full_fill_unavailable", now);
        }
        prepareMakers(p2p.Fills.Select(x => x.MakerOrderId).ToHashSet());
        OrderMatchingEngine.ApplyPlan(order, directMakers.Concat(complementaryMakers), p2p, now);
        p2p = OrderMatchingEngine.RebindPlan(order, directMakers.Concat(complementaryMakers), p2p);
        var smartMakers = new List<Order>(); var fills = p2p.TradeFills.ToList();
        var traces = new Dictionary<Guid, AutomaticTrace>();
        var index = p2p.Fills.Count;
        foreach (var band in bands)
        {
            // The transient MM leg only transfers owned inventory/cash. It never appears as a resting quote.
            market.IncrementBookVersion(now);
            var maker = Order.Create(capital!.AccountId, market.Id, order.OutcomeId,
                order.Side == OrderSide.Buy ? OrderSide.Sell : OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
                OrderSource.MarketMaker, band.Price, band.Quantity, Guid.NewGuid(), checked(market.BookVersion + 1), now);
            maker.SnapshotFees(fees);
            if (maker.Side == OrderSide.Sell) positions[(capital.AccountId, order.OutcomeId)].Reserve(band.Quantity);
            else
            {
                var reserved = checked(band.Price * band.Quantity);
                maker.SetReservedAtoms(reserved); wallets[capital.AccountId].Reserve(reserved, now);
                reservations[maker.Id] = band.Price;
                AddJournal(LedgerJournalType.OrderReserve, maker.Id, $"reserve:{maker.Id}", now,
                    (capital.AccountId, LedgerBucket.Available, -reserved), (capital.AccountId, LedgerBucket.Reserved, reserved));
            }
            var fill = Fill.Create(maker, order, band.Quantity, now, index++);
            maker.ApplyFill(band.Quantity, now); order.ApplyFill(band.Quantity, now);
            db.Orders.Add(maker); smartMakers.Add(maker); fills.Add(fill); traces.Add(fill.Id, band.Trace);
            state.Apply(order.OutcomeId, order.Side, band.Quantity, now);
        }
        if (order.IsOpen && (order.TimeInForce == OrderTimeInForce.ImmediateOrCancel || !options.KeepUnfilledOrders)) order.Cancel(now);
        var status = reason is "automatic_runtime_disabled" or "automatic_disabled" or "automatic_kill_switch" ? "Disabled" :
            reason == "automatic_standby" || standby ? "Standby" : reason is not null && order.RemainingQuantity > 0 ? "RiskLimited" : "Active";
        if (IsAutomaticStop(reason) || reason is "automatic_lmsr_calculation_failed" or "automatic_risk_calculation_failed") status = "RiskLimited";
        state.SetStatus(status, savedLatch ?? reason, now);
        return new(new(fills, p2p.CompleteSetExecutions, p2p.SelfTradePrevented), smartMakers, state, traces,
            initialPrice, initialRisk.TradingRiskAtoms, reason, now);
    }

    private async Task<(List<AutomaticBand> Bands, string? Reason)> PlanAutomaticBandsAsync(Market market, Order order,
        AutomaticResolvedPolicy policy, MarketMakerCapital capital, AutomaticMarketState state,
        AutomaticRiskSnapshot initialRisk, WalletAccount wallet,
        Dictionary<(Guid AccountId, Guid OutcomeId), Position> positions, DateTimeOffset now, CancellationToken ct)
    {
        var o = policy.Options; var global = policy.GlobalOptions; var category = policy.CategoryOptions;
        var risks = await MarketMakingControlReadModel.ReadRisksAsync(db, ct);
        var other = risks.Where(x => x.MarketId != market.Id).ToArray();
        var finalLoss = await db.MarketMakerCapitals.SumAsync(x => (long?)x.FinalLossAtoms, ct) ?? 0;
        var allocated = await (from c in db.MarketMakerCapitals.AsNoTracking()
            join m in db.Markets on c.MarketId equals m.Id join e in db.Events on m.EventId equals e.Id
            select new { e.CategoryId, Atoms = c.ReturnedAt == null ? c.FundedAtoms : c.FinalLossAtoms }).ToArrayAsync(ct);
        if (capital.FundedAtoms > o.CapitalAtoms || allocated.Sum(x => x.Atoms) > global.CapitalAtoms ||
            allocated.Where(x => x.CategoryId == policy.CategoryId).Sum(x => x.Atoms) > category.CapitalAtoms)
            return ([], "automatic_capital_limit");
        var maxRisk = new[] { capital.MaxLossAtoms, o.EventRiskLimitAtoms - other.Where(x => x.EventId == market.EventId).Sum(x => x.Risk.WorstLossAtoms),
            Math.Min(o.CategoryRiskLimitAtoms, category.CategoryRiskLimitAtoms) - other.Where(x => x.CategoryId == policy.CategoryId).Sum(x => x.Risk.WorstLossAtoms),
            global.GlobalRiskLimitAtoms - other.Sum(x => x.Risk.WorstLossAtoms) - finalLoss,
            global.CapitalAtoms - other.Sum(x => x.Risk.WorstLossAtoms) - finalLoss }.Min();
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        var categoryUsage = usage.Categories.GetValueOrDefault(policy.CategoryId) ?? new(0, 0, 0, 0, 0);
        var userStart = now.AddSeconds(-o.UserExposureWindowSeconds);
        var userExecutions = db.AutomaticExecutionRecords.Where(x => x.AccountId == order.AccountId &&
            x.LiquiditySource == "SmartMM" && x.CreatedAt <= now);
        var userUsed = await userExecutions.Where(x => x.CreatedAt >= userStart).SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0;
        var globalUserStart = now.AddSeconds(-global.UserExposureWindowSeconds);
        var globalUserUsed = userStart == globalUserStart ? userUsed :
            await userExecutions.Where(x => x.CreatedAt >= globalUserStart).SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0;
        var orderUsed = await db.AutomaticExecutionRecords.Where(x => x.OrderId == order.Id && x.LiquiditySource == "SmartMM")
            .SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0;
        var volumeLeft = new[] { o.MaxMmFillPerOrderAtoms - orderUsed, o.MaxMmExposurePerUserAtoms - userUsed,
            global.MaxMmExposurePerUserAtoms - globalUserUsed,
            global.DailyVolumeLimitAtoms - usage.DailyVolumeAtoms, global.MonthlyVolumeLimitAtoms - usage.MonthlyVolumeAtoms,
            Math.Min(o.DailyVolumeLimitAtoms, category.DailyVolumeLimitAtoms) - categoryUsage.DailyVolumeAtoms,
            Math.Min(o.MonthlyVolumeLimitAtoms, category.MonthlyVolumeLimitAtoms) - categoryUsage.MonthlyVolumeAtoms }.Min();
        var position = positions.GetValueOrDefault((capital.AccountId, order.OutcomeId));
        var availableInventory = position?.FreeQuantity ?? 0;
        var remainingCash = wallet.AvailableAtoms;
        var qy = state.NetYesContracts; var qn = state.NetNoContracts; var risk = initialRisk;
        var yes = order.OutcomeId == state.YesOutcomeId; var bands = new List<AutomaticBand>();
        var bandQuantity = 0L; var bandPrice = 0; var bandRiskBefore = risk.TradingRiskAtoms;
        var bandPriceBefore = ProbabilityAtoms(state.B, state.InitialYesPriceBps, qy, qn);
        long realized = 0, virtualQuantity = position?.Quantity ?? 0, virtualBasis = position?.CostBasisAtoms ?? 0;
        bool reducedRisk = false;
        string? reason = null;
        bool StopsAllow(long pnl) => usage.DailyPnlAtoms + pnl >= -global.DailyStopLossAtoms &&
            usage.MonthlyPnlAtoms + pnl >= -global.MonthlyStopLossAtoms &&
            categoryUsage.DailyPnlAtoms + pnl >= -Math.Min(o.DailyStopLossAtoms, category.DailyStopLossAtoms) &&
            categoryUsage.MonthlyPnlAtoms + pnl >= -Math.Min(o.MonthlyStopLossAtoms, category.MonthlyStopLossAtoms);
        string StopReason(long pnl) => usage.MonthlyPnlAtoms + pnl <= -global.MonthlyStopLossAtoms ? "automatic_global_monthly_stop_loss" :
            categoryUsage.MonthlyPnlAtoms + pnl <= -Math.Min(o.MonthlyStopLossAtoms, category.MonthlyStopLossAtoms) ? "automatic_category_monthly_stop_loss" :
            usage.DailyPnlAtoms + pnl <= -global.DailyStopLossAtoms ? "automatic_global_daily_stop_loss" : "automatic_category_daily_stop_loss";
        if (global.DailyStopLossAtoms <= 0 || global.MonthlyStopLossAtoms <= 0)
            return (bands, "automatic_positive_limits_required");
        if (usage.DailyPnlAtoms <= -global.DailyStopLossAtoms || usage.MonthlyPnlAtoms <= -global.MonthlyStopLossAtoms ||
            categoryUsage.DailyPnlAtoms <= -Math.Min(o.DailyStopLossAtoms, category.DailyStopLossAtoms) ||
            categoryUsage.MonthlyPnlAtoms <= -Math.Min(o.MonthlyStopLossAtoms, category.MonthlyStopLossAtoms))
            return (bands, StopReason(0));
        void Flush()
        {
            if (bandQuantity == 0) return;
            bands.Add(new(bandPrice, bandQuantity, new(bandPriceBefore,
                ProbabilityAtoms(state.B, state.InitialYesPriceBps, qy, qn), bandRiskBefore, risk.TradingRiskAtoms)));
            if (order.Side == OrderSide.Buy)
            {
                var released = bandQuantity == virtualQuantity ? virtualBasis :
                    (long)((decimal)virtualBasis * bandQuantity / virtualQuantity);
                realized = checked(realized + bandPrice * bandQuantity - released);
                virtualQuantity -= bandQuantity; virtualBasis -= released;
            }
            bandQuantity = 0;
        }
        for (long i = 0; i < order.RemainingQuantity; i++)
        {
            var price = LmsrQuoteEngine.NextContractPrice(state.B, state.InitialYesPriceBps, qy, qn, yes,
                order.Side, o.MinimumPriceAtoms, o.MaximumPriceAtoms, o.PriceTickAtoms);
            if (price is null) { reason = "automatic_price_boundary"; break; }
            if (bandQuantity > 0 && bandPrice != price) Flush();
            if (order.Side == OrderSide.Buy ? price > order.LimitPriceAtoms : price < order.LimitPriceAtoms)
            { reason = "automatic_limit_price"; break; }
            if (price > volumeLeft) { reason = "automatic_volume_or_user_limit"; break; }
            if (order.Side == OrderSide.Buy ? availableInventory == 0 : remainingCash < price)
            { reason = "automatic_capital_insufficient"; break; }
            var after = AutomaticRiskEngine.Apply(risk, yes, order.Side, price.Value, 1);
            // When a hedge has reached its minimum risk, retain its risk-reducing portion instead
            // of immediately opening the opposite directional exposure in the same order.
            if (o.RiskReductionPriority && reducedRisk && after.TradingRiskAtoms > risk.TradingRiskAtoms)
            { reason = "automatic_risk_reduction_priority"; break; }
            if (!AutomaticRiskEngine.Allows(risk, after, maxRisk, o.GuaranteedLossProtection))
            { reason = after.GuaranteedLossAtoms > risk.GuaranteedLossAtoms ? "automatic_guaranteed_loss" : "automatic_risk_limit"; break; }
            // Preview the exact final fill band using the same proportional integer basis as SettleSale.
            // Rounded basis is never independently charged per token, so the maximal whole quantity is retained.
            var candidateQuantity = bandQuantity + 1;
            var releasedBasis = order.Side != OrderSide.Buy ? 0 : candidateQuantity == virtualQuantity ? virtualBasis :
                (long)((decimal)virtualBasis * candidateQuantity / virtualQuantity);
            var candidateRealized = order.Side == OrderSide.Buy ? checked(realized + price.Value * candidateQuantity - releasedBasis) : realized;
            if (!StopsAllow(candidateRealized)) { reason = StopReason(candidateRealized); break; }
            if (bandQuantity == 0)
            { bandPrice = price.Value; bandRiskBefore = risk.TradingRiskAtoms; bandPriceBefore = ProbabilityAtoms(state.B, state.InitialYesPriceBps, qy, qn); }
            bandQuantity++; reducedRisk |= after.TradingRiskAtoms < risk.TradingRiskAtoms;
            risk = after; volumeLeft -= price.Value;
            if (order.Side == OrderSide.Buy) availableInventory--; else remainingCash -= price.Value;
            var delta = order.Side == OrderSide.Buy ? 1 : -1;
            if (yes) qy = checked(qy + delta); else qn = checked(qn + delta);
        }
        Flush();
        if (reason is null && (usage.DailyPnlAtoms + realized <= -global.DailyStopLossAtoms ||
            usage.MonthlyPnlAtoms + realized <= -global.MonthlyStopLossAtoms ||
            categoryUsage.DailyPnlAtoms + realized <= -Math.Min(o.DailyStopLossAtoms, category.DailyStopLossAtoms) ||
            categoryUsage.MonthlyPnlAtoms + realized <= -Math.Min(o.MonthlyStopLossAtoms, category.MonthlyStopLossAtoms)))
            reason = StopReason(realized);
        return (bands, reason);
    }

    private void RecordAutomaticExecutions(Order order, AutomaticMatchResult result, DateTimeOffset now)
    {
        foreach (var fill in result.Match.Fills)
        {
            var smart = result.Traces.TryGetValue(fill.Id, out var trace);
            trace ??= new(result.InitialPrice, result.InitialPrice, result.InitialRisk, result.InitialRisk);
            var executedOrder = fill.Kind == FillKind.CompleteSetMint && fill.BuyOrderId != order.Id
                ? result.Match.CompleteSetExecutions.Single(x => x.MakerFill.Id == fill.Id).MakerOrder : order;
            db.AutomaticExecutionRecords.Add(AutomaticExecutionRecord.Create(executedOrder, fill, smart ? "SmartMM" : "P2P",
                trace.PriceBefore, trace.PriceAfter, trace.RiskBefore, trace.RiskAfter, result.Reason, result.State.Status, now));
        }
        if (order.RemainingQuantity > 0 || result.Match.Fills.Count == 0)
            db.AutomaticExecutionRecords.Add(AutomaticExecutionRecord.Create(order, null, "None", result.InitialPrice,
                ProbabilityAtoms(result.State.B, result.State.InitialYesPriceBps, result.State.NetYesContracts, result.State.NetNoContracts),
                result.InitialRisk, result.Traces.Values.LastOrDefault()?.RiskAfter ?? result.InitialRisk,
                result.Reason ?? "automatic_unfilled", result.State.Status, now));
    }

    private async Task<(long Depth, int? Spread)> ReadAutomaticLiquidityAsync(Order taker, MatchingResult planned, CancellationToken ct)
    {
        var book = await db.Orders.AsNoTracking().Where(x => x.MarketId == taker.MarketId && x.Source != OrderSource.MarketMaker &&
            x.AccountId != taker.AccountId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).ToArrayAsync(ct);
        var ids = book.Select(x => x.AccountId).Distinct().ToArray();
        var accounts = await (from w in db.WalletAccounts.AsNoTracking() join u in db.Users on w.OwnerUserId equals (Guid?)u.Id
            where ids.Contains(w.Id) && !u.IsBlocked && w.Kind == WalletAccountKind.User select w).ToDictionaryAsync(x => x.Id, ct);
        var holdings = await db.Positions.AsNoTracking().Where(x => ids.Contains(x.AccountId)).ToDictionaryAsync(x => (x.AccountId, x.OutcomeId), ct);
        var fallback = await EfTradingFeeService.LegacyProfileAsync(db, taker.MarketId, ct);
        var consumed = planned.TradeFills.Select(x => (Id: x.MakerOrderId, x.Quantity))
            .Concat(planned.CompleteSetExecutions.Select(x => (Id: x.MakerOrder.Id, x.Quantity)))
            .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
        var quotes = new List<(OrderSide Side, int Price, long Quantity)>();
        foreach (var resting in book)
        {
            var quantity = resting.RemainingQuantity - consumed.GetValueOrDefault(resting.Id);
            if (quantity <= 0 || !accounts.TryGetValue(resting.AccountId, out var wallet)) continue;
            if (resting.Side == OrderSide.Buy)
            {
                var required = checked((resting.LimitPriceAtoms + TradingFeeCalculator.MaximumPerContract(resting, fallback, true)) * quantity);
                var hold = resting.ReservedAtoms ?? checked(resting.LimitPriceAtoms * resting.RemainingQuantity);
                // The book lock stabilizes the orders; actual execution independently locks and revalidates wallets.
                if (required > checked(wallet.AvailableAtoms + hold * quantity / resting.RemainingQuantity)) continue;
            }
            else if ((holdings.GetValueOrDefault((resting.AccountId, resting.OutcomeId))?.ReservedQuantity ?? 0) < quantity) continue;
            if (resting.OutcomeId == taker.OutcomeId) quotes.Add((resting.Side, resting.LimitPriceAtoms, quantity));
            else if (resting.Side == OrderSide.Buy) quotes.Add((OrderSide.Sell, 10000 - resting.LimitPriceAtoms, quantity));
        }
        var bid = quotes.Where(x => x.Side == OrderSide.Buy).Select(x => (int?)x.Price).Max();
        var ask = quotes.Where(x => x.Side == OrderSide.Sell).Select(x => (int?)x.Price).Min();
        var depth = quotes.Where(x => x.Side != taker.Side && (taker.Side == OrderSide.Buy ? x.Price <= taker.LimitPriceAtoms : x.Price >= taker.LimitPriceAtoms))
            .Sum(x => x.Quantity);
        return (depth, bid.HasValue && ask.HasValue ? ask.Value - bid.Value : null);
    }

    private static int ProbabilityAtoms(decimal b, int initial, long yes, long no) =>
        (int)Math.Round(LmsrQuoteEngine.YesProbability(b, initial, yes, no) * 10_000, MidpointRounding.AwayFromZero);
    private static bool IsAutomaticStop(string? reason) => reason is "automatic_global_daily_stop_loss" or
        "automatic_global_monthly_stop_loss" or "automatic_category_daily_stop_loss" or "automatic_category_monthly_stop_loss";
}
