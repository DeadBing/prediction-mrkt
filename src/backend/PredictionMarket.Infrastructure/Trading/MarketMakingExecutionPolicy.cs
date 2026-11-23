using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

// All callers hold shared platform safety, the market lock and central settings row before wallet locks.
// The callback simulates each permitted fill before matching mutates orders or the ledger.
internal sealed class MarketMakingExecutionPolicy
{
    private readonly PlaceOrderCommand command;
    private readonly MarketMakingLimits global;
    private readonly MarketMakingLimits category;
    private readonly MarketMakerCapital? capital;
    private readonly TradingFeeProfile fees;
    private MarketMakerRisk? risk;
    private readonly long otherGlobalRisk;
    private readonly long otherEventRisk;
    private readonly long otherCategoryRisk;
    private long dailyVolume, monthlyVolume, categoryDailyVolume, categoryMonthlyVolume;
    private long dailyPnl, monthlyPnl, categoryDailyPnl, categoryMonthlyPnl;
    private readonly Dictionary<Guid, long> participantNotional;
    private readonly Dictionary<Guid, (long Quantity, long Basis)> inventory;
    public bool Enabled { get; }
    public string? Error { get; }

    private MarketMakingExecutionPolicy(PlaceOrderCommand command, MarketMakingLimits global,
        MarketMakingLimits category, MarketMakerCapital? capital, MarketMakerRisk? risk,
        long otherGlobalRisk, long otherEventRisk, long otherCategoryRisk, MarketMakingUsageSnapshot usage,
        MarketMakingCategoryUsage categoryUsage, Dictionary<Guid, long> participantNotional,
        Dictionary<Guid, (long Quantity, long Basis)> inventory, TradingFeeProfile fees, bool enabled, string? error)
    {
        this.command = command; this.global = global; this.category = category; this.capital = capital; this.risk = risk;
        this.otherGlobalRisk = otherGlobalRisk; this.otherEventRisk = otherEventRisk; this.otherCategoryRisk = otherCategoryRisk;
        dailyVolume = usage.DailyVolumeAtoms; monthlyVolume = usage.MonthlyVolumeAtoms;
        dailyPnl = usage.DailyPnlAtoms; monthlyPnl = usage.MonthlyPnlAtoms;
        categoryDailyVolume = categoryUsage.DailyVolumeAtoms; categoryMonthlyVolume = categoryUsage.MonthlyVolumeAtoms;
        categoryDailyPnl = categoryUsage.DailyPnlAtoms; categoryMonthlyPnl = categoryUsage.MonthlyPnlAtoms;
        this.participantNotional = participantNotional; this.inventory = inventory; this.fees = fees; Enabled = enabled; Error = error;
    }

