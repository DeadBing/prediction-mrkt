using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

internal sealed class EfMarketLifecycleAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    TimeProvider clock,
    ILogger<EfMarketLifecycleAutomationService> logger) : IMarketLifecycleAutomationService
{
    private const int MaxOrdersPerMarketPerCycle = 1_000;
    private static readonly JsonSerializerOptions PublicEventJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<MarketLifecycleCycleResult> RunCycleAsync(
        int maxMarkets,
        CancellationToken cancellationToken = default)
    {
        var batchSize = Math.Clamp(maxMarkets, 1, 500);
        var now = clock.GetUtcNow().ToUniversalTime();
        // Economic-release markets always remain owned by their group-aware monitor. That monitor keeps closing
        // existing groups even when discovery/resolution is disabled, so this per-market pass must never split them.
        // Natural markets are excluded for a different reason: their own cycle also has to release resting orders at
        // the betting boundary, which is more than a day before the market closes.
        var marketIds = await db.Markets.AsNoTracking()
            .Where(market => !db.HourlyMarketJobs.Any(job => job.MarketId == market.Id) &&
                !db.EconomicReleaseMarkets.Any(link => link.MarketId == market.Id) &&
                !db.NaturalEarthquakeMarkets.Any(link => link.MarketId == market.Id) &&
                !db.NaturalWeatherMarkets.Any(link => link.MarketId == market.Id) &&
                !db.FootballMatchMarkets.Any(link => link.MarketId == market.Id) &&
                ((market.Status == MarketStatus.Scheduled && market.OpensAt <= now) ||
                 (market.ClosesAt <= now &&
                  (market.Status == MarketStatus.Scheduled || market.Status == MarketStatus.Open ||
                   market.Status == MarketStatus.Suspended || market.Status == MarketStatus.Closing))))
            .OrderBy(market => market.ClosesAt)
            .ThenBy(market => market.OpensAt)
            .ThenBy(market => market.Id)
            .Select(market => market.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var opened = 0;
        var closed = 0;
        var cancelled = 0;
        var failed = 0;
        foreach (var marketId in marketIds)
        {
            try
            {
                db.ChangeTracker.Clear();
                var result = await AdvanceMarketAsync(marketId, now, cancellationToken);
                if (result.Opened) opened++;
                if (result.Closed) closed++;
                cancelled += result.OrdersCancelled;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                logger.LogError(exception, "Scheduled lifecycle failed for market {MarketId}", marketId);
            }
        }

        return new MarketLifecycleCycleResult(marketIds.Count, opened, closed, cancelled, failed);
    }

    private async Task<MarketAdvanceResult> AdvanceMarketAsync(
        Guid marketId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var state = await PrepareTransitionAsync(marketId, now, cancellationToken);
        if (state == PreparedTransition.Opened) return new MarketAdvanceResult(true, false, 0);
        if (state != PreparedTransition.ReadyToClose) return MarketAdvanceResult.None;

        db.ChangeTracker.Clear();
        var orders = await db.Orders.AsNoTracking()
            .Where(order => order.MarketId == marketId &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
            .OrderBy(order => order.BookSequence)
            .ThenBy(order => order.Id)
            .Select(order => new { order.Id, order.AccountId })
            .Take(MaxOrdersPerMarketPerCycle)
            .ToListAsync(cancellationToken);

        var cancelled = 0;
        foreach (var order in orders)
        {
            var result = await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);
            if (result?.Status == OrderStatus.Expired) cancelled++;
        }

        db.ChangeTracker.Clear();
        if (await db.Orders.AsNoTracking().AnyAsync(order => order.MarketId == marketId &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled), cancellationToken))
            return new MarketAdvanceResult(false, false, cancelled);

        var didClose = await CompleteCloseAsync(marketId, now, cancelled, cancellationToken);
        return new MarketAdvanceResult(false, didClose, cancelled);
    }

    private async Task<PreparedTransition> PrepareTransitionAsync(
        Guid marketId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken);
        if (market is null || await IsAutomationOwnedMarketAsync(marketId, cancellationToken))
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return PreparedTransition.None;
        }
        await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);

        if (market.Status == MarketStatus.Scheduled && now >= market.OpensAt && now < market.ClosesAt)
        {
            market.Open(now);
            AddLifecycleEvent(market, "open", now);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return PreparedTransition.Opened;
        }

        if (now < market.ClosesAt || market.Status is not
            (MarketStatus.Scheduled or MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing))
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return PreparedTransition.None;
        }

        if (market.Status is MarketStatus.Open or MarketStatus.Suspended)
        {
            market.BeginClosing(now);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return PreparedTransition.ReadyToClose;
    }

    private async Task<bool> CompleteCloseAsync(
        Guid marketId,
        DateTimeOffset now,
        int cancelledOrders,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken);
        if (market is null || await IsAutomationOwnedMarketAsync(marketId, cancellationToken) || now < market.ClosesAt)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return false;
        }
        await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);

        if (await db.Orders.AsNoTracking().AnyAsync(order => order.MarketId == marketId &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled), cancellationToken))
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return false;
        }

        if (market.Status == MarketStatus.Scheduled) market.CloseUnopened(now);
        else if (market.Status == MarketStatus.Closing) market.CompleteClosing(now);
        else
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return false;
        }

        AddLifecycleEvent(market, "close", now, cancelledOrders);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private void AddLifecycleEvent(Market market, string action, DateTimeOffset now, int cancelledOrders = 0) =>
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
            JsonSerializer.Serialize(new
            {
                MarketId = market.Id,
                Status = market.Status.ToString(),
                Action = action,
                Automated = true,
                Automation = "scheduled-lifecycle",
                ExpiredOrders = cancelledOrders
            }, PublicEventJsonOptions), now));

    /// <summary>
    /// A market owned by dedicated automation is left alone. Economic releases stay owned even when calendar
    /// discovery/resolution is disabled because their monitor preserves the three-market group close invariant, and
    /// natural markets stay owned because their cycle also ends betting before the observation window closes.
    /// </summary>
    private async Task<bool> IsAutomationOwnedMarketAsync(Guid marketId, CancellationToken cancellationToken)
    {
        if (await db.HourlyMarketJobs.AsNoTracking().AnyAsync(job => job.MarketId == marketId, cancellationToken))
            return true;
        if (await db.EconomicReleaseMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken))
            return true;
        if (await db.NaturalEarthquakeMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken))
            return true;
        if (await db.NaturalWeatherMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken))
            return true;
        return await db.FootballMatchMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken);
    }

    private sealed record MarketAdvanceResult(bool Opened, bool Closed, int OrdersCancelled)
    {
        public static MarketAdvanceResult None { get; } = new(false, false, 0);
    }

    private enum PreparedTransition { None, Opened, ReadyToClose }
}
