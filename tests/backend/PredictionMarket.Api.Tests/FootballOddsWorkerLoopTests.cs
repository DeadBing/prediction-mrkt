using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using WorkerHost = PredictionMarket.Worker.Worker;

namespace PredictionMarket.Api.Tests;

public sealed class FootballOddsWorkerLoopTests
{
    [Fact]
    public async Task A_blocked_sync_does_not_delay_the_monitor_loop_or_share_its_scope()
    {
        var state = new FootballLoopState();
        await using var services = new ServiceCollection()
            .AddScoped<IFootballOddsAutomationService>(_ => new BlockingSyncFootballService(state))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FootballOdds:SyncCycleSeconds"] = "3600",
            ["FootballOdds:SyncCycleDeadlineSeconds"] = "3600",
            ["FootballOdds:MonitorCycleSeconds"] = "3600",
            ["FootballOdds:MonitorCycleDeadlineSeconds"] = "3600"
        }).Build();
        var worker = new WorkerHost(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            TimeProvider.System, NullLogger<WorkerHost>.Instance);
        using var stopping = new CancellationTokenSource();

        var syncLoop = worker.RunFootballOddsSyncLoopAsync(stopping.Token);
        await state.SyncStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var monitorLoop = worker.RunFootballOddsMonitorLoopAsync(stopping.Token);

        await state.MonitorRan.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, Volatile.Read(ref state.ServiceInstances));

        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => syncLoop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitorLoop);
    }

    private sealed class FootballLoopState
    {
        public readonly TaskCompletionSource SyncStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource MonitorRan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ServiceInstances;
    }

    private sealed class BlockingSyncFootballService : IFootballOddsAutomationService
    {
        private readonly FootballLoopState _state;

        public BlockingSyncFootballService(FootballLoopState state)
        {
            _state = state;
            Interlocked.Increment(ref state.ServiceInstances);
        }

        public async Task<FootballOddsSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default)
        {
            _state.SyncStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The blocked sync should only finish by cancellation.");
        }

        public Task<FootballOddsMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default)
        {
            _state.MonitorRan.TrySetResult();
            return Task.FromResult(new FootballOddsMonitorResult(true, true, 0, 0, 0, 0, 0, 0, null));
        }
    }
}
