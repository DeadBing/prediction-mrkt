using PredictionMarket.Application.Automation;

namespace PredictionMarket.Application.Abstractions;

public interface IEconomicCalendarProvider
{
    string Name { get; }

    /// <summary>
    /// Reads one provider calendar day. Used for schedule discovery, where a single confirmation is enough
    /// because nothing about a payout depends on it.
    /// </summary>
    Task<EconomicCalendarFetchResult> FetchDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one provider calendar day twice and returns entries only when both confirmations agree on identity,
    /// publish time, actual and previous. Used before any resolution.
    /// </summary>
    Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default);
}

public sealed record EconomicCalendarSyncResult(
    bool Enabled,
    bool LockAcquired,
    bool SyncRan,
    int DaysFetched,
    int ReleasesDiscovered,
    int ReleasesUpdated,
    int MarketGroupsCreated,
    int Skipped,
    int Failed);

public sealed record EconomicCalendarMonitorResult(
    bool Enabled,
    bool LockAcquired,
    int MarketsClosed,
    int ActualsObserved,
    int ReleasesResolved,
    int ReleasesStalled,
    int Retried,
    int Failed);

public interface IEconomicCalendarAutomationService
{
    Task<EconomicCalendarSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default);
    Task<EconomicCalendarMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default);
}
