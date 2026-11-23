using PredictionMarket.Infrastructure.Administration;
using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfMarketMakingControlService(PredictionMarketDbContext db, IOrderCommandService orders,
    IConfiguration configuration, TimeProvider clock, IMarketSettlementService settlements) : IMarketMakingControlService
{
    public async Task<MarketMakingSnapshot> GetAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        var snapshot = await SnapshotAsync(actorId, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return snapshot;
    }

    public async Task<MarketMakingSnapshot> SaveAsync(Guid actorId, MarketMakingSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // Exclusive existing safety gate excludes all in-flight MM commands before changing their configuration.
        await PlatformSafetyGate.AcquireExclusiveAsync(db, cancellationToken);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken,
            allowMissing: request.Mode == SystemTradingSettings.ExchangeOnly);
        db.ChangeTracker.Clear();
        if (!await AdminActors.IsActiveSuperAdminAsync(db, actorId, cancellationToken))
            throw new DomainException("mm_super_admin_required");
        var settings = await db.SystemTradingSettings.SingleOrDefaultAsync(x => x.Id == SystemTradingSettings.SingletonId, cancellationToken);
        if ((settings?.Revision ?? 0) != request.ExpectedRevision) throw new DomainException("mm_settings_revision_conflict");
        var before = await SnapshotAsync(actorId, cancellationToken);
        var now = clock.GetUtcNow();
        if (settings?.DailyPausedUntil > now && request.Mode == SystemTradingSettings.ExchangeWithMm)
            throw new DomainException("mm_daily_pause_active");
        var categories = await db.Categories.AsNoTracking().ToArrayAsync(cancellationToken);
        if (request.Categories.Any(x => !categories.Any(c => c.Id == x.CategoryId) ||
            (x.Enabled && !categories.Any(c => c.Id == x.CategoryId && c.IsActive)))) throw new DomainException("mm_category_invalid");
        var existingCategories = await db.MarketMakingCategorySettings.ToDictionaryAsync(x => x.CategoryId, cancellationToken);
        var activating = request.Mode == SystemTradingSettings.ExchangeWithMm &&
            (before.Settings.Mode != SystemTradingSettings.ExchangeWithMm || request.Categories.Any(x => x.Enabled &&
                !before.Categories.Any(c => c.CategoryId == x.CategoryId && c.Enabled)));
        foreach (var category in request.Categories.Where(x => x.Enabled))
            if (existingCategories.GetValueOrDefault(category.CategoryId)?.DailyPausedUntil > now)
                throw new DomainException("mm_daily_pause_active");
        if (activating && !request.ConfirmActivation) throw new DomainException("mm_activation_confirmation_required");
        if (Increased(request.Limits, before.Settings.Limits) || request.Categories.Any(x =>
            Increased(MarketMakingControlReadModel.Effective(request.Limits, x.Overrides),
                before.Categories.Single(c => c.CategoryId == x.CategoryId).EffectiveLimits)))
            if (!request.ConfirmRiskIncrease) throw new DomainException("mm_risk_increase_confirmation_required");
        if (activating)
        {
            var blockers = await ActivationBlockersAsync(request.Limits, request.QuoteLevels, request.BaseQuoteSize,
                request.Categories.Where(x => x.Enabled).Select(x => x.CategoryId).ToArray(), now, cancellationToken,
                request.Categories.ToDictionary(x => x.CategoryId, x => MarketMakingControlReadModel.Effective(request.Limits, x.Overrides)));
            if (blockers.Count > 0) throw new DomainException(string.Join("; ", blockers));
        }
        settings ??= SystemTradingSettings.Create(now);
        if (db.Entry(settings).State == EntityState.Detached) db.SystemTradingSettings.Add(settings);
        var version = checked(settings.Revision + 1);
        var global = Profile(null, version, actorId, now, new(request.Limits.CapitalAtoms, request.Limits.GlobalRiskLimitAtoms,
            request.Limits.EventRiskLimitAtoms, request.Limits.DailyVolumeLimitAtoms, request.Limits.MonthlyVolumeLimitAtoms,
            request.Limits.MaxOrderSizeAtoms, request.Limits.DailyStopLossAtoms, request.Limits.MonthlyStopLossAtoms));
        db.RiskProfiles.Add(global);
        settings.Update(request.Mode, global.Id, request.QuoteLevels, request.BaseQuoteSize, now);
        foreach (var category in categories)
        {
            var input = request.Categories.SingleOrDefault(x => x.CategoryId == category.Id)
                ?? new MarketMakingCategoryRequest(category.Id, false, new());
            var profile = Profile(category.Id, version, actorId, now, input.Overrides); db.RiskProfiles.Add(profile);
            if (existingCategories.TryGetValue(category.Id, out var current)) current.Update(input.Enabled, profile.Id, now);
            else db.MarketMakingCategorySettings.Add(MarketMakingCategorySettings.Create(category.Id, input.Enabled, profile.Id, now));
        }
        if (activating)
        {
            var selectedIds = request.Categories.Where(x => x.Enabled).Select(x => x.CategoryId).ToArray();
            var classicIds = await AutomaticMarketPolicy.ClassicMarketsAsync(db, now, cancellationToken);
            var prepared = await (from config in db.MarketMakerConfigs
                                  join capital in db.MarketMakerCapitals on config.MarketId equals capital.MarketId
                                  join market in db.Markets on config.MarketId equals market.Id
                                  join occurrence in db.Events on market.EventId equals occurrence.Id
                                  where classicIds.Contains(capital.MarketId) && capital.ReturnedAt == null && capital.PnlBasisVersion >= 1 &&
                                      selectedIds.Contains(occurrence.CategoryId) && !config.KillSwitch &&
                                      market.Status == MarketStatus.Open && market.OpensAt <= now && market.ClosesAt > now &&
                                      (market.TradingClosesAt == null || market.TradingClosesAt > now) && market.TradingEndedAt == null
                                  select config).ToArrayAsync(cancellationToken);
            foreach (var config in prepared) config.Update(true, config.SpreadAtoms, config.Levels, config.LevelSpacingAtoms,
                config.QuoteSize, config.MaxCashBudgetAtoms, config.MaxInventoryPerOutcome, now);
        }
        var reason = request.Reason.Trim();
        db.MarketMakingSettingsHistories.Add(MarketMakingSettingsHistory.Create(version, actorId, reason,
            JsonSerializer.Serialize(new { before.Settings, before.Categories }), JsonSerializer.Serialize(request), now));
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.market-making-settings", JsonSerializer.Serialize(new
        { actorId, entityType = "system-trading-settings", entityId = "1", action = "configure", reason,
            before = before.Settings.Mode, after = request.Mode, revision = version, timestamp = now }), now));
        await db.SaveChangesAsync(cancellationToken);
        await MarketMakingControlReadModel.EnforceAutomaticStopsAsync(db, now, cancellationToken);
        // Cancel old quotes on any configuration change; the worker replans under the new version and limits.
        var active = await db.Orders.AsNoTracking().Where(x => x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .OrderBy(x => x.MarketId).ThenBy(x => x.Id).Select(x => new { x.Id, x.AccountId }).ToArrayAsync(cancellationToken);
        foreach (var order in active) await orders.CancelAsync(order.AccountId, order.Id, cancellationToken);
        var snapshot = await SnapshotAsync(actorId, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return snapshot;
    }

    private async Task<MarketMakingSnapshot> SnapshotAsync(Guid actorId, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var runtime = MarketMakerRuntimeOptions.Read(configuration);
        var settings = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        var profile = settings?.RiskProfileId is { } id ? await db.RiskProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        var limits = MarketMakingControlReadModel.Limits(profile);
        var risk = await MarketMakingControlReadModel.ReadRisksAsync(db, ct);
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        var configured = await (from category in db.Categories.AsNoTracking()
                                join control in db.MarketMakingCategorySettings on category.Id equals control.CategoryId into controls
                                from control in controls.DefaultIfEmpty()
                                join categoryProfile in db.RiskProfiles on control.RiskProfileId equals categoryProfile.Id into profiles
                                from categoryProfile in profiles.DefaultIfEmpty()
                                orderby category.SortOrder, category.Title
                                select new { category.Id, category.Slug, category.Title, category.IsActive,
                                    Control = control, Profile = categoryProfile }).ToArrayAsync(ct);
        var categoryViews = configured.Select(x =>
        {
            var u = usage.Categories.GetValueOrDefault(x.Id); var overrides = MarketMakingControlReadModel.Overrides(x.Profile);
            return new MarketMakingCategoryView(x.Id, x.Slug, x.Title, x.IsActive && x.Control?.Enabled == true,
                overrides, MarketMakingControlReadModel.Effective(limits, overrides),
                risk.Where(r => r.CategoryId == x.Id).Sum(r => r.Risk.WorstLossAtoms), u?.DailyVolumeAtoms ?? 0,
                u?.MonthlyVolumeAtoms ?? 0, u?.DailyPnlAtoms ?? 0, u?.MonthlyPnlAtoms ?? 0, u?.ActiveMmOrders ?? 0,
                x.Control?.StopReason, x.Control?.DailyPausedUntil);
        }).ToArray();
        var view = new MarketMakingSettingsView(settings?.Mode ?? SystemTradingSettings.ExchangeOnly, settings?.Revision ?? 0,
            limits, settings?.QuoteLevels ?? 3, settings?.BaseQuoteSize ?? 4, settings?.StopReason, settings?.DailyPausedUntil);
        var status = settings?.DailyPausedUntil is not null ? "DAILY_PAUSED" : settings?.StopReason is not null ? "STOPPED" :
            view.Mode == SystemTradingSettings.ExchangeWithMm ? "ON" : "OFF";
        if (view.Mode == SystemTradingSettings.ExchangeWithMm)
        {
            var safety = await db.PlatformSafetyStates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, ct);
            if (!runtime.Enabled || safety?.IsStopped == true || (safety is null && db.Database.IsNpgsql())) status = "STOPPED";
            else if (usage.DailyVolumeAtoms >= limits.DailyVolumeLimitAtoms || usage.MonthlyVolumeAtoms >= limits.MonthlyVolumeLimitAtoms)
                status = "VOLUME_PAUSED";
        }
        var metrics = new MarketMakingMetrics(status, Math.Min(limits.CapitalAtoms, risk.Sum(x => x.AvailableAtoms)),
            risk.Sum(x => x.Risk.WorstLossAtoms), usage.DailyVolumeAtoms, usage.MonthlyVolumeAtoms, usage.DailyPnlAtoms,
            usage.MonthlyPnlAtoms, usage.ActiveMmOrders, MarketMakingControlReadModel.DayStart(now), MarketMakingControlReadModel.MonthStart(now));
        var blockers = await ActivationBlockersAsync(limits, view.QuoteLevels, view.BaseQuoteSize,
            categoryViews.Where(x => x.Enabled).Select(x => x.CategoryId).ToArray(), now, ct,
            categoryViews.ToDictionary(x => x.CategoryId, x => x.EffectiveLimits));
        if (metrics.Status == "ON" && blockers.Any(x => x is "mm_worker_heartbeat_stale" or "mm_fair_value_expired" or "mm_fair_value_required"))
            metrics = metrics with { Status = "STALE" };
        if (settings?.DailyPausedUntil > now) blockers.Add("mm_daily_pause_active");
        var canManage = await AdminActors.IsActiveSuperAdminAsync(db, actorId, ct);
        return new(view, metrics, categoryViews, blockers.Distinct().ToArray(), runtime.Enabled, canManage, now);
    }

    private async Task<List<string>> ActivationBlockersAsync(MarketMakingLimits limits, int levels, long quoteSize,
        Guid[] categories, DateTimeOffset now, CancellationToken ct, IReadOnlyDictionary<Guid, MarketMakingLimits> categoryLimits)
    {
        var blockers = new List<string>(); var runtime = MarketMakerRuntimeOptions.Read(configuration);
        if (!runtime.Enabled) blockers.Add("market_maker_runtime_disabled");
        if (runtime.MaxPilotLossAtoms <= 0 || limits.GlobalRiskLimitAtoms > runtime.MaxPilotLossAtoms) blockers.Add("mm_runtime_risk_limit_exceeded");
        var safety = await db.PlatformSafetyStates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, ct);
        if (safety?.IsStopped == true || (safety is null && db.Database.IsNpgsql())) blockers.Add("mm_platform_stopped");
        if (categories.Length == 0) blockers.Add("mm_categories_required");
        if (limits.CapitalAtoms <= 0 || limits.GlobalRiskLimitAtoms <= 0 || limits.EventRiskLimitAtoms <= 0 ||
            limits.MaxOrderSizeAtoms <= 0 || limits.DailyVolumeLimitAtoms <= 0 || limits.MonthlyVolumeLimitAtoms <= 0 ||
            limits.DailyStopLossAtoms <= 0 || limits.MonthlyStopLossAtoms <= 0) blockers.Add("mm_positive_limits_required");
        if (categories.Any(id => categoryLimits.TryGetValue(id, out var value) &&
            (value.DailyStopLossAtoms <= 0 || value.MonthlyStopLossAtoms <= 0))) blockers.Add("mm_positive_limits_required");
        var classicIds = await AutomaticMarketPolicy.ClassicMarketsAsync(db, now, ct);
        var funded = await (from capital in db.MarketMakerCapitals.AsNoTracking()
                            join market in db.Markets on capital.MarketId equals market.Id
                            join occurrence in db.Events on market.EventId equals occurrence.Id
                            join config in db.MarketMakerConfigs on market.Id equals config.MarketId
                            join wallet in db.WalletAccounts on capital.AccountId equals wallet.Id
                            where classicIds.Contains(capital.MarketId) && capital.ReturnedAt == null && categories.Contains(occurrence.CategoryId) &&
                                market.Status == MarketStatus.Open && market.OpensAt <= now && market.ClosesAt > now &&
                                (market.TradingClosesAt == null || market.TradingClosesAt > now) && market.TradingEndedAt == null
                            select new { Capital = capital, Market = market, Config = config, Wallet = wallet }).ToArrayAsync(ct);
        if (funded.Sum(x => x.Capital.FundedAtoms - x.Capital.ReturnedAtoms) < limits.CapitalAtoms || funded.Length == 0)
            blockers.Add("mm_capital_insufficient_funds");
        var risks = await MarketMakingControlReadModel.ReadRisksAsync(db, ct);
        if (risks.Sum(x => x.Risk.WorstLossAtoms) > limits.GlobalRiskLimitAtoms) blockers.Add("mm_global_risk_limit_exceeded");
        if (risks.GroupBy(x => x.EventId).Any(x => x.Sum(r => r.Risk.WorstLossAtoms) > limits.EventRiskLimitAtoms))
            blockers.Add("mm_event_risk_limit_exceeded");
        foreach (var category in risks.GroupBy(x => x.CategoryId).Where(x => categories.Contains(x.Key)))
        {
            var effective = categoryLimits.GetValueOrDefault(category.Key) ?? limits;
            if (category.Sum(x => x.FundedAtoms) > effective.CapitalAtoms) blockers.Add("mm_category_capital_limit_exceeded");
            if (category.Sum(x => x.Risk.WorstLossAtoms) > effective.GlobalRiskLimitAtoms)
                blockers.Add("mm_category_risk_limit_exceeded");
            if (category.GroupBy(x => x.EventId).Any(x => x.Sum(r => r.Risk.WorstLossAtoms) > effective.EventRiskLimitAtoms))
                blockers.Add("mm_event_risk_limit_exceeded");
        }
        foreach (var row in funded)
        {
            if (!(await settlements.ReconcileAsync(row.Market.Id, ct)).IsValid)
            { blockers.Add("mm_ledger_unhealthy"); continue; }
            if (row.Config.KillSwitch || row.Config.SystemAccountId != row.Capital.AccountId ||
                row.Wallet.Kind != WalletAccountKind.MarketMakerRisk || row.Wallet.AvailableAtoms < 0 || row.Wallet.ReservedAtoms < 0)
            { blockers.Add("mm_risk_engine_not_ready"); continue; }
            if (row.Capital.PnlBasisVersion < 1) { blockers.Add("mm_pnl_basis_reconciliation_required"); continue; }
            var state = await db.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == row.Market.Id, ct);
            if (state?.ConsecutiveErrors > 0) { blockers.Add("mm_components_unhealthy"); continue; }
            var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == row.Market.Id).ToArrayAsync(ct);
            var value = await MarketMakerQuoteSafety.ReadAsync(db, row.Market.Id, ct);
            try
            {
                MarketMakerQuoteSafety.ValidateFairValue(row.Market, outcomes.Select(x => x.Id).ToArray(), value, now);
                var plan = MarketMakerQuotePlanner.Build(outcomes.Select(x => new MarketMakerOutcomeInput(x.Id,
                    value!.ProbabilitiesBps[x.Id], x.SortOrder, 0)).ToArray(), row.Config.SpreadAtoms, levels,
                    row.Config.LevelSpacingAtoms, quoteSize, row.Config.MaxCashBudgetAtoms,
                    checked(row.Wallet.AvailableAtoms + row.Wallet.ReservedAtoms), row.Config.MaxInventoryPerOutcome);
                if (plan.Quotes.Count == 0) blockers.Add("mm_quote_preflight_failed");
                // An existing worker must be alive; quote planning is also checked before the first activation.
                if (!MarketMakerQuoteSafety.HasFreshHeartbeat(state?.LastRefreshAt, now, runtime.RefreshSeconds))
                    blockers.Add("mm_worker_heartbeat_stale");
            }
            catch (DomainException error) { blockers.Add(error.Message); }
        }
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        if (await MarketMakingControlReadModel.HasIncompletePnlAsync(db, now, ct)) blockers.Add("mm_pnl_history_unavailable");
        if (limits.DailyStopLossAtoms > 0 && usage.DailyPnlAtoms <= -limits.DailyStopLossAtoms) blockers.Add("mm_daily_stop_loss_reached");
        if (limits.MonthlyStopLossAtoms > 0 && usage.MonthlyPnlAtoms <= -limits.MonthlyStopLossAtoms) blockers.Add("mm_monthly_stop_loss_reached");
        return blockers;
    }

    private static RiskProfile Profile(Guid? categoryId, long version, Guid actorId, DateTimeOffset now, MarketMakingLimitOverrides limits) =>
        RiskProfile.Create(categoryId, version, actorId, now, limits.CapitalAtoms, limits.GlobalRiskLimitAtoms,
            limits.EventRiskLimitAtoms, limits.DailyVolumeLimitAtoms, limits.MonthlyVolumeLimitAtoms,
            limits.MaxOrderSizeAtoms, limits.DailyStopLossAtoms, limits.MonthlyStopLossAtoms);
    private static bool Increased(MarketMakingLimits value, MarketMakingLimits old) =>
        value.CapitalAtoms > old.CapitalAtoms || value.GlobalRiskLimitAtoms > old.GlobalRiskLimitAtoms ||
        value.EventRiskLimitAtoms > old.EventRiskLimitAtoms || value.DailyVolumeLimitAtoms > old.DailyVolumeLimitAtoms ||
        value.MonthlyVolumeLimitAtoms > old.MonthlyVolumeLimitAtoms || value.MaxOrderSizeAtoms > old.MaxOrderSizeAtoms ||
        value.DailyStopLossAtoms > old.DailyStopLossAtoms || value.MonthlyStopLossAtoms > old.MonthlyStopLossAtoms;
    private static void Validate(MarketMakingSettingsRequest request)
    {
        if (request is null || request.Limits is null || request.Categories is null || request.ExpectedRevision < 0 ||
            request.Mode is not (SystemTradingSettings.ExchangeOnly or SystemTradingSettings.ExchangeWithMm) ||
            request.QuoteLevels is < 1 or > 10 || request.BaseQuoteSize is < 1 or > 1_000_000 ||
            request.Reason?.Trim().Length is not (>= 5 and <= 500) || request.Reason.Count(char.IsLetterOrDigit) < 3 ||
            request.Categories.Select(x => x.CategoryId).Distinct().Count() != request.Categories.Count ||
            request.Categories.Any(x => x.Overrides is null)) throw new DomainException("mm_settings_invalid");
        _ = Profile(null, 1, Guid.NewGuid(), DateTimeOffset.UnixEpoch, new(request.Limits.CapitalAtoms,
            request.Limits.GlobalRiskLimitAtoms, request.Limits.EventRiskLimitAtoms, request.Limits.DailyVolumeLimitAtoms,
            request.Limits.MonthlyVolumeLimitAtoms, request.Limits.MaxOrderSizeAtoms, request.Limits.DailyStopLossAtoms, request.Limits.MonthlyStopLossAtoms));
        foreach (var category in request.Categories) _ = Profile(category.CategoryId, 1, Guid.NewGuid(), DateTimeOffset.UnixEpoch, category.Overrides);
    }
}
