using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Worker;

public sealed class Worker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var refreshSeconds = Math.Clamp(configuration.GetValue("MarketMaker:RefreshSeconds", 5), 1, 300);
        var automationSeconds = Math.Clamp(configuration.GetValue("HourlyAutomation:CycleSeconds", 120), 30, 300);
        var maxMarkets = Math.Clamp(configuration.GetValue("MarketMaker:MaxMarketsPerCycle", 100), 1, 100);
        var nextAutomationAt = DateTimeOffset.MinValue;
        var nextMarketMakerAt = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Min(refreshSeconds, automationSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = clock.GetUtcNow();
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
                        logger.LogCritical("One or more market makers were stopped by their kill switch after an invariant or refresh error");
                }

                await using var settlementScope = scopes.CreateAsyncScope();
                var settlements = await settlementScope.ServiceProvider.GetRequiredService<IMarketSettlementService>().ProcessPendingAsync(10, stoppingToken);
                if (settlements.Processed > 0 || settlements.Failed > 0)
                    logger.LogInformation("Settlement batch: {Processed} processed, {AlreadyTerminal} already terminal, {Failed} failed",
                        settlements.Processed, settlements.AlreadyTerminal, settlements.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Worker iteration failed"); }
        }
    }
}
