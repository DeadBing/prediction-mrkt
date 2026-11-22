using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Worker;

public sealed class Worker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var loopsCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        // Calendar discovery walks up to four weeks of provider days one request at a time. Discovery and monitoring
        // are separate loops so a slow provider horizon can never delay the close/observation/resolution pass.
        var loops = new[]
        {
            RunProvisioningLoopAsync(loopsCancellation.Token),
            RunMaintenanceLoopAsync(loopsCancellation.Token),
            RunEconomicCalendarSyncLoopAsync(loopsCancellation.Token),
            RunEconomicCalendarMonitorLoopAsync(loopsCancellation.Token),
            RunNaturalEarthquakeIngestionLoopAsync(loopsCancellation.Token),
            RunNaturalEarthquakeMarketLoopAsync(loopsCancellation.Token),
            RunNaturalWeatherMarketLoopAsync(loopsCancellation.Token),
            RunNaturalWeatherSettlementLoopAsync(loopsCancellation.Token),
            RunFootballOddsSyncLoopAsync(loopsCancellation.Token),
            RunFootballOddsMonitorLoopAsync(loopsCancellation.Token)
        };
        var firstCompleted = await Task.WhenAny(loops);

        if (!stoppingToken.IsCancellationRequested)
        {
            loopsCancellation.Cancel();
            foreach (var sibling in loops.Where(loop => !ReferenceEquals(loop, firstCompleted)))
            {
                try { await sibling; }
                catch (OperationCanceledException) when (loopsCancellation.IsCancellationRequested) { }
            }

            if (firstCompleted.IsCompletedSuccessfully)
                throw new InvalidOperationException("A worker loop stopped unexpectedly.");
            await firstCompleted;
        }

        loopsCancellation.Cancel();
        try { await Task.WhenAll(loops); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    internal async Task RunEconomicCalendarSyncLoopAsync(CancellationToken stoppingToken)
    {
        var cycleSeconds = Math.Clamp(configuration.GetValue("EconomicCalendar:SyncCycleSeconds", 60), 5, 3_600);
        var cycleDeadline = TimeSpan.FromSeconds(
            Math.Clamp(configuration.GetValue("EconomicCalendar:SyncCycleDeadlineSeconds",
                configuration.GetValue("EconomicCalendar:CycleDeadlineSeconds", 300)), 30, 3_600));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(cycleSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            // A bounded deadline keeps one unreachable provider from stretching a cycle indefinitely; the next tick
            // simply retries whatever did not finish.
            using var deadlineCancellation = new CancellationTokenSource(cycleDeadline, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var calendar = scope.ServiceProvider.GetRequiredService<IEconomicCalendarAutomationService>();
                var sync = await calendar.RunSyncCycleAsync(attemptCancellation.Token);
                if (sync.SyncRan)
                    logger.LogInformation(
                        "Economic-calendar sync: {Days} days fetched, {Discovered} discovered, {Updated} updated, {Created} market groups, {Skipped} skipped, {Failed} failed",
                        sync.DaysFetched, sync.ReleasesDiscovered, sync.ReleasesUpdated, sync.MarketGroupsCreated,
                        sync.Skipped, sync.Failed);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Economic-calendar sync reached its {Seconds}s deadline and will retry", cycleDeadline.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Economic-calendar sync iteration failed"); }
        }
    }

    internal async Task RunEconomicCalendarMonitorLoopAsync(CancellationToken stoppingToken)
    {
        var cycleSeconds = Math.Clamp(configuration.GetValue("EconomicCalendar:MonitorCycleSeconds", 60), 5, 3_600);
        var cycleDeadline = TimeSpan.FromSeconds(
            Math.Clamp(configuration.GetValue("EconomicCalendar:MonitorCycleDeadlineSeconds", 30), 5, 3_600));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(cycleSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            using var deadlineCancellation = new CancellationTokenSource(cycleDeadline, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var monitor = await scope.ServiceProvider.GetRequiredService<IEconomicCalendarAutomationService>()
                    .RunMonitorCycleAsync(attemptCancellation.Token);
                if (monitor.MarketsClosed > 0 || monitor.ActualsObserved > 0 || monitor.ReleasesResolved > 0 ||
                    monitor.ReleasesStalled > 0 || monitor.Retried > 0 || monitor.Failed > 0)
                    logger.LogInformation(
                        "Economic-calendar monitor: {Closed} closed, {Observed} actuals, {Resolved} resolved, {Stalled} stalled, {Retried} retried, {Failed} failed",
                        monitor.MarketsClosed, monitor.ActualsObserved, monitor.ReleasesResolved,
                        monitor.ReleasesStalled, monitor.Retried, monitor.Failed);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Economic-calendar monitor reached its {Seconds}s deadline and will retry", cycleDeadline.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Economic-calendar monitor iteration failed"); }
        }
    }

    internal async Task RunFootballOddsSyncLoopAsync(CancellationToken stoppingToken)
    {
        var cycleSeconds = Math.Clamp(configuration.GetValue("FootballOdds:SyncCycleSeconds", 60), 5, 3_600);
        var cycleDeadline = TimeSpan.FromSeconds(
            Math.Clamp(configuration.GetValue("FootballOdds:SyncCycleDeadlineSeconds", 300), 30, 3_600));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(cycleSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            using var deadlineCancellation = new CancellationTokenSource(cycleDeadline, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var football = scope.ServiceProvider.GetRequiredService<IFootballOddsAutomationService>();
                var sync = await football.RunSyncCycleAsync(attemptCancellation.Token);
                if (sync.SyncRan)
                    logger.LogInformation(
                        "Football-odds sync: {Leagues} leagues fetched, {Discovered} discovered, {Updated} updated, {Created} market groups, {Quotes} quotes, {Skipped} skipped, {Failed} failed, remaining credits {Credits}",
                        sync.LeaguesFetched, sync.MatchesDiscovered, sync.MatchesUpdated, sync.MarketGroupsCreated,
                        sync.OddsQuotesStored, sync.Skipped, sync.Failed, sync.CreditsRemaining);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Football-odds sync reached its {Seconds}s deadline and will retry", cycleDeadline.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Football-odds sync iteration failed"); }
        }
    }

    internal async Task RunFootballOddsMonitorLoopAsync(CancellationToken stoppingToken)
    {
        var cycleSeconds = Math.Clamp(configuration.GetValue("FootballOdds:MonitorCycleSeconds", 60), 5, 3_600);
        var cycleDeadline = TimeSpan.FromSeconds(
            Math.Clamp(configuration.GetValue("FootballOdds:MonitorCycleDeadlineSeconds", 60), 5, 3_600));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(cycleSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            using var deadlineCancellation = new CancellationTokenSource(cycleDeadline, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var monitor = await scope.ServiceProvider.GetRequiredService<IFootballOddsAutomationService>()
                    .RunMonitorCycleAsync(attemptCancellation.Token);
                if (monitor.MarketsClosed > 0 || monitor.ScoresObserved > 0 || monitor.MatchesResolved > 0 ||
                    monitor.MatchesStalled > 0 || monitor.Retried > 0 || monitor.Failed > 0)
                    logger.LogInformation(
                        "Football-odds monitor: {Closed} closed, {Observed} scores, {Resolved} resolved, {Stalled} stalled, {Retried} retried, {Failed} failed",
                        monitor.MarketsClosed, monitor.ScoresObserved, monitor.MatchesResolved,
                        monitor.MatchesStalled, monitor.Retried, monitor.Failed);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Football-odds monitor reached its {Seconds}s deadline and will retry", cycleDeadline.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Football-odds monitor iteration failed"); }
        }
    }

    /// <summary>
    /// Reads new and revised earthquake catalogue windows. Kept separate from the market loop because a full history
    /// backfill walks two years of provider windows and must never delay closing or resolving a live market.
    /// </summary>
    internal Task RunNaturalEarthquakeIngestionLoopAsync(CancellationToken stoppingToken) => RunCycleLoopAsync(
        "Natural earthquake ingestion", "NaturalEarthquake:IngestionCycleSeconds", 300, 30, 3_600,
        "NaturalEarthquake:IngestionCycleDeadlineSeconds", 600, 30, 7_200,
        async (provider, cancellationToken) =>
        {
            var result = await provider.GetRequiredService<INaturalEarthquakeAutomationService>()
                .RunIngestionCycleAsync(cancellationToken);
            return result.WindowsFetched > 0 || result.Failed > 0
                ? $"Natural earthquake ingestion: {result.WindowsFetched} window(s) fetched, {result.EventsStored} event(s) stored, {result.WindowsCompleted} completed, {result.Failed} failed"
                : null;
        }, stoppingToken);

    internal Task RunNaturalEarthquakeMarketLoopAsync(CancellationToken stoppingToken) => RunCycleLoopAsync(
        "Natural earthquake markets", "NaturalEarthquake:MarketCycleSeconds", 60, 15, 3_600,
        "NaturalEarthquake:MarketCycleDeadlineSeconds", 120, 15, 3_600,
        async (provider, cancellationToken) =>
        {
            var result = await provider.GetRequiredService<INaturalEarthquakeAutomationService>()
                .RunMarketCycleAsync(cancellationToken);
            return result.OccurrencesCreated > 0 || result.MarketsClosed > 0 || result.ConditionsMet > 0 ||
                   result.OccurrencesResolved > 0 || result.OccurrencesStalled > 0 || result.Retried > 0 || result.Failed > 0
                ? $"Natural earthquake markets: {result.OccurrencesCreated} created, {result.MarketsClosed} closed, {result.ConditionsMet} condition(s) met, {result.OccurrencesResolved} resolved, {result.OccurrencesStalled} stalled, {result.Retried} retried, {result.Failed} failed"
                : null;
        }, stoppingToken);

    /// <summary>
    /// Provisions tomorrow's temperature markets and advances their lifecycle. The interval has to be well below the
    /// betting buffer, because betting closes only minutes before the local target day begins.
    /// </summary>
    internal Task RunNaturalWeatherMarketLoopAsync(CancellationToken stoppingToken) => RunCycleLoopAsync(
        "Natural weather markets", "NaturalWeather:MarketCycleSeconds", 60, 15, 3_600,
        "NaturalWeather:MarketCycleDeadlineSeconds", 180, 15, 3_600,
        async (provider, cancellationToken) =>
        {
            var result = await provider.GetRequiredService<INaturalWeatherAutomationService>()
                .RunMarketCycleAsync(cancellationToken);
            return result.OccurrencesCreated > 0 || result.MarketsClosed > 0 || result.Retried > 0 || result.Failed > 0
                ? $"Natural weather markets: {result.OccurrencesCreated} created, {result.MarketsClosed} closed, {result.Skipped} skipped, {result.Retried} retried, {result.Failed} failed"
                : null;
        }, stoppingToken);

    internal Task RunNaturalWeatherSettlementLoopAsync(CancellationToken stoppingToken) => RunCycleLoopAsync(
        "Natural weather settlement", "NaturalWeather:SettlementCycleSeconds", 300, 30, 3_600,
        "NaturalWeather:SettlementCycleDeadlineSeconds", 180, 15, 3_600,
        async (provider, cancellationToken) =>
        {
            var result = await provider.GetRequiredService<INaturalWeatherAutomationService>()
                .RunSettlementCycleAsync(cancellationToken);
            return result.Resolved > 0 || result.Stalled > 0 || result.Retried > 0 || result.Failed > 0
                ? $"Natural weather settlement: {result.Observed} observed, {result.Resolved} resolved, {result.Stalled} stalled, {result.Retried} retried, {result.Failed} failed"
                : null;
        }, stoppingToken);

    /// <summary>
    /// One independent automation loop. A bounded per-iteration deadline keeps an unreachable provider from stretching
    /// a cycle indefinitely; the next tick simply retries whatever did not finish.
    /// </summary>
    private async Task RunCycleLoopAsync(
        string name,
        string cycleSettingName,
        int defaultCycleSeconds,
        int minimumCycleSeconds,
        int maximumCycleSeconds,
        string deadlineSettingName,
        int defaultDeadlineSeconds,
        int minimumDeadlineSeconds,
        int maximumDeadlineSeconds,
        Func<IServiceProvider, CancellationToken, Task<string?>> runAsync,
        CancellationToken stoppingToken)
    {
        var cycleSeconds = Math.Clamp(configuration.GetValue(cycleSettingName, defaultCycleSeconds),
            minimumCycleSeconds, maximumCycleSeconds);
        var cycleDeadline = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue(deadlineSettingName, defaultDeadlineSeconds), minimumDeadlineSeconds, maximumDeadlineSeconds));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(cycleSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            using var deadlineCancellation = new CancellationTokenSource(cycleDeadline, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var message = await runAsync(scope.ServiceProvider, attemptCancellation.Token);
                if (message is not null) logger.LogInformation("{Message}", message);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("{Loop} reached its {Seconds}s deadline and will retry", name, cycleDeadline.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "{Loop} iteration failed", name); }
        }
    }

    private async Task RunProvisioningLoopAsync(CancellationToken stoppingToken)
    {
        var hourlyEnabled = configuration.GetValue("HourlyAutomation:Enabled", true);
        var forexEnabled = configuration.GetValue("ForexAutomation:Enabled", false);
        var hourlyGraceSeconds = hourlyEnabled
            ? Math.Clamp(configuration.GetValue("HourlyAutomation:CreationGraceSeconds", 180), 30, 300)
            : 0;
        var forexGraceSeconds = forexEnabled
            ? Math.Clamp(configuration.GetValue("ForexAutomation:CreationGraceSeconds", 180), 30, 300)
            : 0;
        var creationGraceSeconds = Math.Max(hourlyGraceSeconds, forexGraceSeconds);
        if (creationGraceSeconds == 0) creationGraceSeconds = 180;
        var creationGrace = TimeSpan.FromSeconds(creationGraceSeconds);
        var retryDelay = TimeSpan.FromSeconds(Math.Clamp(creationGraceSeconds / 6, 5, 30));

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            var hourStart = HourlyWindowPlanner.UtcHourStart(now);
            var deadline = hourStart + creationGrace;
            if (now >= deadline)
            {
                await DelayUntilAsync(hourStart.AddHours(1), stoppingToken);
                continue;
            }

            using var deadlineCancellation = new CancellationTokenSource(deadline - now, clock);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken,
                deadlineCancellation.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IHourlyMarketAutomationService>()
                    .RunProvisioningCycleAsync(attemptCancellation.Token);
                if (result.MarketsCreated > 0 || result.Failed > 0)
                    logger.LogInformation("Hourly provisioning: {Created} created, {Failed} failed",
                        result.MarketsCreated, result.Failed);
            }
            catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                     !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Hourly provisioning attempt reached the creation deadline for {Window}", hourStart);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Hourly provisioning iteration failed");
            }

            var afterAttempt = clock.GetUtcNow().ToUniversalTime();
            var currentHourStart = HourlyWindowPlanner.UtcHourStart(afterAttempt);
            if (currentHourStart > hourStart && afterAttempt < currentHourStart + creationGrace)
                continue;

            var nextAttempt = afterAttempt < deadline
                ? Min(afterAttempt + retryDelay, deadline)
                : currentHourStart.AddHours(1);
            await DelayUntilAsync(nextAttempt, stoppingToken);
        }
    }

    private async Task RunMaintenanceLoopAsync(CancellationToken stoppingToken)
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
        // Provider-bound steps get their own deadline: a stalled response body is not covered by HttpClient.Timeout
        // and must not hold the hourly-maintenance advisory lock or delay settlement indefinitely.
        var automationDeadline = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue("HourlyAutomation:MaintenanceCycleDeadlineSeconds", 120), 30, 900));
        var marketMakerDeadline = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue("MarketMaker:RefreshCycleDeadlineSeconds", 60), 10, 600));
        // Keep settlement latency independent from the launch-disabled market maker.
        var tickSeconds = Math.Min(safetySeconds, Math.Min(refreshSeconds, Math.Min(automationSeconds, lifecycleSeconds)));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(tickSeconds), clock);
        var runImmediately = true;
        while (!stoppingToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(stoppingToken)))
        {
            runImmediately = false;
            try
            {
                var now = clock.GetUtcNow();
                // Every step is isolated. A failure in one step is logged and the remaining steps still run;
                // only an unknown platform-safety state withholds settlement for this tick.
                PlatformSafetyStatus? safetyStatus = null;
                try
                {
                    await using var safetyScope = scopes.CreateAsyncScope();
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
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Platform safety reconciliation failed; settlement is withheld for this tick");
                }

                if (now >= nextAutomationAt)
                {
                    nextAutomationAt = now.AddSeconds(automationSeconds);
                    using var deadlineCancellation = new CancellationTokenSource(automationDeadline, clock);
                    using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                        stoppingToken, deadlineCancellation.Token);
                    try
                    {
                        await using var automationScope = scopes.CreateAsyncScope();
                        var automation = await automationScope.ServiceProvider.GetRequiredService<IHourlyMarketAutomationService>()
                            .RunMaintenanceCycleAsync(attemptCancellation.Token);
                        if (automation.MarketsCreated > 0 || automation.MarketsOpened > 0 || automation.MarketsClosed > 0 ||
                            automation.ResolutionsCreated > 0 || automation.JobsCompleted > 0 || automation.Retried > 0 || automation.Failed > 0)
                            logger.LogInformation("Hourly automation: {Created} created, {Opened} opened, {Closed} closed, {Resolved} resolving, {Completed} completed, {Retried} retried, {Failed} failed",
                                automation.MarketsCreated, automation.MarketsOpened, automation.MarketsClosed, automation.ResolutionsCreated,
                                automation.JobsCompleted, automation.Retried, automation.Failed);
                    }
                    catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                             !stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Hourly automation reached its {Seconds}s deadline and will retry", automationDeadline.TotalSeconds);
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
                    using var deadlineCancellation = new CancellationTokenSource(marketMakerDeadline, clock);
                    using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                        stoppingToken, deadlineCancellation.Token);
                    try
                    {
                        await using var marketMakerScope = scopes.CreateAsyncScope();
                        var marketMaker = await marketMakerScope.ServiceProvider.GetRequiredService<IMarketMakerService>()
                            .RefreshConfiguredMarketsAsync(maxMarkets, attemptCancellation.Token);
                        if (marketMaker.Refreshed > 0 || marketMaker.Halted > 0 || marketMaker.Failed > 0)
                            logger.LogInformation("Market-maker batch: {Refreshed} refreshed, {Halted} halted, {Skipped} skipped, {Failed} failed",
                                marketMaker.Refreshed, marketMaker.Halted, marketMaker.Skipped, marketMaker.Failed);
                        if (marketMaker.Halted > 0 || marketMaker.Failed > 0)
                            logger.LogCritical(marketMakerOptions.Enabled
                                ? "One or more market makers were stopped by their kill switch after an invariant or refresh error"
                                : "Market-maker orders were detected while the runtime was disabled; affected markets were safely suspended");
                    }
                    catch (OperationCanceledException) when (deadlineCancellation.IsCancellationRequested &&
                                                             !stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Market-maker batch reached its {Seconds}s deadline; quotes fail closed by heartbeat TTL",
                            marketMakerDeadline.TotalSeconds);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception) { logger.LogError(exception, "Market-maker batch failed"); }
                }

                if (safetyStatus is { IsStopped: false })
                {
                    try
                    {
                        await using var settlementScope = scopes.CreateAsyncScope();
                        var settlements = await settlementScope.ServiceProvider.GetRequiredService<IMarketSettlementService>().ProcessPendingAsync(10, stoppingToken);
                        if (settlements.Processed > 0 || settlements.Failed > 0)
                            logger.LogInformation("Settlement batch: {Processed} processed, {AlreadyTerminal} already terminal, {Failed} failed",
                                settlements.Processed, settlements.AlreadyTerminal, settlements.Failed);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception) { logger.LogError(exception, "Settlement batch failed"); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Worker iteration failed"); }
        }
    }

    private async Task DelayUntilAsync(DateTimeOffset target, CancellationToken cancellationToken)
    {
        var delay = target.ToUniversalTime() - clock.GetUtcNow().ToUniversalTime();
        if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, cancellationToken);
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;
}
