using Microsoft.EntityFrameworkCore;
using PredictionMarket.Infrastructure.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

internal sealed class ClientRiskBackgroundService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ClientRiskBackgroundService> logger) : BackgroundService
{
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
                await ClientRiskMonitor.EvaluateAsync(db, clock.GetUtcNow(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Client risk evaluation will retry on the next tick"); }
        }
    }
}
