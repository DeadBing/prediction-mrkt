using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using WorkerHost = PredictionMarket.Worker.Worker;

namespace PredictionMarket.Api.Tests;

public sealed class QuoteHistoryRetentionWorkerLoopTests
{
    [Fact]
    public async Task Retention_loop_runs_in_its_own_scope_and_does_not_require_forex()
    {
        var state = new RetentionLoopState();
        await using var services = new ServiceCollection()
            .AddScoped<IQuoteCandleRetentionService>(_ => new RecordingRetentionService(state))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QuoteHistory:RetentionCycleSeconds"] = "3600",
            ["QuoteHistory:RetentionCycleDeadlineSeconds"] = "3600"
        }).Build();
        var worker = new WorkerHost(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            TimeProvider.System, NullLogger<WorkerHost>.Instance);
        using var stopping = new CancellationTokenSource();

        var loop = worker.RunQuoteHistoryRetentionLoopAsync(stopping.Token);
        await state.Ran.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref state.ServiceInstances));

        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
    }

    private sealed class RetentionLoopState
    {
        public readonly TaskCompletionSource Ran = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ServiceInstances;
    }

    private sealed class RecordingRetentionService : IQuoteCandleRetentionService
    {
        public RecordingRetentionService(RetentionLoopState state)
        {
            Interlocked.Increment(ref state.ServiceInstances);
            state.Ran.TrySetResult();
        }

        public Task<QuoteCandleRetentionResult> RunCycleAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new QuoteCandleRetentionResult(true, true, 1, 4, false));
    }
}
