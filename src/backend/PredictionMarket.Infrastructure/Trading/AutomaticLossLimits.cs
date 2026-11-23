using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed record AutomaticLossLimit(string ScopeKey, string Reason, long Pnl, long Limit, bool Inherited = false)
{
    public bool Reached(long addedPnl = 0) => (decimal)Pnl + addedPnl <= -Limit;
    public bool Exceeded(long addedPnl) => (decimal)Pnl + addedPnl < -Limit;
}

internal static class AutomaticLossLimits
{
    public static bool IsStop(string? reason) => reason is
        "automatic_global_daily_stop_loss" or "automatic_global_monthly_stop_loss" or
        "automatic_category_daily_stop_loss" or "automatic_category_monthly_stop_loss" or
        "automatic_market_daily_stop_loss" or "automatic_market_monthly_stop_loss";

    public static string KeyFor(string reason, Guid categoryId, Guid marketId) =>
        reason.StartsWith("automatic_global_", StringComparison.Ordinal) ? "Global" :
        reason.StartsWith("automatic_category_", StringComparison.Ordinal) ? AutomaticTradingProfile.Key("Category", categoryId) :
        AutomaticTradingProfile.Key("Market", marketId);

    public static async Task<IReadOnlyList<AutomaticLossLimit>> ReadAsync(PredictionMarketDbContext db, Guid marketId,
        AutomaticResolvedPolicy policy, MarketMakingUsageSnapshot usage, DateTimeOffset now, CancellationToken ct)
    {
        var category = usage.Categories.GetValueOrDefault(policy.CategoryId);
        var o = policy.Options;
        var c = policy.CategoryOptions;
        var global = policy.GlobalOptions;
        var categoryKey = AutomaticTradingProfile.Key("Category", policy.CategoryId);
        var result = new List<AutomaticLossLimit>
        {
            new("Global", "automatic_global_monthly_stop_loss", usage.MonthlyPnlAtoms, global.MonthlyStopLossAtoms),
            new("Global", "automatic_global_daily_stop_loss", usage.DailyPnlAtoms, global.DailyStopLossAtoms),
            new(categoryKey, "automatic_category_monthly_stop_loss", category?.MonthlyPnlAtoms ?? 0, c.MonthlyStopLossAtoms, !policy.CategoryMonthlyStopConfigured),
            new(categoryKey, "automatic_category_daily_stop_loss", category?.DailyPnlAtoms ?? 0, c.DailyStopLossAtoms, !policy.CategoryDailyStopConfigured)
        };
        if (policy.MarketDailyStopConfigured || policy.MarketMonthlyStopConfigured)
        {
            var month = MarketMakingControlReadModel.MonthStart(now);
            var day = MarketMakingControlReadModel.DayStart(now);
            var pnl = await (from movement in db.PositionMovements.AsNoTracking()
                join wallet in db.WalletAccounts on movement.FromAccountId equals (Guid?)wallet.Id
                join outcome in db.Outcomes on movement.OutcomeId equals outcome.Id
                where outcome.MarketId == marketId && wallet.Kind == WalletAccountKind.MarketMakerRisk &&
                    movement.CreatedAt >= month && movement.CreatedAt <= now
                group movement by outcome.MarketId into g
                select new { Monthly = g.Sum(x => x.RealizedPnlAtoms ?? 0),
                    Daily = g.Sum(x => x.CreatedAt >= day ? x.RealizedPnlAtoms ?? 0 : 0) }).SingleOrDefaultAsync(ct);
            var marketKey = AutomaticTradingProfile.Key("Market", marketId);
            if (policy.MarketMonthlyStopConfigured)
                result.Add(new(marketKey, "automatic_market_monthly_stop_loss", pnl?.Monthly ?? 0, o.MonthlyStopLossAtoms));
            if (policy.MarketDailyStopConfigured)
                result.Add(new(marketKey, "automatic_market_daily_stop_loss", pnl?.Daily ?? 0, o.DailyStopLossAtoms));
        }
        return result;
    }

    public static async Task<string?> ActiveAsync(PredictionMarketDbContext db, Guid categoryId, Guid marketId, CancellationToken ct)
    {
        var keys = new[] { "Global", AutomaticTradingProfile.Key("Category", categoryId), AutomaticTradingProfile.Key("Market", marketId) };
        var saved = await db.Set<AutomaticLossStop>().AsNoTracking().Where(x => keys.Contains(x.ScopeKey))
            .Select(x => new { x.ScopeKey, x.Reason }).ToDictionaryAsync(x => x.ScopeKey, x => x.Reason, ct);
        foreach (var key in keys)
            if (saved.TryGetValue(key, out var reason)) return reason;
        // Older workers may still have recorded a stop on a market row after the migration.
        var legacy = await (from s in db.AutomaticMarketStates.AsNoTracking()
            join m in db.Markets on s.MarketId equals m.Id join e in db.Events on m.EventId equals e.Id
            where s.StopReason != null && s.StopReason.EndsWith("_stop_loss")
            select new { s.MarketId, e.CategoryId, s.StopReason }).ToArrayAsync(ct);
        return legacy.Where(x => IsStop(x.StopReason) && keys.Contains(KeyFor(x.StopReason!, x.CategoryId, x.MarketId)))
            .Select(x => x.StopReason).FirstOrDefault();
    }

    // Call only after movements have been saved and while the central execution row is still locked.
    public static async Task RecordRealizedAsync(PredictionMarketDbContext db, Market market, DateTimeOffset now, CancellationToken ct)
    {
        var state = await db.AutomaticMarketStates.SingleOrDefaultAsync(x => x.MarketId == market.Id, ct);
        // Classic and Smart share realized global/category P&L, even if this particular wallet
        // traded only Classic. The market's own Smart breaker requires its own funded state.
        if (state is null && !await db.AutomaticMarketStates.AnyAsync(ct)) return;
        var policy = await AutomaticMarketPolicy.LoadAsync(db, market, ct);
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        var limits = await ReadAsync(db, market.Id, policy, usage, now, ct);
        var reached = limits.Where(x => x.Limit > 0 && x.Reached() &&
            (state is not null || !x.ScopeKey.StartsWith("Market:", StringComparison.Ordinal))).ToArray();
        string? reason = null;
        foreach (var group in reached.GroupBy(x => x.ScopeKey))
        {
            var stop = group.First();
            // An inherited category ceiling hit together with the identical global ceiling is one global stop.
            if (group.All(x => x.Inherited &&
                reached.Any(g => g.ScopeKey == "Global" && g.Limit == x.Limit &&
                    g.Reason.Replace("global", "category", StringComparison.Ordinal) == x.Reason))) continue;
            if (!await db.Set<AutomaticLossStop>().AnyAsync(x => x.ScopeKey == stop.ScopeKey, ct))
                db.Add(AutomaticLossStop.Create(stop.ScopeKey, stop.Reason, now));
            reason ??= stop.Reason;
        }
        if (reason is null) return;
        state?.SetStatus("RiskLimited", reason, now);
        await db.SaveChangesAsync(ct);
    }
}
