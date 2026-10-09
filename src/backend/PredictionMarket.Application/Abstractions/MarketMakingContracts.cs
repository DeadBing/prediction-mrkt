namespace PredictionMarket.Application.Abstractions;

public sealed record MarketMakingLimits(long CapitalAtoms, long GlobalRiskLimitAtoms, long EventRiskLimitAtoms,
    long DailyVolumeLimitAtoms, long MonthlyVolumeLimitAtoms, long MaxOrderSizeAtoms,
    long DailyStopLossAtoms, long MonthlyStopLossAtoms);
public sealed record MarketMakingLimitOverrides(long? CapitalAtoms = null, long? GlobalRiskLimitAtoms = null,
    long? EventRiskLimitAtoms = null, long? DailyVolumeLimitAtoms = null, long? MonthlyVolumeLimitAtoms = null,
    long? MaxOrderSizeAtoms = null, long? DailyStopLossAtoms = null, long? MonthlyStopLossAtoms = null);
public sealed record MarketMakingCategoryRequest(Guid CategoryId, bool Enabled, MarketMakingLimitOverrides Overrides);
public sealed record MarketMakingSettingsRequest(long ExpectedRevision, string Mode, MarketMakingLimits Limits,
    int QuoteLevels, long BaseQuoteSize, IReadOnlyList<MarketMakingCategoryRequest> Categories,
    bool ConfirmActivation, bool ConfirmRiskIncrease, string Reason);
public sealed record MarketMakingSettingsView(string Mode, long Revision, MarketMakingLimits Limits,
    int QuoteLevels, long BaseQuoteSize, string? StopReason, DateTimeOffset? DailyPausedUntil);
public sealed record MarketMakingMetrics(string Status, long AvailableCapitalAtoms, long CurrentRiskAtoms,
    long DailyVolumeAtoms, long MonthlyVolumeAtoms, long DailyPnlAtoms, long MonthlyPnlAtoms, int ActiveMmOrders,
    DateTimeOffset DailyPeriodStart, DateTimeOffset MonthlyPeriodStart);
public sealed record MarketMakingCategoryView(Guid CategoryId, string Slug, string Title, bool Enabled,
    MarketMakingLimitOverrides Overrides, MarketMakingLimits EffectiveLimits, long CurrentRiskAtoms,
    long DailyVolumeAtoms, long MonthlyVolumeAtoms, long DailyPnlAtoms, long MonthlyPnlAtoms, int ActiveMmOrders,
    string? StopReason, DateTimeOffset? DailyPausedUntil);
public sealed record MarketMakingSnapshot(MarketMakingSettingsView Settings, MarketMakingMetrics Metrics,
    IReadOnlyList<MarketMakingCategoryView> Categories, IReadOnlyList<string> ActivationBlockers,
    bool RuntimeEnabled, bool CanManage, DateTimeOffset UpdatedAt);

public interface IMarketMakingControlService
{
    Task<MarketMakingSnapshot> GetAsync(Guid actorId, CancellationToken cancellationToken = default);
    Task<MarketMakingSnapshot> SaveAsync(Guid actorId, MarketMakingSettingsRequest request,
        CancellationToken cancellationToken = default);
}
