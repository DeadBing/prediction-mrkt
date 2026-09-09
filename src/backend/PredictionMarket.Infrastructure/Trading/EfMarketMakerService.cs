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
    IMarketMakerCapitalService capitalService) : IMarketMakerService
{
    public async Task<MarketMakerRefreshResult> ConfigureMarketAsync(Guid marketId, MarketMakerConfiguration request, CancellationToken cancellationToken = default)
    {
        if (request.Enabled && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
            throw new DomainException("System market-maker orders are disabled for the launch runtime.");
        await using (var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null)
        {
            if (request.Enabled) await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            else await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            db.ChangeTracker.Clear();
            if (!await db.Markets.AnyAsync(x => x.Id == marketId, cancellationToken)) throw new DomainException("Market was not found.");
            var account = await db.WalletAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.SystemAccountId, cancellationToken);
            if (account?.Kind is not (WalletAccountKind.SystemMarketMaker or WalletAccountKind.MarketMakerRisk)) throw new DomainException("Configured MM account is not a system market-maker account.");
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is null) { config = MarketMakerConfig.Create(marketId, request.SystemAccountId, clock.GetUtcNow()); db.MarketMakerConfigs.Add(config); }
            if (config.SystemAccountId != request.SystemAccountId) throw new DomainException("System market-maker account is immutable.");
            var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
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
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return new MarketMakerRefreshResult(marketId, false, halted, 0, cancelled, null);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        db.ChangeTracker.Clear();
        return await RefreshMarketAsync(marketId, cancellationToken);
    }

    public async Task<MarketMakerRefreshResult?> SetKillSwitchAsync(Guid marketId, bool active, CancellationToken cancellationToken = default)
    {
        if (!active && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
            throw new DomainException("System market-maker orders are disabled for the launch runtime.");
        await using (var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null)
        {
            if (active) await PlatformSafetyGate.AcquireSharedAsync(db, cancellationToken);
            else await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            db.ChangeTracker.Clear();
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is null) return null;
            if (!active) await RequireCapitalAsync(marketId, config.SystemAccountId, cancellationToken);
            config.SetKillSwitch(active, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            if (active)
            {
                var cancelled = await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return new MarketMakerRefreshResult(marketId, false, true, 0, cancelled, null);
            }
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
            return await RefreshLockedAsync(marketId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Market maker refresh failed for {MarketId}; activating kill switch", marketId);
            try
            {
                await HaltAfterFailureAsync(marketId, exception.Message, cancellationToken);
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

        var cancelled = await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
        db.ChangeTracker.Clear();
        if (!config.Enabled || config.KillSwitch || !market.AcceptsOrdersAt(clock.GetUtcNow()))
        {
            var stoppedBookVersion = await db.Markets.Where(x => x.Id == marketId).Select(x => x.BookVersion).SingleAsync(cancellationToken);
            await RecordSuccessAsync(marketId, stoppedBookVersion, cancellationToken, clearError: !config.KillSwitch);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new MarketMakerRefreshResult(marketId, false, config.KillSwitch, 0, cancelled, null);
        }
        await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);

        var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == config.SystemAccountId, cancellationToken);
        if (wallet.Kind != WalletAccountKind.MarketMakerRisk) throw new DomainException("mm_capital_approval_required");
        var capital = await RequireCapitalAsync(marketId, config.SystemAccountId, cancellationToken);
        var initialRisk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(wallet.AvailableAtoms + wallet.ReservedAtoms), cancellationToken);
        if (initialRisk.WorstLossAtoms > capital.MaxLossAtoms) throw new DomainException("mm_capital_risk_limit");
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == marketId).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var positions = await db.Positions.AsNoTracking().Where(x => x.AccountId == config.SystemAccountId && outcomeIds.Contains(x.OutcomeId))
            .ToDictionaryAsync(x => x.OutcomeId, cancellationToken);
        if (positions.Values.Any(x => x.ReservedQuantity != 0)) throw new DomainException("MM inventory remains reserved after quote cancellation.");

        var userOrders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId && x.AccountId != config.SystemAccountId &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).ToListAsync(cancellationToken);
        var lastPrices = await db.Fills.AsNoTracking().Where(x => x.MarketId == marketId).GroupBy(x => x.OutcomeId)
            .Select(group => new { OutcomeId = group.Key, Price = group.OrderByDescending(x => x.CreatedAt).Select(x => x.PriceAtoms).First() })
            .ToDictionaryAsync(x => x.OutcomeId, x => x.Price, cancellationToken);
        var inputs = outcomes.Select(outcome =>
        {
            var bids = userOrders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Buy).Select(x => x.LimitPriceAtoms).ToArray();
            var asks = userOrders.Where(x => x.OutcomeId == outcome.Id && x.Side == OrderSide.Sell).Select(x => x.LimitPriceAtoms).ToArray();
            decimal weight = bids.Length > 0 && asks.Length > 0 ? (bids.Max() + asks.Min()) / 2m
                : lastPrices.TryGetValue(outcome.Id, out var last) ? last : outcome.InitialProbabilityBps;
            return new MarketMakerOutcomeInput(outcome.Id, weight, outcome.SortOrder, positions.GetValueOrDefault(outcome.Id)?.Quantity ?? 0);
        }).ToArray();
        var plan = MarketMakerQuotePlanner.Build(inputs, config.SpreadAtoms, config.Levels, config.LevelSpacingAtoms,
            config.QuoteSize, config.MaxCashBudgetAtoms, wallet.AvailableAtoms, config.MaxInventoryPerOutcome);

        var placed = 0;
        foreach (var quote in plan.Quotes.OrderBy(x => x.Level).ThenBy(x => x.OutcomeId).ThenBy(x => x.Side))
        {
            var currentWallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == config.SystemAccountId, cancellationToken);
            var risk = await EfMarketMakerRisk.ReadAsync(db, capital, checked(currentWallet.AvailableAtoms + currentWallet.ReservedAtoms), cancellationToken);
            var quantity = MarketMakerRiskCalculator.AllowedQuantity(risk, capital.MaxLossAtoms,
                new MarketMakerRiskOrder(quote.OutcomeId, quote.Side, quote.PriceAtoms, quote.Quantity));
            if (quantity == 0) continue;
            var clientOrderId = DeterministicGuid($"mm:{config.Id}:{refreshVersion}:{quote.OutcomeId}:{quote.Side}:{quote.Level}:{quote.PriceAtoms}");
            await orderCommands.PlaceAsync(new PlaceOrderCommand(config.SystemAccountId, marketId, quote.OutcomeId, quote.Side,
                OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, quote.PriceAtoms, quantity, clientOrderId), cancellationToken);
            db.ChangeTracker.Clear();
            placed++;
        }
        if (placed == 0 && plan.Quotes.Count > 0) throw new DomainException("mm_capital_risk_limit");
        var bookVersion = await db.Markets.AsNoTracking().Where(x => x.Id == marketId).Select(x => x.BookVersion).SingleAsync(cancellationToken);
        await RecordSuccessAsync(marketId, bookVersion, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new MarketMakerRefreshResult(marketId, true, false, placed, cancelled, null);
    }

    private async Task HaltAfterFailureAsync(Guid marketId, string error, CancellationToken cancellationToken)
    {
        // RefreshLockedAsync has already rolled back. Cleanup must remain available during platform safe-stop.
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (config is null) return;
        await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
        db.ChangeTracker.Clear();
        config = await db.MarketMakerConfigs.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (state is null) { state = MarketMakerState.Create(marketId, clock.GetUtcNow()); db.MarketMakerStates.Add(state); }
        config.SetKillSwitch(true, clock.GetUtcNow());
        state.RecordError(error, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<MarketMakerBatchResult> RefreshConfiguredMarketsAsync(int maxMarkets, CancellationToken cancellationToken = default)
    {
        try { await capitalService.ReturnSettledAsync(maxMarkets, cancellationToken); }
        catch (DomainException exception) { logger.LogWarning(exception, "MM capital return deferred; quote cancellation remains available"); }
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
                (config.Enabled && !config.KillSwitch && db.Markets.Any(market => market.Id == config.MarketId && market.Status == MarketStatus.Open)) ||
                db.Orders.Any(order => order.MarketId == config.MarketId && order.AccountId == config.SystemAccountId &&
                    order.Source == OrderSource.MarketMaker && (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)))
            .OrderBy(x => db.MarketMakerStates.Where(state => state.MarketId == x.MarketId)
                .Select(state => (DateTimeOffset?)state.UpdatedAt).FirstOrDefault() ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.MarketId).Select(x => x.MarketId)
            .Take(Math.Clamp(maxMarkets, 1, 100)).ToListAsync(cancellationToken);
        var refreshed = 0; var halted = 0; var skipped = 0; var failed = 0;
        foreach (var id in ids)
        {
            var result = await RefreshMarketAsync(id, cancellationToken); db.ChangeTracker.Clear();
            if (result.Error is not null) failed++;
            else if (result.Halted) halted++;
            else if (result.Refreshed) refreshed++;
            else skipped++;
        }
        return new MarketMakerBatchResult(refreshed, halted, skipped, failed);
    }

    private async Task<MarketMakerCapital> RequireCapitalAsync(Guid marketId, Guid accountId, CancellationToken ct)
    {
        var capital = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId &&
            x.AccountId == accountId && x.ReturnedAt == null, ct);
        if (capital is null) throw new DomainException("mm_capital_approval_required");
        var limit = MarketMakerRuntimeOptions.Read(configuration).MaxPilotLossAtoms;
        var used = await db.MarketMakerCapitals.SumAsync(x => (long?)(x.ReservedRiskAtoms + x.FinalLossAtoms), ct) ?? 0;
        if (limit <= 0 || used > limit) throw new DomainException("mm_capital_pilot_limit_exceeded");
        return capital;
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
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", marketId, payload, now));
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

    private static Guid DeterministicGuid(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value)); return new Guid(hash.AsSpan(0, 16));
    }
}
