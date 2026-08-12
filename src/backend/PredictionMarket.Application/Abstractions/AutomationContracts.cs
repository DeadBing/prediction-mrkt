using PredictionMarket.Application.Automation;

namespace PredictionMarket.Application.Abstractions;

public interface IReferencePriceProvider
{
    string Name { get; }
    Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default);
    Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
        DateTimeOffset windowEnd, CancellationToken cancellationToken = default);
}

public sealed record HourlyAutomationCycleResult(
    bool Enabled,
    bool LockAcquired,
    int MarketsCreated,
    int MarketsOpened,
    int MarketsClosed,
    int ResolutionsCreated,
    int JobsCompleted,
    int Retried,
    int Failed);

public interface IHourlyMarketAutomationService
{
    Task<HourlyAutomationCycleResult> RunProvisioningCycleAsync(CancellationToken cancellationToken = default);
    Task<HourlyAutomationCycleResult> RunMaintenanceCycleAsync(CancellationToken cancellationToken = default);
}

public sealed record MarketLifecycleCycleResult(
    int Scanned,
    int MarketsOpened,
    int MarketsClosed,
    int OrdersCancelled,
    int Failed);

public interface IMarketLifecycleAutomationService
{
    Task<MarketLifecycleCycleResult> RunCycleAsync(int maxMarkets, CancellationToken cancellationToken = default);
}