    public static async Task<MarketMakingExecutionPolicy> LoadAsync(PredictionMarketDbContext db, Market market,
        PlaceOrderCommand command, IReadOnlyCollection<Order> makers, DateTimeOffset now, CancellationToken ct)
    {
        var fees = await EfTradingFeeService.ProfileAsync(db, market.Id, ct);
        var settings = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == SystemTradingSettings.SingletonId, ct);
        var categoryId = await db.Events.Where(x => x.Id == market.EventId).Select(x => x.CategoryId).SingleAsync(ct);
        var categorySettings = await db.MarketMakingCategorySettings.AsNoTracking().SingleOrDefaultAsync(x => x.CategoryId == categoryId, ct);
        var categoryActive = await db.Categories.AsNoTracking().AnyAsync(x => x.Id == categoryId && x.IsActive, ct);
        var profiles = await db.RiskProfiles.AsNoTracking().Where(x => x.Id == (settings == null ? null : settings.RiskProfileId) ||
            x.Id == (categorySettings == null ? null : (Guid?)categorySettings.RiskProfileId)).ToListAsync(ct);
        var global = MarketMakingControlReadModel.Limits(profiles.SingleOrDefault(x => x.Id == settings?.RiskProfileId));
        global = await AutomaticMarketPolicy.SharedClassicGlobalLimitsAsync(db, global, ct);
        var category = MarketMakingControlReadModel.Effective(global,
            MarketMakingControlReadModel.Overrides(profiles.SingleOrDefault(x => x.Id == categorySettings?.RiskProfileId)));
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        var categoryUsage = usage.Categories.GetValueOrDefault(categoryId) ?? new MarketMakingCategoryUsage(0, 0, 0, 0, 0);
        var risks = await MarketMakingControlReadModel.ReadRisksAsync(db, ct);
        var current = risks.SingleOrDefault(x => x.MarketId == market.Id);
        var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == market.Id && x.ReturnedAt == null, ct);
        var inventory = capital is null ? new Dictionary<Guid, (long, long)>() :
            await db.Positions.AsNoTracking().Where(x => x.AccountId == capital.AccountId)
                .ToDictionaryAsync(x => x.OutcomeId, x => new ValueTuple<long, long>(x.Quantity, x.CostBasisAtoms), ct);
        var participantIds = command.Source == OrderSource.MarketMaker
            ? makers.Where(x => x.Source != OrderSource.MarketMaker).Select(x => x.Id).ToArray() : [];
        var previous = await db.Fills.AsNoTracking().Where(x => participantIds.Contains(x.BuyOrderId) ||
                (x.SellOrderId.HasValue && participantIds.Contains(x.SellOrderId.Value)))
            .Where(x => db.Orders.Any(o => (o.Id == x.BuyOrderId || o.Id == x.SellOrderId) && o.Source == OrderSource.MarketMaker))
            .Select(x => new { x.BuyOrderId, x.SellOrderId, x.GrossAtoms }).ToArrayAsync(ct);
        var notionals = participantIds.ToDictionary(x => x, id => previous.Where(x => x.BuyOrderId == id || x.SellOrderId == id).Sum(x => x.GrossAtoms));
        var unknownPnl = await MarketMakingControlReadModel.HasIncompletePnlAsync(db, now, ct);
        var error = settings?.Mode != SystemTradingSettings.ExchangeWithMm ? "mm_exchange_only" :
            categorySettings?.Enabled != true || !categoryActive ? "mm_category_disabled" : capital is null || current is null ? "mm_capital_approval_required" :
            capital.PnlBasisVersion < 1 ? "mm_pnl_basis_legacy" : unknownPnl ? "mm_pnl_history_incomplete" : StopLoss(global, usage.DailyPnlAtoms, usage.MonthlyPnlAtoms) ??
                StopLoss(category, categoryUsage.DailyPnlAtoms, categoryUsage.MonthlyPnlAtoms);
        return new(command, global, category, capital, current?.Risk,
            risks.Where(x => x.MarketId != market.Id).Sum(x => x.Risk.WorstLossAtoms),
            risks.Where(x => x.MarketId != market.Id && x.EventId == market.EventId).Sum(x => x.Risk.WorstLossAtoms),
            risks.Where(x => x.MarketId != market.Id && x.CategoryId == categoryId).Sum(x => x.Risk.WorstLossAtoms),
            usage, categoryUsage, notionals, inventory, fees, error is null, error);
    }

    internal static string? StopLoss(MarketMakingLimits limits, long daily, long monthly) =>
        limits.MonthlyStopLossAtoms <= 0 || limits.DailyStopLossAtoms <= 0 ? "mm_positive_limits_required" :
        monthly < 0 && -monthly >= limits.MonthlyStopLossAtoms ? "mm_monthly_stop_loss" :
        daily < 0 && -daily >= limits.DailyStopLossAtoms ? "mm_daily_stop_loss" : null;

    public long Allow(Order maker, int priceAtoms, long requestedQuantity, Guid takerOrderId)
    {
        if (command.Source != OrderSource.MarketMaker && maker.Source != OrderSource.MarketMaker) return requestedQuantity;
        if (!Enabled || risk is null || capital is null ||
            (command.Source == OrderSource.MarketMaker && maker.Source == OrderSource.MarketMaker) ||
            StopLoss(global, dailyPnl, monthlyPnl) is not null || StopLoss(category, categoryDailyPnl, categoryMonthlyPnl) is not null) return 0;
        var mmAccount = command.Source == OrderSource.MarketMaker ? command.AccountId : maker.AccountId;
        if (mmAccount != capital.AccountId) return 0;
        var participantId = command.Source == OrderSource.MarketMaker ? maker.Id : takerOrderId;
        var side = command.Source == OrderSource.MarketMaker ? command.Side : maker.Side;
        var remaining = new[] {
            Math.Max(0, global.DailyVolumeLimitAtoms - dailyVolume), Math.Max(0, global.MonthlyVolumeLimitAtoms - monthlyVolume),
            Math.Max(0, category.DailyVolumeLimitAtoms - categoryDailyVolume), Math.Max(0, category.MonthlyVolumeLimitAtoms - categoryMonthlyVolume),
            Math.Max(0, Math.Min(global.MaxOrderSizeAtoms, category.MaxOrderSizeAtoms) - participantNotional.GetValueOrDefault(participantId))
        }.Min();
        var quantity = Math.Min(requestedQuantity, remaining / priceAtoms);
        var currentRisk = risk.WorstLossAtoms;
        var maxRisk = new[] { Math.Max(currentRisk, capital.MaxLossAtoms),
            Math.Max(currentRisk, Math.Min(global.GlobalRiskLimitAtoms, global.CapitalAtoms) - otherGlobalRisk),
            Math.Max(currentRisk, Math.Min(global.EventRiskLimitAtoms, category.EventRiskLimitAtoms) - otherEventRisk),
            Math.Max(currentRisk, Math.Min(category.GlobalRiskLimitAtoms, category.CapitalAtoms) - otherCategoryRisk) }.Min();
        var feeRate = command.Source == OrderSource.MarketMaker ? fees.TakerFeeRate : fees.MakerFeeRate;
        var execution = new MarketMakerRiskOrder(command.OutcomeId, side, priceAtoms, quantity, feeRate);
        quantity = MarketMakerRiskCalculator.AllowedQuantity(risk, maxRisk, execution);
        var position = inventory.GetValueOrDefault(command.OutcomeId);
        long Pnl(long amount) => side == OrderSide.Buy || amount == 0 ? 0 : checked(amount * priceAtoms -
            TradingFeeCalculator.Calculate(priceAtoms, amount, feeRate) -
            (amount == position.Quantity ? position.Basis : (long)((decimal)position.Basis * amount / position.Quantity)));
        bool WithinStopLoss(long amount)
        {
            var pnl = Pnl(amount);
            return dailyPnl + pnl >= Math.Min(dailyPnl, -global.DailyStopLossAtoms) &&
                monthlyPnl + pnl >= Math.Min(monthlyPnl, -global.MonthlyStopLossAtoms) &&
                categoryDailyPnl + pnl >= Math.Min(categoryDailyPnl, -category.DailyStopLossAtoms) &&
                categoryMonthlyPnl + pnl >= Math.Min(categoryMonthlyPnl, -category.MonthlyStopLossAtoms);
        }
        if (quantity > 0 && !WithinStopLoss(quantity))
        {
            long lower = 0, upper = quantity;
            while (lower < upper)
            {
                var middle = lower + (upper - lower + 1) / 2;
                if (WithinStopLoss(middle)) lower = middle; else upper = middle - 1;
            }
            quantity = lower;
        }
        if (quantity == 0) return 0;
        var notional = checked(priceAtoms * quantity);
        var fee = TradingFeeCalculator.Calculate(priceAtoms, quantity, feeRate);
        var realized = Pnl(quantity);
        inventory[command.OutcomeId] = side == OrderSide.Buy
            ? (checked(position.Quantity + quantity), checked(position.Basis + notional + fee))
            : (position.Quantity - quantity, position.Basis - (notional - fee - realized));
        dailyPnl += realized; monthlyPnl += realized; categoryDailyPnl += realized; categoryMonthlyPnl += realized;
        dailyVolume += notional; monthlyVolume += notional; categoryDailyVolume += notional; categoryMonthlyVolume += notional;
        participantNotional[participantId] = checked(participantNotional.GetValueOrDefault(participantId) + notional);
        risk = MarketMakerRiskCalculator.ApplyExecution(risk, execution with { Quantity = quantity });
        return quantity;
    }
}
