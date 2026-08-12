using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfMarketMakerService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfMarketMakerService> logger) : IMarketMakerService
{
    public async Task<MarketMakerRefreshResult> RefreshMarketAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        if (!MarketMakerRuntimeOptions.Read(configuration).Enabled)
            return await EnforceDisabledRuntimeAsync(marketId, cancellationToken);
        if (!await TryAcquireLockAsync(marketId, cancellationToken))
        {
            await db.Database.CloseConnectionAsync();
            return new MarketMakerRefreshResult(marketId, false, false, 0, 0, null);
        }
        try
        {
            var config = await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (config is null) return new MarketMakerRefreshResult(marketId, false, false, 0, 0, null);
            var state = await db.MarketMakerStates.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (state is null) { state = MarketMakerState.Create(marketId, clock.GetUtcNow()); db.MarketMakerStates.Add(state); }
            var refreshVersion = state.BeginRefresh(clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken); db.ChangeTracker.Clear();

            var cancelled = await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken);
            db.ChangeTracker.Clear();
            var market = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == marketId, cancellationToken);
            if (!config.Enabled || config.KillSwitch || !market.AcceptsOrdersAt(clock.GetUtcNow()))
            {
                await RecordSuccessAsync(marketId, market.BookVersion, cancellationToken);
                return new MarketMakerRefreshResult(marketId, false, config.KillSwitch, 0, cancelled, null);
            }

            var wallet = await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == config.SystemAccountId, cancellationToken);
            if (wallet.Kind != WalletAccountKind.SystemMarketMaker) throw new DomainException("Configured MM account is not a system market-maker account.");
            var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == marketId).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
            var positions = await db.Positions.AsNoTracking().Where(x => x.AccountId == config.SystemAccountId && outcomes.Select(o => o.Id).Contains(x.OutcomeId))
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
                var clientOrderId = DeterministicGuid($"mm:{config.Id}:{refreshVersion}:{quote.OutcomeId}:{quote.Side}:{quote.Level}:{quote.PriceAtoms}");
                await orderCommands.PlaceAsync(new PlaceOrderCommand(config.SystemAccountId, marketId, quote.OutcomeId, quote.Side,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, quote.PriceAtoms, quote.Quantity, clientOrderId), cancellationToken);
                db.ChangeTracker.Clear();
                placed++;
            }
            db.ChangeTracker.Clear();
            var bookVersion = await db.Markets.AsNoTracking().Where(x => x.Id == marketId).Select(x => x.BookVersion).SingleAsync(cancellationToken);
            await RecordSuccessAsync(marketId, bookVersion, cancellationToken);
            return new MarketMakerRefreshResult(marketId, true, false, placed, cancelled, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Market maker refresh failed for {MarketId}; activating kill switch", marketId);
            try
            {
                db.ChangeTracker.Clear();
                var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
                if (config is not null)
                {
                    await CancelOwnOrdersAsync(marketId, config.SystemAccountId, cancellationToken); db.ChangeTracker.Clear();
                    config = await db.MarketMakerConfigs.SingleAsync(x => x.MarketId == marketId, cancellationToken);
                    var state = await db.MarketMakerStates.SingleAsync(x => x.MarketId == marketId, cancellationToken);
                    config.SetKillSwitch(true, clock.GetUtcNow()); state.RecordError(exception.Message, clock.GetUtcNow());
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception stopException) when (stopException is not OperationCanceledException)
            {
                logger.LogCritical(stopException, "Unable to stop MM after refresh failure for {MarketId}", marketId);
            }
            return new MarketMakerRefreshResult(marketId, false, true, 0, 0, exception.Message);
        }
        finally { await ReleaseLockAsync(marketId, CancellationToken.None); }
    }

    public async Task<MarketMakerBatchResult> RefreshConfiguredMarketsAsync(int maxMarkets, CancellationToken cancellationToken = default)
    {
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
            .OrderBy(x => x.UpdatedAt).Select(x => x.MarketId)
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

    private async Task<MarketMakerRefreshResult> EnforceDisabledRuntimeAsync(Guid marketId, CancellationToken cancellationToken)
    {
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
            state?.RecordError("Active market-maker order detected while runtime is disabled.", now);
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

    private async Task RecordSuccessAsync(Guid marketId, long bookVersion, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear(); var state = await db.MarketMakerStates.SingleAsync(x => x.MarketId == marketId, cancellationToken);
        state.RecordSuccess(bookVersion, clock.GetUtcNow()); await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> TryAcquireLockAsync(Guid marketId, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.CommandText = "SELECT pg_try_advisory_lock(hashtextextended(@market_id, 0))";
        command.Parameters.AddWithValue("market_id", marketId.ToString());
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private async Task ReleaseLockAsync(Guid marketId, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
            command.CommandText = "SELECT pg_advisory_unlock(hashtextextended(@market_id, 0))";
            command.Parameters.AddWithValue("market_id", marketId.ToString());
            await command.ExecuteScalarAsync(cancellationToken);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static Guid DeterministicGuid(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value)); return new Guid(hash.AsSpan(0, 16));
    }
}
