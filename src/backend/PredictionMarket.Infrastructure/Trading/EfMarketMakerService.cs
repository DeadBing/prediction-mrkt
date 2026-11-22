using PredictionMarket.Infrastructure.Administration;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfMarketMakerService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfMarketMakerService> logger,
    IMarketMakerCapitalService capitalService,
    IPlatformSafetyService? platformSafety = null,
    IMarketMakerValuationService? valuations = null) : IMarketMakerService
{
    public async Task<MarketMakerRefreshResult> ConfigureMarketAsync(Guid marketId, MarketMakerConfiguration request, Guid actorId, CancellationToken cancellationToken = default)
    {
        var reason = SwitchReason(request.Reason, !request.Enabled);
        if (request.Enabled && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
            throw new DomainException("System market-maker orders are disabled for the launch runtime.");
        await using (var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null)
        {
            if (request.Enabled) await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            else await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            if (request.Enabled) await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
            db.ChangeTracker.Clear();
            await RequireSuperAdminAsync(actorId, cancellationToken);
            if (!await db.Markets.AnyAsync(x => x.Id == marketId, cancellationToken)) throw new DomainException("Market was not found.");
            var account = await db.WalletAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.SystemAccountId, cancellationToken);
            if (account?.Kind is not (WalletAccountKind.SystemMarketMaker or WalletAccountKind.MarketMakerRisk)) throw new DomainException("Configured MM account is not a system market-maker account.");
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is null) { config = MarketMakerConfig.Create(marketId, request.SystemAccountId, clock.GetUtcNow()); db.MarketMakerConfigs.Add(config); }
            if (config.SystemAccountId != request.SystemAccountId) throw new DomainException("System market-maker account is immutable.");
            var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            var before = JsonSerializer.Serialize(config);
            if (capital is not null && (request.SpreadAtoms != config.SpreadAtoms || request.Levels != config.Levels ||
                request.LevelSpacingAtoms != config.LevelSpacingAtoms || request.QuoteSize != config.QuoteSize ||
                request.MaxCashBudgetAtoms != config.MaxCashBudgetAtoms || request.MaxInventoryPerOutcome != config.MaxInventoryPerOutcome))
                throw new DomainException("mm_capital_settings_require_approval");
            if (request.Enabled) await RequireCapitalAsync(marketId, config.SystemAccountId, cancellationToken);
            config.Update(request.Enabled, request.SpreadAtoms, request.Levels, request.LevelSpacingAtoms, request.QuoteSize,
                request.MaxCashBudgetAtoms, request.MaxInventoryPerOutcome, clock.GetUtcNow());
            if (!await db.MarketMakerStates.AnyAsync(x => x.MarketId == marketId, cancellationToken))
                db.MarketMakerStates.Add(MarketMakerState.Create(marketId, clock.GetUtcNow()));
            await db.SaveChangesAsync(cancellationToken);
            if (!config.Enabled || config.KillSwitch)
            {
                var halted = config.KillSwitch;
                var cancelled = await CancelOwnOrdersAsync(marketId, request.SystemAccountId, cancellationToken);
                await AuditSwitchAsync(marketId, actorId, reason, before, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return new MarketMakerRefreshResult(marketId, false, halted, 0, cancelled, null);
            }
            await AuditSwitchAsync(marketId, actorId, reason, before, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        db.ChangeTracker.Clear();
        return await RefreshMarketAsync(marketId, cancellationToken);
    }

    public async Task<MarketMakerRefreshResult?> SetKillSwitchAsync(Guid marketId, bool active, Guid actorId, string? reason = null, CancellationToken cancellationToken = default)
    {
        reason = SwitchReason(reason, active);
        if (!active && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
            throw new DomainException("System market-maker orders are disabled for the launch runtime.");
        await using (var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null)
        {
            if (active) await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            else await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            if (!active) await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
            db.ChangeTracker.Clear();
            await RequireSuperAdminAsync(actorId, cancellationToken);
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is null) return null;
            if (!active) await RequireCapitalAsync(marketId, config.SystemAccountId, cancellationToken);
            var before = JsonSerializer.Serialize(config);
            config.SetKillSwitch(active, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            if (active)
            {
                var cancelled = await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
                await AuditSwitchAsync(marketId, actorId, reason, before, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return new MarketMakerRefreshResult(marketId, false, true, 0, cancelled, null);
            }
            await AuditSwitchAsync(marketId, actorId, reason, before, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        db.ChangeTracker.Clear();
        return await RefreshMarketAsync(marketId, cancellationToken);
    }

    public async Task<MarketMakerRefreshResult> RefreshMarketAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        if (!MarketMakerRuntimeOptions.Read(configuration).Enabled)
            return await EnforceDisabledRuntimeAsync(marketId, cancellationToken);
        try
        {
            // LMSR owns its own state and executes only after participant matching.
            // Do not refresh independent Classic valuations for a market in another mode.
            if ((await AutomaticMarketPolicy.LoadAsync(db, marketId, cancellationToken)).Options.TradingMode != "ClassicMm")
                return await RefreshLockedAsync(marketId, cancellationToken);
            if (valuations is not null) await valuations.RefreshApprovedAsync(marketId, cancellationToken);
            return await RefreshLockedAsync(marketId, cancellationToken);
        }
        // HttpClient reports its own timeout as TaskCanceledException. Only cancellation requested by our caller
        // propagates; a provider timeout is a refresh failure of this market and must not abort the whole batch.
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Market maker refresh failed for {MarketId}; activating kill switch", marketId);
            try
            {
                var ledgerFailure = exception.Message.Contains("collateral", StringComparison.OrdinalIgnoreCase) ||
                    exception.Message.Contains("ledger", StringComparison.OrdinalIgnoreCase);
                var criticalReason = ledgerFailure ? "mm_ledger_unhealthy" : exception is OverflowException ||
                    exception.Message is "mm_risk_engine_not_ready" or "mm_capital_insufficient_funds" ? "mm_critical_risk_error" : null;
                await HaltAfterFailureAsync(marketId, exception.Message, cancellationToken, criticalReason);
                if (ledgerFailure && platformSafety is not null) await platformSafety.ReconcileAndStopAsync(cancellationToken);
            }
            catch (Exception stopException) when (stopException is not OperationCanceledException)
            {
                logger.LogCritical(stopException, "Unable to stop MM after refresh failure for {MarketId}", marketId);
            }
            return new MarketMakerRefreshResult(marketId, false, true, 0, 0, exception.Message);
        }
    }

    private async Task<MarketMakerRefreshResult> RefreshLockedAsync(Guid marketId, CancellationToken cancellationToken)
    {
        // A quote replacement is one economic transaction. Order commands join it, so a failed plan cannot
        // publish a partial replacement. Every caller takes safety before the existing market lock.
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        db.ChangeTracker.Clear();
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var config = await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (config is null) return new MarketMakerRefreshResult(marketId, false, false, 0, 0, null);
        var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (state is null) { state = MarketMakerState.Create(marketId, clock.GetUtcNow()); db.MarketMakerStates.Add(state); }
        var refreshVersion = state.BeginRefresh(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();

        await EfOrderCommandService.LockMarketOrderWalletsAsync(db, marketId, config.SystemAccountId, cancellationToken);
        var cancelled = await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
        db.ChangeTracker.Clear();
        if ((await AutomaticMarketPolicy.LoadAsync(db, market, cancellationToken)).Options.TradingMode != "ClassicMm" ||
            !config.Enabled || config.KillSwitch || !market.AcceptsOrdersAt(clock.GetUtcNow()))
        {
            var stoppedBookVersion = await db.Markets.Where(x => x.Id == marketId).Select(x => x.BookVersion).SingleAsync(cancellationToken);
            await RecordSuccessAsync(marketId, stoppedBookVersion, cancellationToken, clearError: !config.KillSwitch);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketMakerRefreshResult(marketId, false, config.KillSwitch, 0, cancelled, null);
        }
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);

        var settings = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == SystemTradingSettings.SingletonId, cancellationToken);
        var categoryId = await db.Events.Where(x => x.Id == market.EventId).Select(x => x.CategoryId).SingleAsync(cancellationToken);
        var categorySettings = await db.MarketMakingCategorySettings.AsNoTracking().SingleOrDefaultAsync(x => x.CategoryId == categoryId, cancellationToken);
        var categoryActive = await db.Categories.AsNoTracking().AnyAsync(x => x.Id == categoryId && x.IsActive, cancellationToken);
        var profiles = await db.RiskProfiles.AsNoTracking().Where(x => x.Id == (settings == null ? null : settings.RiskProfileId) ||
            x.Id == (categorySettings == null ? null : (Guid?)categorySettings.RiskProfileId)).ToListAsync(cancellationToken);
        var globalLimits = MarketMakingControlReadModel.Limits(profiles.SingleOrDefault(x => x.Id == settings?.RiskProfileId));
        globalLimits = await AutomaticMarketPolicy.SharedClassicGlobalLimitsAsync(db, globalLimits, cancellationToken);
        var categoryLimits = MarketMakingControlReadModel.Effective(globalLimits,
            MarketMakingControlReadModel.Overrides(profiles.SingleOrDefault(x => x.Id == categorySettings?.RiskProfileId)));
        var usage = await MarketMakingControlReadModel.ReadUsageAsync(db, clock.GetUtcNow(), cancellationToken);
        var categoryUsage = usage.Categories.GetValueOrDefault(categoryId) ?? new MarketMakingCategoryUsage(0, 0, 0, 0, 0);
        if (settings?.Mode != SystemTradingSettings.ExchangeWithMm || categorySettings?.Enabled != true || !categoryActive ||
            usage.DailyVolumeAtoms >= globalLimits.DailyVolumeLimitAtoms || usage.MonthlyVolumeAtoms >= globalLimits.MonthlyVolumeLimitAtoms ||
            categoryUsage.DailyVolumeAtoms >= categoryLimits.DailyVolumeLimitAtoms || categoryUsage.MonthlyVolumeAtoms >= categoryLimits.MonthlyVolumeLimitAtoms ||
            MarketMakingExecutionPolicy.StopLoss(globalLimits, usage.DailyPnlAtoms, usage.MonthlyPnlAtoms) is not null ||
            MarketMakingExecutionPolicy.StopLoss(categoryLimits, categoryUsage.DailyPnlAtoms, categoryUsage.MonthlyPnlAtoms) is not null)
        {
            await RecordSuccessAsync(marketId, market.BookVersion, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketMakerRefreshResult(marketId, false, false, 0, cancelled, null);
        }

        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == config.SystemAccountId, cancellationToken);
        if (wallet.Kind != WalletAccountKind.MarketMakerRisk) throw new DomainException("mm_capital_approval_required");
        var capital = await RequireCapitalAsync(marketId, config.SystemAccountId, cancellationToken);
        var initialRisk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(wallet.AvailableAtoms + wallet.ReservedAtoms), cancellationToken);
        var allRisks = await MarketMakingControlReadModel.ReadRisksAsync(db, cancellationToken);
        var otherRisks = allRisks.Where(x => x.MarketId != marketId).ToArray();
        var profileMarketRisk = new[] {
            Math.Max(initialRisk.WorstLossAtoms, Math.Min(globalLimits.GlobalRiskLimitAtoms, globalLimits.CapitalAtoms) - otherRisks.Sum(x => x.Risk.WorstLossAtoms)),
            Math.Max(initialRisk.WorstLossAtoms, Math.Min(globalLimits.EventRiskLimitAtoms, categoryLimits.EventRiskLimitAtoms) - otherRisks.Where(x => x.EventId == market.EventId).Sum(x => x.Risk.WorstLossAtoms)),
            Math.Max(initialRisk.WorstLossAtoms, Math.Min(categoryLimits.GlobalRiskLimitAtoms, categoryLimits.CapitalAtoms) - otherRisks.Where(x => x.CategoryId == categoryId).Sum(x => x.Risk.WorstLossAtoms)),
            Math.Max(initialRisk.WorstLossAtoms, capital.MaxLossAtoms) }.Min();
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == marketId).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var positions = await db.Positions.AsNoTracking().Where(x => x.AccountId == config.SystemAccountId && outcomeIds.Contains(x.OutcomeId))
            .ToDictionaryAsync(x => x.OutcomeId, cancellationToken);
        if (positions.Values.Any(x => x.ReservedQuantity != 0)) throw new DomainException("MM inventory remains reserved after quote cancellation.");

        var fairValue = await MarketMakerQuoteSafety.ReadAsync(db, marketId, cancellationToken);
        MarketMakerQuoteSafety.ValidateFairValue(market, outcomeIds, fairValue, clock.GetUtcNow());
        var inputs = outcomes.Select(outcome => new MarketMakerOutcomeInput(outcome.Id,
            fairValue!.ProbabilitiesBps[outcome.Id], outcome.SortOrder, positions.GetValueOrDefault(outcome.Id)?.Quantity ?? 0)).ToArray();
        var plan = MarketMakerQuotePlanner.Build(inputs, config.SpreadAtoms, settings!.QuoteLevels, config.LevelSpacingAtoms,
            settings.BaseQuoteSize, config.MaxCashBudgetAtoms, wallet.AvailableAtoms, config.MaxInventoryPerOutcome);
        var participantOrders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId &&
                x.Source != OrderSource.MarketMaker && x.AccountId != config.SystemAccountId &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled) &&
                !db.WalletAccounts.Any(w => w.Id == x.AccountId && w.OwnerUserId.HasValue &&
                    db.Users.Any(u => u.Id == w.OwnerUserId && u.IsBlocked)))
            .Select(x => new MarketMakerLiquidity(x.OutcomeId, x.Side, x.LimitPriceAtoms, x.Quantity - x.FilledQuantity))
            .ToListAsync(cancellationToken);
        if (MarketConstants.SupportsParticipantMint(market.Template, outcomeIds.Length))
            participantOrders.AddRange(participantOrders.Where(x => x.Side == OrderSide.Buy)
                .Select(x => new MarketMakerLiquidity(outcomeIds.Single(id => id != x.OutcomeId), OrderSide.Sell,
                    MarketConstants.PayoutAtoms - x.PriceAtoms, x.Quantity)).ToArray());
        var supplementalQuotes = MarketMakerQuotePlanner.Supplement(plan.Quotes, participantOrders);

        // Visible only inside this replacement transaction; a failed refresh rolls the lease back as well.
        await RecordSuccessAsync(marketId, market.BookVersion, cancellationToken);
        var placed = 0;
        var fees = await EfTradingFeeService.ProfileAsync(db, marketId, cancellationToken);
        var maximumFeeRate = Math.Max(fees.TakerFeeRate, fees.MakerFeeRate);
        var remainingCashBudget = config.MaxCashBudgetAtoms;
        foreach (var quote in supplementalQuotes.OrderBy(x => x.Level).ThenBy(x => x.OutcomeId).ThenBy(x => x.Side))
        {
            var currentWallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == config.SystemAccountId, cancellationToken);
            var risk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(currentWallet.AvailableAtoms + currentWallet.ReservedAtoms), cancellationToken);
            var quantity = MarketMakerRiskCalculator.AllowedQuantity(risk, profileMarketRisk,
                new MarketMakerRiskOrder(quote.OutcomeId, quote.Side, quote.PriceAtoms, quote.Quantity, maximumFeeRate));
            if (quote.Side == OrderSide.Buy)
            {
                var perContractReserve = checked(quote.PriceAtoms +
                    TradingFeeCalculator.MaximumPerContract(quote.PriceAtoms, fees.TakerFeeRate, fees.MakerFeeRate));
                quantity = Math.Min(quantity, Math.Min(currentWallet.AvailableAtoms, remainingCashBudget) / perContractReserve);
                remainingCashBudget = checked(remainingCashBudget - quantity * perContractReserve);
            }
            if (quantity == 0) continue;
            var clientOrderId = DeterministicGuid($"mm:{config.Id}:{refreshVersion}:{quote.OutcomeId}:{quote.Side}:{quote.Level}:{quote.PriceAtoms}");
            var placement = await orderCommands.PlaceAsync(new PlaceOrderCommand(config.SystemAccountId, marketId, quote.OutcomeId, quote.Side,
                OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, quote.PriceAtoms, quantity, clientOrderId), cancellationToken);
            db.ChangeTracker.Clear();
            placed++;
            if (placement.Fills.Count == 0) continue;
            var stillEnabled = await db.SystemTradingSettings.AsNoTracking().AnyAsync(x => x.Id == SystemTradingSettings.SingletonId &&
                x.Mode == SystemTradingSettings.ExchangeWithMm, cancellationToken) &&
                await db.MarketMakingCategorySettings.AsNoTracking().AnyAsync(x => x.CategoryId == categoryId && x.Enabled, cancellationToken);
            var filledUsage = await MarketMakingControlReadModel.ReadUsageAsync(db, clock.GetUtcNow(), cancellationToken);
            var filledCategory = filledUsage.Categories.GetValueOrDefault(categoryId) ?? new MarketMakingCategoryUsage(0, 0, 0, 0, 0);
            if (!stillEnabled || filledUsage.DailyVolumeAtoms >= globalLimits.DailyVolumeLimitAtoms ||
                filledUsage.MonthlyVolumeAtoms >= globalLimits.MonthlyVolumeLimitAtoms ||
                filledCategory.DailyVolumeAtoms >= categoryLimits.DailyVolumeLimitAtoms ||
                filledCategory.MonthlyVolumeAtoms >= categoryLimits.MonthlyVolumeLimitAtoms)
            {
                cancelled += await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
                break;
            }
        }
        var bookVersion = await db.Markets.AsNoTracking().Where(x => x.Id == marketId).Select(x => x.BookVersion).SingleAsync(cancellationToken);
        await RecordSuccessAsync(marketId, bookVersion, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new MarketMakerRefreshResult(marketId, true, false, placed, cancelled, null);
    }

    private async Task HaltAfterFailureAsync(Guid marketId, string error, CancellationToken cancellationToken, string? criticalReason = null)
    {
        // RefreshLockedAsync has already rolled back. Cleanup must remain available during platform safe-stop.
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (config is null) return;
        await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
        db.ChangeTracker.Clear();
        config = await db.MarketMakerConfigs.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (state is null) { state = MarketMakerState.Create(marketId, clock.GetUtcNow()); db.MarketMakerStates.Add(state); }
        config.SetKillSwitch(true, clock.GetUtcNow());
        state.RecordError(error, clock.GetUtcNow());
        if (criticalReason is not null)
        {
            var settings = await db.SystemTradingSettings.SingleOrDefaultAsync(x => x.Id == SystemTradingSettings.SingletonId, cancellationToken);
            settings?.Stop(criticalReason, clock.GetUtcNow());
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("system.market-making-stopped",
                JsonSerializer.Serialize(new { reason = criticalReason, marketId, error }), clock.GetUtcNow()));
        }
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<MarketMakerBatchResult> RefreshConfiguredMarketsAsync(int maxMarkets, CancellationToken cancellationToken = default)
    {
        try { await capitalService.ReturnSettledAsync(maxMarkets, cancellationToken); }
        catch (DomainException exception) { logger.LogWarning(exception, "MM capital return deferred; quote cancellation remains available"); }
        db.ChangeTracker.Clear();
        var now = clock.GetUtcNow();
        var classicIds = await AutomaticMarketPolicy.ClassicMarketsAsync(db, now, cancellationToken);
        if (classicIds.Count > 0 && await db.SystemTradingSettings.AsNoTracking().AnyAsync(s =>
            s.Id == SystemTradingSettings.SingletonId && s.Mode == SystemTradingSettings.ExchangeWithMm, cancellationToken))
        {
            await using var stopTransaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
            await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            await MarketMakingControlReadModel.AcquireExecutionLockAsync(db, cancellationToken);
            await MarketMakingControlReadModel.EnforceAutomaticStopsAsync(db, clock.GetUtcNow(), cancellationToken);
            if (stopTransaction is not null) await stopTransaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
        if (platformSafety is not null && await db.SystemTradingSettings.AsNoTracking().AnyAsync(
                x => x.StopReason == "mm_ledger_unhealthy", cancellationToken))
            await platformSafety.ReconcileAndStopAsync(cancellationToken);
        var unapprovedMarketIds = await db.Orders.AsNoTracking().Where(order => order.Source == OrderSource.MarketMaker &&
            (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled) &&
            !db.MarketMakerCapitals.Any(capital => capital.MarketId == order.MarketId && capital.AccountId == order.AccountId && capital.ReturnedAt == null))
            .Select(x => x.MarketId).Distinct().OrderBy(x => x).Take(Math.Clamp(maxMarkets, 1, 100)).ToArrayAsync(cancellationToken);
        if (MarketMakerRuntimeOptions.Read(configuration).Enabled && unapprovedMarketIds.Length > 0)
        {
            var failedCleanup = 0;
            foreach (var marketId in unapprovedMarketIds)
            {
                var cleanup = await EnforceDisabledRuntimeAsync(marketId, cancellationToken);
                if (cleanup.Error is not null) failedCleanup++;
                db.ChangeTracker.Clear();
            }
            return new MarketMakerBatchResult(0, unapprovedMarketIds.Length - failedCleanup, 0, failedCleanup);
        }
        if (!MarketMakerRuntimeOptions.Read(configuration).Enabled)
        {
            var staleMarketIds = await db.Orders.AsNoTracking()
                .Where(order => order.Source == OrderSource.MarketMaker &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
                .OrderBy(order => order.CreatedAt)
                .Select(order => order.MarketId)
                .Distinct()
                .Take(Math.Clamp(maxMarkets, 1, 100))
                .ToListAsync(cancellationToken);
            var disabledHalted = 0; var disabledFailed = 0;
            foreach (var marketId in staleMarketIds)
            {
                var result = await EnforceDisabledRuntimeAsync(marketId, cancellationToken);
                db.ChangeTracker.Clear();
                if (result.Error is not null) disabledFailed++;
                else if (result.Halted) disabledHalted++;
            }
            return new MarketMakerBatchResult(0, disabledHalted, 0, disabledFailed);
        }
        var ids = await db.MarketMakerConfigs.AsNoTracking()
            .Where(config =>
                (classicIds.Contains(config.MarketId) && !config.KillSwitch) ||
                db.Orders.Any(order => order.MarketId == config.MarketId && order.AccountId == config.SystemAccountId &&
                    order.Source == OrderSource.MarketMaker && (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)))
            .OrderBy(x => db.MarketMakerStates.Where(state => state.MarketId == x.MarketId)
                .Select(state => (DateTimeOffset?)state.UpdatedAt).FirstOrDefault() ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.MarketId).Select(x => x.MarketId)
            .Take(Math.Clamp(maxMarkets, 1, 100)).ToListAsync(cancellationToken);
        var refreshed = 0; var halted = 0; var skipped = 0; var failed = 0;
        foreach (var id in ids)
        {
            // Commit scheduling progress before provider I/O. If the shared batch deadline expires, a restarted
            // worker must select the remaining older markets instead of getting stuck on this same provider read.
            await RecordRefreshAttemptAsync(id, cancellationToken);
            var result = await RefreshMarketAsync(id, cancellationToken); db.ChangeTracker.Clear();
            if (result.Error is not null) failed++;
            else if (result.Halted) halted++;
            else if (result.Refreshed) refreshed++;
            else skipped++;
        }
        return new MarketMakerBatchResult(refreshed, halted, skipped, failed);
    }

    private async Task RecordRefreshAttemptAsync(Guid marketId, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        db.ChangeTracker.Clear();
        if (await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken) is null) return;
        var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (state is null)
        {
            state = MarketMakerState.Create(marketId, clock.GetUtcNow());
            db.MarketMakerStates.Add(state);
        }
        state.RecordAttempt(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    private async Task<MarketMakerCapital> RequireCapitalAsync(Guid marketId, Guid accountId, CancellationToken ct)
    {
        var capital = await AutomaticMarketPolicy.ClassicApprovedCapital(db).AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId &&
            x.AccountId == accountId && x.ReturnedAt == null, ct);
        if (capital is null) throw new DomainException("mm_capital_approval_required");
        if (capital.PnlBasisVersion < 1) throw new DomainException("mm_pnl_basis_legacy");
        var limit = MarketMakerRuntimeOptions.Read(configuration).MaxPilotLossAtoms;
        var used = await AutomaticMarketPolicy.ClassicApprovedCapital(db).SumAsync(x => (long?)(x.ReservedRiskAtoms + x.FinalLossAtoms), ct) ?? 0;
        if (limit <= 0 || used > limit) throw new DomainException("mm_capital_pilot_limit_exceeded");
        return capital;
    }

    private async Task RequireSuperAdminAsync(Guid actorId, CancellationToken ct)
    {
        if (!await AdminActors.IsActiveSuperAdminAsync(db, actorId, ct)) throw new DomainException("mm_super_admin_required");
    }

    private async Task<MarketMakerRefreshResult> EnforceDisabledRuntimeAsync(Guid marketId, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        db.ChangeTracker.Clear();
        var staleOrders = await db.Orders.AsNoTracking()
            .Where(order => order.MarketId == marketId && order.Source == OrderSource.MarketMaker &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
            .Select(order => new { order.Id, order.AccountId })
            .ToListAsync(cancellationToken);
        if (staleOrders.Count == 0)
            return new MarketMakerRefreshResult(marketId, false, false, 0, 0, null);

        await EfOrderCommandService.LockMarketOrderWalletsAsync(db, marketId, null, cancellationToken);
        var exchangeOnly = !await db.SystemTradingSettings.AsNoTracking().AnyAsync(
            x => x.Id == SystemTradingSettings.SingletonId && x.Mode == SystemTradingSettings.ExchangeWithMm, cancellationToken);
        var approvedAccountIds = await db.MarketMakerCapitals.AsNoTracking().Where(x => x.MarketId == marketId && x.ReturnedAt == null)
            .Select(x => x.AccountId).ToArrayAsync(cancellationToken);
        if (exchangeOnly && staleOrders.All(x => approvedAccountIds.Contains(x.AccountId)))
        {
            foreach (var order in staleOrders) await orderCommands.CancelAsync(order.AccountId, order.Id, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketMakerRefreshResult(marketId, false, false, 0, staleOrders.Count, null);
        }

        try
        {
            var now = clock.GetUtcNow();
            var market = await db.Markets.SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken)
                ?? throw new DomainException("Market with a stale market-maker order was not found.");
            if (market.Status == MarketStatus.Open)
            {
                market.Suspend(now);
                await db.SaveChangesAsync(cancellationToken);
            }
            db.ChangeTracker.Clear();

            var openOrders = await db.Orders.AsNoTracking()
                .Where(order => order.MarketId == marketId &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
                .Select(order => new { order.Id, order.AccountId })
                .ToListAsync(cancellationToken);
            foreach (var order in openOrders)
                await orderCommands.CancelAsync(order.AccountId, order.Id, cancellationToken);

            db.ChangeTracker.Clear();
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is not null && !config.KillSwitch) config.SetKillSwitch(true, now);
            var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            state?.RecordError(MarketMakerRuntimeOptions.Read(configuration).Enabled ? "mm_capital_approval_required" :
                "Active market-maker order detected while runtime is disabled.", now);
            market = await db.Markets.SingleAsync(x => x.Id == marketId, cancellationToken);
            var payload = JsonSerializer.Serialize(new
            {
                MarketId = marketId,
                Status = market.Status.ToString(),
                Incident = "stale-market-maker-orders",
                MarketMakerOrders = staleOrders.Count,
                CancelledOrders = openOrders.Count,
                DetectedAt = now
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", marketId,
                RealtimePayloadJson.Serialize(new { MarketId = marketId, Status = market.Status.ToString() }), now));
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("system.critical-incident", payload, now));
            await db.SaveChangesAsync(cancellationToken);
            logger.LogCritical("Market {MarketId} was suspended because {Count} market-maker orders existed while the runtime was disabled", marketId, staleOrders.Count);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketMakerRefreshResult(marketId, false, true, 0, openOrders.Count, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogCritical(exception, "Unable to enforce disabled market-maker invariant for market {MarketId}", marketId);
            return new MarketMakerRefreshResult(marketId, false, true, 0, 0, exception.Message);
        }
    }

    private async Task<int> CancelOwnOrdersAsync(Guid marketId, Guid accountId, CancellationToken cancellationToken)
    {
        var orders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId && x.AccountId == accountId && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).Select(x => x.Id).ToListAsync(cancellationToken);
        foreach (var orderId in orders) await orderCommands.CancelAsync(accountId, orderId, cancellationToken);
        return orders.Count;
    }

    private async Task RecordSuccessAsync(Guid marketId, long bookVersion, CancellationToken cancellationToken, bool clearError = true)
    {
        db.ChangeTracker.Clear(); var state = await db.MarketMakerStates.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        if (clearError) state.RecordSuccess(bookVersion, clock.GetUtcNow());
        else state.RecordHeartbeat(bookVersion, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string SwitchReason(string? reason, bool emergencyStop)
    {
        if (emergencyStop)
        {
            var text = reason?.Trim();
            return string.IsNullOrEmpty(text) ? "Emergency MM stop" : text[..Math.Min(text.Length, 1000)];
        }
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < 5 or > 1000)
            throw new DomainException("mm_switch_reason_required");
        return reason.Trim();
    }

    private async Task AuditSwitchAsync(Guid marketId, Guid actorId, string reason, string before, CancellationToken ct)
    {
        // Lock the actor after cancellation's wallet locks; never invert the trading lock order.
        var actor = await AdminActors.LockAsync(db, actorId, ct);
        if (!AdminActors.IsActiveSuperAdmin(actor)) throw new DomainException("mm_super_admin_required");
        var after = await db.MarketMakerConfigs.AsNoTracking().SingleAsync(x => x.MarketId == marketId, ct);
        var now = clock.GetUtcNow();
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.mm-switch", JsonSerializer.Serialize(new
        {
            actorId, entityType = "market", entityId = marketId, action = "mm-switch", reason,
            before, after = JsonSerializer.Serialize(after), timestamp = now
        }), now));
        await db.SaveChangesAsync(ct);
    }

    private static Guid DeterministicGuid(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value)); return new Guid(hash.AsSpan(0, 16));
    }
}
