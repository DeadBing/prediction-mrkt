using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Administration;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfAutomaticTradingControlService(PredictionMarketDbContext db,
    IOrderCommandService orders, IConfiguration configuration, TimeProvider clock) : IAutomaticTradingControlService
{
    private bool RuntimeEnabled => configuration.GetValue<bool>("AutomaticMarketMaking:Enabled");

    public async Task<AutomaticTradingSnapshot> GetAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        await RequireReaderAsync(actorId, cancellationToken);
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        var result = await SnapshotAsync(actorId, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<AutomaticTradingSnapshot> SaveAsync(Guid actorId, AutomaticTradingSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        if (request.Scope is not ("Global" or "Category" or "Market") ||
            (request.Scope == "Global") != (request.ScopeId is null) || request.ScopeId == Guid.Empty ||
            request.Overrides is null || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length is < 5 or > 1000)
            throw new DomainException("automatic_settings_invalid");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await PlatformSafetyGate.AcquireExclusiveAsync(db, ct);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, ct);
        db.ChangeTracker.Clear();
        if (!AdminActors.IsActiveSuperAdmin(await AdminActors.LockAsync(db, actorId, ct)))
            throw new DomainException("mm_super_admin_required");
        var profiles = await db.AutomaticTradingProfiles.ToListAsync(ct);
        var global = profiles.SingleOrDefault(x => x.Scope == "Global");
        if ((global?.Revision ?? 0) != request.ExpectedRevision) throw new DomainException("automatic_settings_revision_conflict");
        if (request.Scope == "Category" && !await db.Categories.AnyAsync(x => x.Id == request.ScopeId, ct) ||
            request.Scope == "Market" && !await db.Markets.AnyAsync(x => x.Id == request.ScopeId, ct))
            throw new DomainException("automatic_scope_not_found");
        var baseline = await AutomaticMarketPolicy.ReadBaselineAsync(db, ct); var defaults = baseline.Defaults;
        var markets = await (from m in db.Markets join e in db.Events on m.EventId equals e.Id
                             where request.Scope == "Global" || request.Scope == "Category" && e.CategoryId == request.ScopeId ||
                                 request.Scope == "Market" && m.Id == request.ScopeId
                             select new { Market = m, e.CategoryId }).ToArrayAsync(ct);
        var beforeOptions = markets.ToDictionary(x => x.Market.Id,
            x => AutomaticMarketPolicy.Resolve(baseline, profiles, x.CategoryId, x.Market.Id).Options);
        var scopeCategory = request.Scope == "Category" ? request.ScopeId!.Value : request.Scope == "Market" ? markets.Single().CategoryId : Guid.Empty;
        var beforeScopePolicy = AutomaticMarketPolicy.Resolve(baseline, profiles, scopeCategory, request.Scope == "Market" ? request.ScopeId!.Value : Guid.Empty);
        var beforeScope = request.Scope == "Global" ? beforeScopePolicy.GlobalOptions : request.Scope == "Category" ? beforeScopePolicy.CategoryOptions : beforeScopePolicy.Options;
        global ??= AutomaticTradingProfile.Create("Global", null);
        if (db.Entry(global).State == EntityState.Detached) { db.AutomaticTradingProfiles.Add(global); profiles.Add(global); }
        var key = AutomaticTradingProfile.Key(request.Scope, request.ScopeId);
        var current = profiles.SingleOrDefault(x => x.ScopeKey == key) ?? AutomaticTradingProfile.Create(request.Scope, request.ScopeId);
        if (db.Entry(current).State == EntityState.Detached) { db.AutomaticTradingProfiles.Add(current); profiles.Add(current); }
        var before = current.OverridesJson;
        var priorCosts = current.OtherCostsAtoms;
        var normalized = request.Overrides.Where(x => x.Value.ValueKind != JsonValueKind.Null).ToDictionary(x => x.Key, x => x.Value);
        _ = AutomaticMarketPolicy.Merge(defaults, normalized);
        var revision = checked(request.ExpectedRevision + 1); var now = clock.GetUtcNow();
        current.Update(JsonSerializer.Serialize(normalized, AutomaticMarketPolicy.Json), revision, now);
        global.Update(global.OverridesJson, revision, now);
        if (request.OtherCostsAtoms is long costs) current.SetOtherCosts(costs);
        var scopePolicy = AutomaticMarketPolicy.Resolve(baseline, profiles, scopeCategory, request.Scope == "Market" ? request.ScopeId!.Value : Guid.Empty);
        var scopeOptions = request.Scope == "Global" ? scopePolicy.GlobalOptions : request.Scope == "Category" ? scopePolicy.CategoryOptions : scopePolicy.Options;
        AutomaticMarketPolicy.Validate(scopeOptions);
        foreach (var category in profiles.Where(x => x.Scope == "Category"))
            AutomaticMarketPolicy.Validate(AutomaticMarketPolicy.Resolve(baseline, profiles, category.ScopeId!.Value, Guid.Empty).CategoryOptions);
        var affectedIds = markets.Select(x => x.Market.Id).ToArray();
        var states = await db.AutomaticMarketStates.Where(x => affectedIds.Contains(x.MarketId)).ToDictionaryAsync(x => x.MarketId, ct);
        var activating = NeedsConfirmation(beforeScope, scopeOptions);
        var enteringUnfundedScope = false;
        var hasFundedBinary = false;
        var leavingClassic = new List<Guid>();
        foreach (var row in markets)
        {
            var policy = AutomaticMarketPolicy.Resolve(baseline, profiles, row.CategoryId, row.Market.Id);
            var options = policy.Options;
            AutomaticMarketPolicy.Validate(options);
            var old = beforeOptions[row.Market.Id];
            if (old.TradingMode == "ClassicMm" && options.TradingMode != "ClassicMm")
                leavingClassic.Add(row.Market.Id);
            states.TryGetValue(row.Market.Id, out var state);
            if (row.Market.Status is not (MarketStatus.Open or MarketStatus.Scheduled or MarketStatus.Suspended) ||
                row.Market.TradingEndedAt.HasValue || (row.Market.TradingClosesAt ?? row.Market.ClosesAt) <= now) continue;
            if (old.TradingMode != options.TradingMode || old.P2pEnabled != options.P2pEnabled)
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.trading-policy-changed", row.Market.Id,
                    JsonSerializer.Serialize(new { marketId = row.Market.Id, revision }), now));
            if (options.TradingMode == "Automatic")
            {
                var outcomeIds = await db.Outcomes.Where(x => x.MarketId == row.Market.Id)
                    .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => x.Id).ToArrayAsync(ct);
                if (request.Scope != "Market")
                {
                    if (outcomeIds.Length != 2) continue;
                    if (!await db.MarketMakerCapitals.AnyAsync(c => c.MarketId == row.Market.Id && c.ReturnedAt == null, ct))
                    {
                        enteringUnfundedScope |= old.TradingMode != "Automatic" && options.AutomaticEnabled;
                        continue;
                    }
                    hasFundedBinary = true;
                }
                if (outcomeIds.Length != 2) throw new DomainException("automatic_binary_market_required");
                if (old.TradingMode != "Automatic" || (!old.AutomaticEnabled && options.AutomaticEnabled))
                {
                    await ValidateModeCapitalAsync(row.Market.Id, row.Market.EventId, policy, outcomeIds, ct);
                    if (state is null)
                    {
                        state = AutomaticMarketState.Create(row.Market.Id, outcomeIds[0], outcomeIds[1], options.LmsrB, options.InitialYesPriceAtoms, now);
                        db.AutomaticMarketStates.Add(state);
                    }
                }
            }
            activating |= NeedsConfirmation(old, options);
            if (state is not null)
            {
                if (state.B != options.LmsrB || state.InitialYesPriceBps != options.InitialYesPriceAtoms)
                {
                    var ownsPositions = await (from capital in db.MarketMakerCapitals join p in db.Positions on capital.AccountId equals p.AccountId
                                               where capital.MarketId == row.Market.Id && p.Quantity != 0 select p.Id).AnyAsync(ct);
                    if (ownsPositions) throw new DomainException("automatic_lmsr_state_in_use");
                    state.Reconfigure(options.LmsrB, options.InitialYesPriceAtoms, now);
                }
                if (AutomaticLossLimits.IsStop(state.StopReason)) continue;
                if (options.TradingMode != "Automatic" || !options.AutomaticEnabled)
                    state.SetStatus("Disabled", "automatic_disabled", now);
                else if ((old.TradingMode != "Automatic" || !old.AutomaticEnabled) && options.AutoMmActivation)
                    state.SetStatus("Active", null, now);
            }
        }
        if (enteringUnfundedScope && !hasFundedBinary && beforeScope.TradingMode != "Automatic")
            throw new DomainException("automatic_capital_required");
        if (activating)
        {
            if (!request.ConfirmActivation) throw new DomainException("automatic_activation_confirmation_required");
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
        }
        db.AutomaticTradingSettingsHistories.Add(AutomaticTradingSettingsHistory.Create(revision, actorId, key,
            request.Reason.Trim(), before, current.OverridesJson, now));
        if (priorCosts != current.OtherCostsAtoms)
            db.AutomaticTradingSettingsHistories.Add(AutomaticTradingSettingsHistory.Create(revision, actorId,
                $"MarketCosts:{request.ScopeId:D}", request.Reason.Trim(),
                JsonSerializer.Serialize(new { otherCostsAtoms = priorCosts }),
                JsonSerializer.Serialize(new { otherCostsAtoms = current.OtherCostsAtoms }), now));
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.automatic-trading-settings",
            JsonSerializer.Serialize(new { actorId, scope = request.Scope, request.ScopeId, revision, reason = request.Reason.Trim(), timestamp = now }), now));
        await db.SaveChangesAsync(ct);
        // Only obsolete company quotes are cancelled. Participant GTCs and all positions survive mode changes.
        var obsolete = await db.Orders.AsNoTracking().Where(x => leavingClassic.Contains(x.MarketId) && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).OrderBy(x => x.MarketId).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.AccountId }).ToArrayAsync(ct);
        foreach (var order in obsolete) await orders.CancelAsync(order.AccountId, order.Id, ct);
        var result = await SnapshotAsync(actorId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return result;
    }

    public async Task<AutomaticTradingHistoryPage> HistoryAsync(Guid actorId, Guid? marketId, string? source,
        int offset, int limit, CancellationToken cancellationToken = default)
    {
        await RequireReaderAsync(actorId, cancellationToken);
        if (offset < 0 || limit is < 1 or > 200 || source is not (null or "" or "P2P" or "SmartMM" or "ClassicMM" or "None"))
            throw new DomainException("automatic_history_filter_invalid");

        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        var traces = db.AutomaticExecutionRecords.AsNoTracking().Select(x => new
        {
            x.Id, x.MarketId, x.OrderId, x.AccountId, x.FillId, x.LiquiditySource, x.OutcomeId, x.Side,
            x.Quantity, x.PriceAtoms, x.GrossAtoms, x.FeeAtoms, YesPriceBeforeAtoms = (int?)x.YesPriceBeforeAtoms,
            YesPriceAfterAtoms = (int?)x.YesPriceAfterAtoms, RiskBeforeAtoms = (long?)x.RiskBeforeAtoms,
            RiskAfterAtoms = (long?)x.RiskAfterAtoms, x.Reason, MmStatus = (string?)x.MmStatus, x.CreatedAt
        });
        // Read immutable fill legs even for orders created by historical binaries. A Smart trace owns its fill.
        var otherFills = from fill in db.Fills.AsNoTracking()
            where !db.AutomaticExecutionRecords.Any(trace => trace.FillId == fill.Id)
            join maker in db.Orders on fill.MakerOrderId equals maker.Id
            join taker in db.Orders on fill.TakerOrderId equals taker.Id
            let useMaker = fill.Kind == FillKind.CompleteSetMint ? fill.BuyOrderId == maker.Id : taker.Source == OrderSource.MarketMaker
            select new
            {
                fill.Id, fill.MarketId, OrderId = useMaker ? maker.Id : taker.Id,
                AccountId = useMaker ? maker.AccountId : taker.AccountId, FillId = (Guid?)fill.Id,
                LiquiditySource = maker.Source == OrderSource.MarketMaker || taker.Source == OrderSource.MarketMaker ? "ClassicMM" : "P2P",
                fill.OutcomeId, Side = useMaker ? maker.Side : taker.Side, fill.Quantity, fill.PriceAtoms, fill.GrossAtoms,
                FeeAtoms = (useMaker ? maker.Side : taker.Side) == OrderSide.Buy ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
                YesPriceBeforeAtoms = (int?)null, YesPriceAfterAtoms = (int?)null, RiskBeforeAtoms = (long?)null,
                RiskAfterAtoms = (long?)null, Reason = (string?)null, MmStatus = (string?)null, fill.CreatedAt
            };
        var query = traces.Concat(otherFills);
        if (marketId.HasValue) query = query.Where(x => x.MarketId == marketId);
        if (!string.IsNullOrEmpty(source)) query = query.Where(x => x.LiquiditySource == source);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip(offset).Take(limit).ToArrayAsync(cancellationToken);
        var outcomeIds = rows.Select(x => x.OutcomeId).Distinct().ToArray();
        var labels = await db.Outcomes.AsNoTracking().Where(x => outcomeIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Title, cancellationToken);
        var accountIds = rows.Select(x => x.AccountId).Distinct().ToArray();
        var owners = await db.WalletAccounts.AsNoTracking().Where(x => accountIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.OwnerUserId, cancellationToken);
        var page = new AutomaticTradingHistoryPage(rows.Select(x => new AutomaticTradingHistoryView(x.Id, x.MarketId, x.OrderId, x.AccountId, x.FillId,
            x.LiquiditySource, x.OutcomeId, x.Side.ToString(), x.Quantity, x.PriceAtoms, x.GrossAtoms, x.FeeAtoms,
            x.YesPriceBeforeAtoms, x.YesPriceAfterAtoms, x.RiskBeforeAtoms, x.RiskAfterAtoms, x.Reason, x.MmStatus, x.CreatedAt,
            labels.GetValueOrDefault(x.OutcomeId) ?? "", owners.GetValueOrDefault(x.AccountId))).ToArray(),
            total, offset, limit);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return page;
    }

    // SaveAsync holds the exclusive platform gate throughout validation and the mode change.
    private async Task ValidateModeCapitalAsync(Guid marketId, Guid eventId, AutomaticResolvedPolicy policy, Guid[] outcomes, CancellationToken ct)
    {
        var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(c => c.MarketId == marketId, ct);
        if (capital is null || capital.ReturnedAt.HasValue || capital.FundedAtoms <= 0 || capital.PnlBasisVersion < 1)
            throw new DomainException("automatic_capital_required");
        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(w => w.Id == capital.AccountId, ct);
        if (wallet.Kind != WalletAccountKind.MarketMakerRisk)
            throw new DomainException("mm_capital_account_mismatch");
        var collateral = await db.MarketCollaterals.AsNoTracking().SingleOrDefaultAsync(c => c.MarketId == marketId, ct)
            ?? throw new DomainException("automatic_capital_required");
        var reserve = await db.WalletAccounts.AsNoTracking().SingleAsync(w => w.Id == collateral.AccountId, ct);
        await CheckCompleteSetBackingAsync(collateral, reserve, outcomes, ct);
        var risk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(wallet.AvailableAtoms + wallet.ReservedAtoms), ct);
        if (risk.WorstLossAtoms > capital.MaxLossAtoms) throw new DomainException("automatic_capital_limit");
        await ValidateAllocationAsync(marketId, eventId, policy, capital.FundedAtoms, capital.ReservedRiskAtoms, ct);
    }

    private async Task RequireReaderAsync(Guid actorId, CancellationToken ct)
    {
        if (!await AdminActors.IsActivePlatformAdminAsync(db, actorId, ct)) throw new DomainException("mm_super_admin_required");
    }

    public async Task<AutomaticTradingSnapshot> ResetLossStopAsync(Guid actorId, AutomaticLossStopResetRequest request,
        CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        var reason = request.Reason?.Trim();
        if (request.Scope is not ("Global" or "Category" or "Market") ||
            (request.Scope == "Global") != (request.ScopeId is null) || request.ScopeId == Guid.Empty ||
            request.StopId == Guid.Empty || reason is not { Length: >= 5 and <= 1000 })
            throw new DomainException("automatic_loss_stop_reset_invalid");

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await PlatformSafetyGate.AcquireExclusiveAsync(db, ct);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, ct);
        db.ChangeTracker.Clear();
        if (!AdminActors.IsActiveSuperAdmin(await AdminActors.LockAsync(db, actorId, ct)))
            throw new DomainException("mm_super_admin_required");

        if (!await PlatformSafetyGate.CanProvisionAsync(db, ct)) throw new DomainException("platform_safe_stop");
        var key = AutomaticTradingProfile.Key(request.Scope, request.ScopeId);
        var stop = await db.Set<AutomaticLossStop>().SingleOrDefaultAsync(x => x.ScopeKey == key, ct);
        if (stop is null || stop.StopId != request.StopId)
            throw new DomainException("automatic_loss_stop_changed");

        var marketId = request.Scope == "Market" ? request.ScopeId!.Value : Guid.Empty;
        var categoryId = request.Scope == "Category" ? request.ScopeId!.Value : Guid.Empty;
        if (request.Scope == "Market")
            categoryId = await (from market in db.Markets join occurrence in db.Events on market.EventId equals occurrence.Id
                                where market.Id == marketId select (Guid?)occurrence.CategoryId).SingleOrDefaultAsync(ct)
                ?? throw new DomainException("automatic_scope_not_found");
        if (request.Scope == "Category" && !await db.Categories.AnyAsync(x => x.Id == categoryId, ct))
            throw new DomainException("automatic_scope_not_found");

        var baseline = await AutomaticMarketPolicy.ReadBaselineAsync(db, ct);
        var profiles = await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(ct);
        var policy = AutomaticMarketPolicy.Resolve(baseline, profiles, categoryId, marketId);
        var now = clock.GetUtcNow();
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, now, ct);
        var limits = await AutomaticLossLimits.ReadAsync(db, marketId, policy, usage, now, ct);
        if (limits.Any(limit => limit.ScopeKey == key && limit.Limit > 0 && limit.Reached()))
            throw new DomainException("automatic_loss_stop_limit_reached");

        var states = await (from state in db.AutomaticMarketStates join market in db.Markets on state.MarketId equals market.Id
                            join occurrence in db.Events on market.EventId equals occurrence.Id
                            where state.StopReason != null && state.StopReason.EndsWith("_stop_loss") &&
                                (request.Scope == "Global" || request.Scope == "Category" && occurrence.CategoryId == categoryId || market.Id == marketId)
                            select new { State = state, occurrence.CategoryId }).ToArrayAsync(ct);
        foreach (var row in states)
            if (AutomaticLossLimits.IsStop(row.State.StopReason) &&
                AutomaticLossLimits.KeyFor(row.State.StopReason!, row.CategoryId, row.State.MarketId) == key)
                row.State.SetStatus("Disabled", null, now);

        db.Remove(stop);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.automatic-loss-stop-reset", JsonSerializer.Serialize(new
        {
            actorId, scope = request.Scope, scopeId = request.ScopeId, stop.StopId,
            triggerReason = stop.Reason, stop.TriggeredAt, reason, timestamp = now
        }), now));
        await db.SaveChangesAsync(ct);
        var snapshot = await SnapshotAsync(actorId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return snapshot;
    }

    private static bool NeedsConfirmation(AutomaticTradingOptions before, AutomaticTradingOptions after) =>
        after.TradingMode == "Automatic" && after.AutomaticEnabled && before != after;

    private async Task<AutomaticTradingSnapshot> SnapshotAsync(Guid actorId, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var day = MarketMakingControlReadModel.DayStart(now); var month = MarketMakingControlReadModel.MonthStart(now);
        var baseline = await AutomaticMarketPolicy.ReadBaselineAsync(db, ct); var defaults = baseline.Defaults;
        var profiles = await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(ct);
        var categoryRows = await db.Categories.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync(ct);
        var categories = categoryRows.Select(x => new AutomaticTradingCategoryView(x.Id, x.Slug, x.Title)).ToArray();
        categories = categories.Select(c => c with { InheritedOverrides = CategoryInheritance(baseline.CategoryOverrides.GetValueOrDefault(c.Id)) }).ToArray();
        var markets = await (from m in db.Markets.AsNoTracking() join e in db.Events on m.EventId equals e.Id
                             orderby m.CreatedAt descending select new { Market = m, e.CategoryId }).ToArrayAsync(ct);
        var states = await db.AutomaticMarketStates.AsNoTracking().ToDictionaryAsync(x => x.MarketId, ct);
        var savedStops = await db.Set<AutomaticLossStop>().AsNoTracking().OrderBy(x => x.ScopeKey).ToArrayAsync(ct);
        var lossStops = savedStops.ToDictionary(x => x.ScopeKey, x => x.Reason);
        foreach (var row in markets)
            if (states.GetValueOrDefault(row.Market.Id)?.StopReason is { } reason && AutomaticLossLimits.IsStop(reason))
                lossStops.TryAdd(AutomaticLossLimits.KeyFor(reason, row.CategoryId, row.Market.Id), reason);
        var capitals = await db.MarketMakerCapitals.AsNoTracking().ToDictionaryAsync(x => x.MarketId, ct);
        var capitalCash = await (from c in db.MarketMakerCapitals.AsNoTracking() join w in db.WalletAccounts on c.AccountId equals w.Id
                                 select new { c.MarketId, Cash = w.AvailableAtoms + w.ReservedAtoms + c.ReturnedAtoms })
            .ToDictionaryAsync(x => x.MarketId, x => x.Cash, ct);
        var positionsInUse = await (from capital in db.MarketMakerCapitals.AsNoTracking()
                                    join p in db.Positions on capital.AccountId equals p.AccountId
                                    where p.Quantity != 0 select capital.MarketId).Distinct().ToArrayAsync(ct);
        var risks = (await MarketMakingControlReadModel.ReadRisksAsync(db, ct)).ToDictionary(x => x.MarketId);
        var outcomes = await db.Outcomes.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync(ct);
        var safety = await db.PlatformSafetyStates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == PlatformSafetyState.SingletonId, ct);
        var classicSettings = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        var classicConfigs = await db.MarketMakerConfigs.AsNoTracking().ToDictionaryAsync(x => x.MarketId, ct);
        var classicStates = await db.MarketMakerStates.AsNoTracking().ToDictionaryAsync(x => x.MarketId, ct);
        var classicCategories = await db.MarketMakingCategorySettings.AsNoTracking().ToDictionaryAsync(x => x.CategoryId, ct);
        var classicRuntime = MarketMakerRuntimeOptions.Read(configuration);
        var volumes = db.Fills.AsNoTracking().Where(x => x.CreatedAt <= now).Select(x => new
        { x.MarketId, x.GrossAtoms, x.CreatedAt, Fees = x.BuyerFeeAtoms + x.SellerFeeAtoms,
          Mm = db.Orders.Any(o => (o.Id == x.MakerOrderId || o.Id == x.TakerOrderId) && o.Source == OrderSource.MarketMaker) });
        var usage = await volumes.GroupBy(x => x.MarketId).Select(x => new
        { MarketId = x.Key, Daily = x.Sum(v => v.CreatedAt >= day ? v.GrossAtoms : 0),
          Monthly = x.Sum(v => v.CreatedAt >= month ? v.GrossAtoms : 0),
          Mm = x.Sum(v => v.Mm ? v.GrossAtoms : 0), P2p = x.Sum(v => !v.Mm ? v.GrossAtoms : 0), Fees = x.Sum(v => v.Fees) })
            .ToDictionaryAsync(x => x.MarketId, ct);
        var pnl = await (from movement in db.PositionMovements.AsNoTracking()
                         join wallet in db.WalletAccounts on movement.FromAccountId equals (Guid?)wallet.Id
                         join outcome in db.Outcomes on movement.OutcomeId equals outcome.Id
                         where wallet.Kind == WalletAccountKind.MarketMakerRisk && movement.CreatedAt <= now
                         group movement by outcome.MarketId into g
                         select new { MarketId = g.Key, Pnl = g.Sum(x => x.RealizedPnlAtoms ?? 0) }).ToDictionaryAsync(x => x.MarketId, x => x.Pnl, ct);
        var views = markets.Select(row =>
        {
            var m = row.Market;
            var binary = outcomes.Where(x => x.MarketId == m.Id).ToArray();
            var policy = AutomaticMarketPolicy.ForOutcomeCount(AutomaticMarketPolicy.Resolve(baseline, profiles, row.CategoryId, m.Id), binary.Length);
            var o = policy.Options;
            var state = states.GetValueOrDefault(m.Id); var capital = capitals.GetValueOrDefault(m.Id);
            var risk = risks.GetValueOrDefault(m.Id); var u = usage.GetValueOrDefault(m.Id); var blockers = new List<string>();
            if (o.TradingMode == "Automatic")
            {
                if (!RuntimeEnabled) blockers.Add("automatic_runtime_disabled");
                if (!o.AutomaticEnabled) blockers.Add("automatic_disabled");
                if (classicConfigs.GetValueOrDefault(m.Id)?.KillSwitch == true) blockers.Add("automatic_kill_switch");
                if (!categoryRows.Any(x => x.Id == row.CategoryId && x.IsActive)) blockers.Add("automatic_category_disabled");
                if (binary.Length != 2) blockers.Add("automatic_binary_market_required");
                if (capital is null || capital.ReturnedAt is not null) blockers.Add("automatic_capital_required");
                if (o.CapitalAtoms <= 0 || o.GlobalRiskLimitAtoms <= 0 || o.EventRiskLimitAtoms <= 0 || o.DailyStopLossAtoms <= 0 || o.MonthlyStopLossAtoms <= 0)
                    blockers.Add("automatic_positive_limits_required");
                if (safety?.IsStopped == true) blockers.Add("mm_platform_stopped");
                if (!m.AcceptsOrdersAt(now)) blockers.Add("automatic_market_not_tradeable");
                foreach (var key in new[] { "Global", AutomaticTradingProfile.Key("Category", row.CategoryId), AutomaticTradingProfile.Key("Market", m.Id) })
                    if (lossStops.TryGetValue(key, out var stop)) blockers.Add(stop);
                if (state?.StopReason is { } reason && !blockers.Contains(reason)) blockers.Add(reason);
            }
            var yesId = state?.YesOutcomeId ?? binary.FirstOrDefault()?.Id;
            var noId = state?.NoOutcomeId ?? binary.Skip(1).FirstOrDefault()?.Id;
            var yesResult = risk?.Risk.Outcomes.FirstOrDefault(x => x.OutcomeId == yesId)?.ProfitLossAtoms ?? 0;
            var noResult = risk?.Risk.Outcomes.FirstOrDefault(x => x.OutcomeId == noId)?.ProfitLossAtoms ?? 0;
            var worstResult = risk?.Risk.Outcomes.Select(x => x.ProfitLossAtoms).DefaultIfEmpty().Min() ?? 0;
            if (m.Status is (MarketStatus.Settled or MarketStatus.Cancelled) && capital is not null)
                worstResult = yesResult = noResult = checked(capitalCash.GetValueOrDefault(m.Id) - capital.FundedAtoms);
            var yes = state is null ? o.InitialYesPriceAtoms : (int)Math.Round(10000 * LmsrQuoteEngine.YesProbability(state.B,
                state.InitialYesPriceBps, state.NetYesContracts, state.NetNoContracts));
            var mmStatus = o.TradingMode != "Automatic" || !o.AutomaticEnabled ? "Disabled" :
                blockers.Any(x => x is "automatic_runtime_disabled" or "automatic_kill_switch" or "automatic_category_disabled" or
                    "mm_platform_stopped" or "automatic_market_not_tradeable") ? "Disabled" :
                capital is null || blockers.Any(AutomaticLossLimits.IsStop) ? "RiskLimited" : state?.Status ?? "Active";
            if (o.TradingMode == "ClassicMm" && classicConfigs.TryGetValue(m.Id, out var config) && config.Enabled &&
                !config.KillSwitch && classicRuntime.Enabled && classicSettings?.Mode == SystemTradingSettings.ExchangeWithMm &&
                classicCategories.GetValueOrDefault(row.CategoryId)?.Enabled == true && m.AcceptsOrdersAt(now) && safety?.IsStopped != true)
                mmStatus = MarketMakerQuoteSafety.HasFreshHeartbeat(classicStates.GetValueOrDefault(m.Id)?.LastRefreshAt, now,
                    classicRuntime.RefreshSeconds) ? "Active" : "RiskLimited";
            var costs = profiles.FirstOrDefault(p => p.Scope == "Market" && p.ScopeId == m.Id)?.OtherCostsAtoms ?? 0;
            var realized = pnl.GetValueOrDefault(m.Id);
            var feeIncome = u?.Fees ?? 0;
            return new AutomaticTradingMarketView(m.Id, m.EventId, row.CategoryId, m.Title, m.Status.ToString(),
                m.AcceptsOrdersAt(now) ? "Active" : m.Status == MarketStatus.Suspended ? "Paused" : "Disabled",
                o.TradingMode, mmStatus, o, risk?.Risk.WorstLossAtoms ?? 0, capital?.ReservedRiskAtoms ?? 0,
                risk?.AvailableAtoms ?? 0, u?.Daily ?? 0, u?.Monthly ?? 0, u?.Mm ?? 0, u?.P2p ?? 0,
                (u?.Mm ?? 0) + (u?.P2p ?? 0) == 0 ? 0 : (decimal)u!.P2p / checked(u.Mm + u.P2p),
                feeIncome, realized, checked(worstResult + feeIncome - costs),
                yes, 10000 - yes, state?.NetYesContracts ?? 0, state?.NetNoContracts ?? 0, yesResult, noResult, blockers,
                capital?.FundedAtoms ?? 0, positionsInUse.Contains(m.Id), costs, checked(realized + feeIncome - costs));
        }).ToArray();
        var profileViews = profiles.Select(p =>
        {
            var category = p.Scope == "Category" ? p.ScopeId!.Value : p.Scope == "Market"
                ? markets.First(x => x.Market.Id == p.ScopeId).CategoryId : Guid.Empty;
            var policy = AutomaticMarketPolicy.Resolve(baseline, profiles, category, p.Scope == "Market" ? p.ScopeId!.Value : Guid.Empty);
            return new AutomaticTradingProfileView(p.Scope, p.ScopeId, p.Revision, AutomaticMarketPolicy.Read(p),
                p.Scope == "Global" ? policy.GlobalOptions : p.Scope == "Category" ? policy.CategoryOptions : policy.Options);
        }).ToArray();
        var stopViews = savedStops.Select(stop =>
        {
            var scope = stop.ScopeKey.Split(':', 2);
            return new AutomaticLossStopView(stop.StopId, scope[0], scope.Length == 2 ? Guid.Parse(scope[1]) : null,
                stop.Reason, stop.TriggeredAt);
        }).ToArray();
        return new(profiles.SingleOrDefault(x => x.Scope == "Global")?.Revision ?? 0, RuntimeEnabled,
            await AdminActors.IsActiveSuperAdminAsync(db, actorId, ct), defaults, profileViews, categories, views, now, baseline.CentralLimits, stopViews);
    }

    private static IReadOnlyDictionary<string, JsonElement> CategoryInheritance(MarketMakingLimitOverrides? limits)
    {
        if (limits is null) return new Dictionary<string, JsonElement>();
        var values = new Dictionary<string, long?> { ["capitalAtoms"] = limits.CapitalAtoms,
            ["categoryRiskLimitAtoms"] = limits.GlobalRiskLimitAtoms, ["eventRiskLimitAtoms"] = limits.EventRiskLimitAtoms,
            ["dailyVolumeLimitAtoms"] = limits.DailyVolumeLimitAtoms, ["monthlyVolumeLimitAtoms"] = limits.MonthlyVolumeLimitAtoms,
            ["dailyStopLossAtoms"] = limits.DailyStopLossAtoms, ["monthlyStopLossAtoms"] = limits.MonthlyStopLossAtoms };
        return values.Where(x => x.Value.HasValue).ToDictionary(x => x.Key, x => JsonSerializer.SerializeToElement(x.Value!.Value));
    }
}
