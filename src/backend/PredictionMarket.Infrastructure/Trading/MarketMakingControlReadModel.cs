using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

public sealed record MarketMakingCategoryUsage(long DailyVolumeAtoms, long MonthlyVolumeAtoms,
    long DailyPnlAtoms, long MonthlyPnlAtoms, int ActiveMmOrders);
public sealed record MarketMakingUsageSnapshot(long DailyVolumeAtoms, long MonthlyVolumeAtoms,
    long DailyPnlAtoms, long MonthlyPnlAtoms, int ActiveMmOrders,
    IReadOnlyDictionary<Guid, MarketMakingCategoryUsage> Categories);
public sealed record MarketMakingMarketRisk(Guid MarketId, Guid EventId, Guid CategoryId, Guid AccountId,
    long FundedAtoms, long AvailableAtoms, long ReservedAtoms, MarketMakerRisk Risk);

public static class MarketMakingControlReadModel
{
    public static DateTimeOffset DayStart(DateTimeOffset now) => new(now.UtcDateTime.Date, TimeSpan.Zero);
    public static DateTimeOffset MonthStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);

    // Caller holds the shared safety gate and settings row. Cancellation runs afterwards outside this transaction.
    public static async Task<bool> EnforceAutomaticStopsAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var settings = await db.SystemTradingSettings.SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (settings?.Mode != SystemTradingSettings.ExchangeWithMm) return false;
        var profile = settings.RiskProfileId is { } profileId
            ? await db.RiskProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profileId, ct) : null;
        var limits = Limits(profile); var usage = await ReadUsageAsync(db, now, ct); var month = MonthStart(now);
        string? globalReason = null; DateTimeOffset? globalUntil = null;
        var safety = await db.PlatformSafetyStates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, ct);
        if (safety?.IsStopped == true || (safety is null && db.Database.IsNpgsql())) globalReason = "mm_platform_stopped";
        else if (profile is null) globalReason = "mm_risk_engine_not_ready";
        else if (limits.DailyStopLossAtoms <= 0 || limits.MonthlyStopLossAtoms <= 0) globalReason = "mm_positive_limits_required";
        else if (await db.MarketMakerCapitals.AnyAsync(x => x.ReturnedAt == null && x.PnlBasisVersion < 1, ct))
            globalReason = "mm_pnl_basis_reconciliation_required";
        else if (await HasIncompletePnlAsync(db, now, ct)) globalReason = "mm_pnl_history_unavailable";
        else if (await db.WalletAccounts.AnyAsync(x => x.Kind == WalletAccountKind.MarketMakerRisk &&
                     (x.AvailableAtoms < 0 || x.ReservedAtoms < 0), ct)) globalReason = "mm_ledger_unhealthy";
        else if (await db.MarketMakerCapitals.AnyAsync(x => x.ReturnedAt == null &&
                     !db.WalletAccounts.Any(w => w.Id == x.AccountId && w.Kind == WalletAccountKind.MarketMakerRisk), ct))
            globalReason = "mm_risk_engine_not_ready";
        else if (limits.MonthlyStopLossAtoms > 0 && usage.MonthlyPnlAtoms <= -limits.MonthlyStopLossAtoms)
            globalReason = "mm_monthly_stop_loss_reached";
        else if (limits.DailyStopLossAtoms > 0 && usage.DailyPnlAtoms <= -limits.DailyStopLossAtoms)
        { globalReason = "mm_daily_stop_loss_reached"; globalUntil = DayStart(now).AddDays(1); }
        var stopped = false;
        if (globalReason is not null)
        {
            settings.Stop(globalReason, now, globalUntil); stopped = true;
            AuditStop(db, null, settings.Revision, globalReason, globalUntil, now);
        }
        var categories = await (from category in db.MarketMakingCategorySettings
                                join categoryProfile in db.RiskProfiles on category.RiskProfileId equals categoryProfile.Id
                                where category.Enabled
                                select new { Settings = category, Profile = categoryProfile }).ToArrayAsync(ct);
        foreach (var row in categories)
        {
            var effective = Effective(limits, Overrides(row.Profile));
            var used = usage.Categories.GetValueOrDefault(row.Settings.CategoryId);
            string? reason = null; DateTimeOffset? until = null;
            if (effective.MonthlyStopLossAtoms <= 0 || effective.DailyStopLossAtoms <= 0) reason = "mm_positive_limits_required";
            else if (effective.MonthlyStopLossAtoms > 0 && (used?.MonthlyPnlAtoms ?? 0) <= -effective.MonthlyStopLossAtoms)
                reason = "mm_category_monthly_stop_loss_reached";
            else if (effective.DailyStopLossAtoms > 0 && (used?.DailyPnlAtoms ?? 0) <= -effective.DailyStopLossAtoms)
            { reason = "mm_category_daily_stop_loss_reached"; until = DayStart(now).AddDays(1); }
            if (reason is null) continue;
            if (!stopped) settings.Touch(now);
            row.Settings.Stop(reason, now, until); stopped = true;
            AuditStop(db, row.Settings.CategoryId, settings.Revision, reason, until, now);
        }
        if (stopped) await db.SaveChangesAsync(ct);
        return stopped;
    }

    private static void AuditStop(PredictionMarketDbContext db, Guid? categoryId, long revision, string reason,
        DateTimeOffset? dailyPausedUntil, DateTimeOffset now) => db.OutboxMessages.Add(OutboxMessage.CreateSystem(
            "system.market-making-stopped", JsonSerializer.Serialize(new { categoryId, revision, reason, dailyPausedUntil,
                before = SystemTradingSettings.ExchangeWithMm, after = SystemTradingSettings.ExchangeOnly, timestamp = now }), now));

    // A dedicated existing settings row serializes MM limits without reversing Treasury's sorted wallet order.
    public static async Task AcquireExecutionLockAsync(PredictionMarketDbContext db, CancellationToken ct, bool allowMissing = false)
    {
        if (!db.Database.IsNpgsql()) return;
        var settings = await db.SystemTradingSettings.FromSqlInterpolated(
            $"SELECT * FROM system_trading_settings WHERE \"Id\" = {SystemTradingSettings.SingletonId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (settings is null && !allowMissing) throw new DomainException("mm_settings_unavailable");
    }

    public static Task<bool> HasIncompletePnlAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var month = MonthStart(now);
        return (from movement in db.PositionMovements.AsNoTracking()
                join wallet in db.WalletAccounts on movement.FromAccountId equals (Guid?)wallet.Id
                where wallet.Kind == WalletAccountKind.MarketMakerRisk && movement.CreatedAt >= month && movement.CreatedAt <= now &&
                    (movement.RealizedPnlAtoms == null || db.MarketMakerCapitals.Any(capital => capital.AccountId == wallet.Id && capital.PnlBasisVersion < 1))
                select movement.Id).AnyAsync(ct);
    }

    public static MarketMakingLimits Limits(RiskProfile? profile) => new(profile?.CapitalAtoms ?? 0,
        profile?.GlobalRiskLimitAtoms ?? 0, profile?.EventRiskLimitAtoms ?? 0, profile?.DailyVolumeLimitAtoms ?? 0,
        profile?.MonthlyVolumeLimitAtoms ?? 0, profile?.MaxOrderSizeAtoms ?? 0,
        profile?.DailyStopLossAtoms ?? 0, profile?.MonthlyStopLossAtoms ?? 0);
    public static MarketMakingLimitOverrides Overrides(RiskProfile? profile) => new(profile?.CapitalAtoms,
        profile?.GlobalRiskLimitAtoms, profile?.EventRiskLimitAtoms, profile?.DailyVolumeLimitAtoms,
        profile?.MonthlyVolumeLimitAtoms, profile?.MaxOrderSizeAtoms, profile?.DailyStopLossAtoms, profile?.MonthlyStopLossAtoms);
    public static MarketMakingLimits Effective(MarketMakingLimits global, MarketMakingLimitOverrides category) => new(
        Math.Min(global.CapitalAtoms, category.CapitalAtoms ?? global.CapitalAtoms),
        Math.Min(global.GlobalRiskLimitAtoms, category.GlobalRiskLimitAtoms ?? global.GlobalRiskLimitAtoms),
        Math.Min(global.EventRiskLimitAtoms, category.EventRiskLimitAtoms ?? global.EventRiskLimitAtoms),
        Math.Min(global.DailyVolumeLimitAtoms, category.DailyVolumeLimitAtoms ?? global.DailyVolumeLimitAtoms),
        Math.Min(global.MonthlyVolumeLimitAtoms, category.MonthlyVolumeLimitAtoms ?? global.MonthlyVolumeLimitAtoms),
        Math.Min(global.MaxOrderSizeAtoms, category.MaxOrderSizeAtoms ?? global.MaxOrderSizeAtoms),
        Math.Min(global.DailyStopLossAtoms, category.DailyStopLossAtoms ?? global.DailyStopLossAtoms),
        Math.Min(global.MonthlyStopLossAtoms, category.MonthlyStopLossAtoms ?? global.MonthlyStopLossAtoms));

    public static async Task<IReadOnlyList<MarketMakingMarketRisk>> ReadRisksAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        var capitals = await (from capital in db.MarketMakerCapitals.AsNoTracking()
                              join wallet in db.WalletAccounts on capital.AccountId equals wallet.Id
                              join market in db.Markets on capital.MarketId equals market.Id
                              join occurrence in db.Events on market.EventId equals occurrence.Id
                              where capital.ReturnedAt == null || capital.FinalLossAtoms > 0
                              select new { capital.MarketId, market.EventId, occurrence.CategoryId, capital.AccountId,
                                  FundedAtoms = capital.ReturnedAt == null ? capital.FundedAtoms : capital.FinalLossAtoms,
                                  ReturnedAtoms = capital.ReturnedAt == null ? capital.ReturnedAtoms : 0,
                                  AvailableAtoms = capital.ReturnedAt == null ? wallet.AvailableAtoms : 0,
                                  ReservedAtoms = capital.ReturnedAt == null ? wallet.ReservedAtoms : 0 }).ToArrayAsync(ct);
        var quantities = await (from capital in db.MarketMakerCapitals.AsNoTracking()
                                join market in db.Markets on capital.MarketId equals market.Id
                                join outcome in db.Outcomes on market.Id equals outcome.MarketId
                                where capital.ReturnedAt == null || capital.FinalLossAtoms > 0
                                select new { capital.MarketId, outcome.Id, Quantity = capital.ReturnedAt != null || market.Status == MarketStatus.Settled || market.Status == MarketStatus.Cancelled ? 0 : db.Positions
                                    .Where(p => p.AccountId == capital.AccountId && p.OutcomeId == outcome.Id)
                                    .Select(p => (long?)p.Quantity).FirstOrDefault() ?? 0 }).ToArrayAsync(ct);
        var byMarket = quantities.GroupBy(x => x.MarketId).ToDictionary(x => x.Key, x => x.ToDictionary(y => y.Id, y => y.Quantity));
        return capitals.Select(x => new MarketMakingMarketRisk(x.MarketId, x.EventId, x.CategoryId, x.AccountId,
            x.FundedAtoms, x.AvailableAtoms, x.ReservedAtoms, MarketMakerRiskCalculator.Calculate(x.FundedAtoms,
                checked(x.AvailableAtoms + x.ReservedAtoms + x.ReturnedAtoms), byMarket.GetValueOrDefault(x.MarketId) ?? [], []))).ToArray();
    }

    public static async Task<MarketMakingUsageSnapshot> ReadUsageAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var day = DayStart(now); var month = MonthStart(now);
        var volumes = await (from fill in db.Fills.AsNoTracking()
                             join market in db.Markets on fill.MarketId equals market.Id
                             join occurrence in db.Events on market.EventId equals occurrence.Id
                             where fill.CreatedAt >= month && fill.CreatedAt <= now &&
                                 db.Orders.Any(o => (o.Id == fill.MakerOrderId || o.Id == fill.TakerOrderId) && o.Source == OrderSource.MarketMaker)
                             group fill by occurrence.CategoryId into g
                             select new { CategoryId = g.Key, Monthly = g.Sum(x => x.GrossAtoms),
                                 Daily = g.Where(x => x.CreatedAt >= day).Sum(x => (long?)x.GrossAtoms) ?? 0 }).ToArrayAsync(ct);
        var pnl = await (from movement in db.PositionMovements.AsNoTracking()
                         join wallet in db.WalletAccounts on movement.FromAccountId equals (Guid?)wallet.Id
                         join outcome in db.Outcomes on movement.OutcomeId equals outcome.Id
                         join market in db.Markets on outcome.MarketId equals market.Id
                         join occurrence in db.Events on market.EventId equals occurrence.Id
                         where wallet.Kind == WalletAccountKind.MarketMakerRisk && movement.CreatedAt >= month && movement.CreatedAt <= now
                         group movement by occurrence.CategoryId into g
                         select new { CategoryId = g.Key, Monthly = g.Sum(x => x.RealizedPnlAtoms ?? 0),
                             Daily = g.Where(x => x.CreatedAt >= day).Sum(x => x.RealizedPnlAtoms ?? 0) }).ToArrayAsync(ct);
        var active = await (from order in db.Orders.AsNoTracking()
                            join market in db.Markets on order.MarketId equals market.Id
                            join occurrence in db.Events on market.EventId equals occurrence.Id
                            where order.Source == OrderSource.MarketMaker &&
                                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)
                            group order by occurrence.CategoryId into g
                            select new { CategoryId = g.Key, Count = g.Count() }).ToArrayAsync(ct);
        var volumeMap = volumes.ToDictionary(x => x.CategoryId); var pnlMap = pnl.ToDictionary(x => x.CategoryId);
        var activeMap = active.ToDictionary(x => x.CategoryId);
        var categories = volumeMap.Keys.Concat(pnlMap.Keys).Concat(activeMap.Keys).Distinct().ToDictionary(x => x,
            x => new MarketMakingCategoryUsage(volumeMap.GetValueOrDefault(x)?.Daily ?? 0, volumeMap.GetValueOrDefault(x)?.Monthly ?? 0,
                pnlMap.GetValueOrDefault(x)?.Daily ?? 0, pnlMap.GetValueOrDefault(x)?.Monthly ?? 0, activeMap.GetValueOrDefault(x)?.Count ?? 0));
        return new(volumes.Sum(x => x.Daily), volumes.Sum(x => x.Monthly), pnl.Sum(x => x.Daily), pnl.Sum(x => x.Monthly),
            active.Sum(x => x.Count), categories);
    }
}
