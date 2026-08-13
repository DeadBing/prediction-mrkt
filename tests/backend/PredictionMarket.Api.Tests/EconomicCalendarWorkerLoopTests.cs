using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using WorkerHost = PredictionMarket.Worker.Worker;

namespace PredictionMarket.Api.Tests;

public sealed class EconomicCalendarWorkerLoopTests
{
    [Fact]
    public async Task A_blocked_horizon_sync_does_not_delay_the_monitor_loop_or_share_its_scope()
    {
        var state = new CalendarLoopState();
        await using var services = new ServiceCollection()
            .AddScoped<IEconomicCalendarAutomationService>(_ => new BlockingSyncCalendarService(state))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:SyncCycleSeconds"] = "3600",
            ["EconomicCalendar:SyncCycleDeadlineSeconds"] = "3600",
            ["EconomicCalendar:MonitorCycleSeconds"] = "3600",
            ["EconomicCalendar:MonitorCycleDeadlineSeconds"] = "3600"
        }).Build();
        var worker = new WorkerHost(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            TimeProvider.System, NullLogger<WorkerHost>.Instance);
        using var stopping = new CancellationTokenSource();

        var syncLoop = worker.RunEconomicCalendarSyncLoopAsync(stopping.Token);
        await state.SyncStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var monitorLoop = worker.RunEconomicCalendarMonitorLoopAsync(stopping.Token);

        await state.MonitorRan.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, Volatile.Read(ref state.ServiceInstances));

        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => syncLoop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitorLoop);
    }

    private sealed class CalendarLoopState
    {
        public readonly TaskCompletionSource SyncStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource MonitorRan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ServiceInstances;
    }

    private sealed class BlockingSyncCalendarService : IEconomicCalendarAutomationService
    {
        private readonly CalendarLoopState _state;

        public BlockingSyncCalendarService(CalendarLoopState state)
        {
            _state = state;
            Interlocked.Increment(ref state.ServiceInstances);
        }

        public async Task<EconomicCalendarSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default)
        {
            _state.SyncStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The blocked sync should only finish by cancellation.");
        }

        public Task<EconomicCalendarMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default)
        {
            _state.MonitorRan.TrySetResult();
            return Task.FromResult(new EconomicCalendarMonitorResult(true, true, 0, 0, 0, 0, 0, 0));
        }
    }
}
