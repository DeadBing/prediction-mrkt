using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

/// <summary>
/// Releases the open risk of a deactivated white label (ADR 0004). Its clients can no longer sign in, so their
/// resting orders would keep executing in the shared book with nobody able to withdraw them. Every minute this
/// service cancels the active orders of clients whose white label is suspended or switched off, through the normal
/// order command path with its own locks. The pass is idempotent and needs no job row: a finished cancellation is
/// simply no longer found, and a re-activated white label is no longer selected. Positions stay and settle normally.
/// </summary>
internal sealed class WhiteLabelDeactivationService(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<WhiteLabelDeactivationService> logger) : BackgroundService
{
    internal const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
                if (!db.Database.IsNpgsql()) continue;
                await CancelOrdersOfDeactivatedAsync(db, scope.ServiceProvider.GetRequiredService<IOrderCommandService>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "White-label deactivation cleanup will retry on the next tick"); }
        }
    }

    internal static async Task<int> CancelOrdersOfDeactivatedAsync(PredictionMarketDbContext db, IOrderCommandService orders,
        CancellationToken ct)
    {
        var cancelled = 0;
        var attempted = new HashSet<Guid>();
        while (true)
        {
            var batch = await (from order in db.Orders.AsNoTracking()
                               join wallet in db.WalletAccounts.AsNoTracking() on order.AccountId equals wallet.Id
                               join user in db.Users.AsNoTracking() on wallet.OwnerUserId equals user.Id
                               join label in db.WhiteLabels.AsNoTracking() on user.WhiteLabelId equals label.Id
                               join account in db.Accounts.AsNoTracking() on user.AccountId equals account.Id
                               where (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled) &&
                                     (account.IsBlocked || user.IsBlocked || (label.Id != WhiteLabel.PlatformId &&
                                         (label.Status == WhiteLabelStatus.Suspended || label.DisabledAt != null)))
                               orderby order.CreatedAt, order.Id
                               select new { order.Id, order.AccountId }).Take(BatchSize).ToListAsync(ct);
            // An order still listed after its own cancellation attempt is left for the next tick, so one pass always ends.
            batch = batch.Where(x => attempted.Add(x.Id)).ToList();
            if (batch.Count == 0) return cancelled;
            var progressed = 0;
            foreach (var item in batch)
            {
                db.ChangeTracker.Clear();
                // The command re-reads the order under its market lock; an order that filled or was cancelled
                // meanwhile is returned unchanged, so a concurrent pass or a racing fill is harmless.
                var result = await orders.CancelAsync(item.AccountId, item.Id, ct);
                if (result is not null) progressed++;
            }
            cancelled += progressed;
            if (progressed == 0) return cancelled;
        }
    }
}
