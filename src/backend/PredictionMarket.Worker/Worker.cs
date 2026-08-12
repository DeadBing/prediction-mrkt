using PredictionMarket.Application.Abstractions;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Worker;

public sealed class Worker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var marketMakerOptions = MarketMakerRuntimeOptions.Read(configuration);
        var refreshSeconds = marketMakerOptions.RefreshSeconds;
        var automationSeconds = Math.Clamp(configuration.GetValue("HourlyAutomation:CycleSeconds", 30), 30, 300);
        var lifecycleSeconds = Math.Clamp(configuration.GetValue("MarketLifecycle:CycleSeconds", 30), 5, 300);
        var safetySeconds = Math.Clamp(configuration.GetValue("PlatformSafety:ReconcileSeconds", 30), 5, 300);
        var lifecycleMaxMarkets = Math.Clamp(configuration.GetValue("MarketLifecycle:MaxMarketsPerCycle", 100), 1, 500);
        var maxMarkets = marketMakerOptions.MaxMarketsPerCycle;
        var nextAutomationAt = DateTimeOffset.MinValue;
        var nextSafetyAt = DateTimeOffset.MinValue;
        var nextLifecycleAt = DateTimeOffset.MinValue;
        var nextMarketMakerAt = DateTimeOffset.MinValue;
        // Keep settlement latency independent from the launch-disabled market maker.
        var tickSeconds = Math.Min(safetySeconds, Math.Min(refreshSeconds, Math.Min(automationSeconds, lifecycleSeconds)));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(tickSeconds));
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            try
            {
                var now = clock.GetUtcNow();
                PlatformSafetyStatus safetyStatus;
                await using (var safetyScope = scopes.CreateAsyncScope())
                {
                    var safetyService = safetyScope.ServiceProvider.GetRequiredService<IPlatformSafetyService>();
                    if (now >= nextSafetyAt)
                    {
                        nextSafetyAt = now.AddSeconds(safetySeconds);
                        var safety = await safetyService.ReconcileAndStopAsync(stoppingToken);
                        safetyStatus = safety.Status;
                        if (safety.SafeStopActivated)
                            logger.LogCritical(
                                "Platform safe-stop activated after reconciliation drift in {Count} market(s): {MarketIds}",
                                safety.InvalidMarketIds.Count,
                                string.Join(",", safety.InvalidMarketIds));
                    }
                    else
                    {
                        safetyStatus = await safetyService.GetAsync(stoppingToken);
                    }
                }
                if (now >= nextAutomationAt)
                {
                    nextAutomationAt = now.AddSeconds(automationSeconds);
                    try
                    {
                        await using var automationScope = scopes.CreateAsyncScope();
                        var automation = await automationScope.ServiceProvider.GetRequiredService<IHourlyMarketAutomationService>().RunCycleAsync(stoppingToken);
                        if (automation.MarketsCreated > 0 || automation.MarketsOpened > 0 || automation.MarketsClosed > 0 ||
                            automation.ResolutionsCreated > 0 || automation.JobsCompleted > 0 || automation.Retried > 0 || automation.Failed > 0)
                            logger.LogInformation("Hourly automation: {Created} created, {Opened} opened, {Closed} closed, {Resolved} resolving, {Completed} completed, {Retried} retried, {Failed} failed",
                                automation.MarketsCreated, automation.MarketsOpened, automation.MarketsClosed, automation.ResolutionsCreated,
                                automation.JobsCompleted, automation.Retried, automation.Failed);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception) { logger.LogError(exception, "Hourly automation iteration failed"); }
                }

                if (now >= nextLifecycleAt)
                {
                    nextLifecycleAt = now.AddSeconds(lifecycleSeconds);
                    try
                    {
                        await using var lifecycleScope = scopes.CreateAsyncScope();
                        var lifecycle = await lifecycleScope.ServiceProvider.GetRequiredService<IMarketLifecycleAutomationService>()
                            .RunCycleAsync(lifecycleMaxMarkets, stoppingToken);
                        if (lifecycle.MarketsOpened > 0 || lifecycle.MarketsClosed > 0 ||
                            lifecycle.OrdersCancelled > 0 || lifecycle.Failed > 0)
                            logger.LogInformation("Scheduled market lifecycle: {Opened} opened, {Closed} closed, {Cancelled} orders cancelled, {Failed} failed",
                                lifecycle.MarketsOpened, lifecycle.MarketsClosed, lifecycle.OrdersCancelled, lifecycle.Failed);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception) { logger.LogError(exception, "Scheduled market lifecycle iteration failed"); }
                }

                if (now >= nextMarketMakerAt)
                {
                    nextMarketMakerAt = now.AddSeconds(refreshSeconds);
                    await using var marketMakerScope = scopes.CreateAsyncScope();
                    var marketMaker = await marketMakerScope.ServiceProvider.GetRequiredService<IMarketMakerService>()
                        .RefreshConfiguredMarketsAsync(maxMarkets, stoppingToken);
                    if (marketMaker.Refreshed > 0 || marketMaker.Halted > 0 || marketMaker.Failed > 0)
                        logger.LogInformation("Market-maker batch: {Refreshed} refreshed, {Halted} halted, {Skipped} skipped, {Failed} failed",
                            marketMaker.Refreshed, marketMaker.Halted, marketMaker.Skipped, marketMaker.Failed);
                    if (marketMaker.Halted > 0 || marketMaker.Failed > 0)
                        logger.LogCritical(marketMakerOptions.Enabled
                            ? "One or more market makers were stopped by their kill switch after an invariant or refresh error"
                            : "Market-maker orders were detected while the runtime was disabled; affected markets were safely suspended");
                }

                if (!safetyStatus.IsStopped)
                {
                    await using var settlementScope = scopes.CreateAsyncScope();
                    var settlements = await settlementScope.ServiceProvider.GetRequiredService<IMarketSettlementService>().ProcessPendingAsync(10, stoppingToken);
                    if (settlements.Processed > 0 || settlements.Failed > 0)
                        logger.LogInformation("Settlement batch: {Processed} processed, {AlreadyTerminal} already terminal, {Failed} failed",
                            settlements.Processed, settlements.AlreadyTerminal, settlements.Failed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Worker iteration failed"); }
        }
    }
}
