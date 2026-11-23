using System.Text.Json;

namespace PredictionMarket.Application.Abstractions;

// All money values are integer atoms. Rates are fractions; quantities and b are contracts.
public sealed record AutomaticTradingOptions
{
    public string TradingMode { get; init; } = "ClassicMm";
    public bool AutomaticEnabled { get; init; }
    public bool P2pEnabled { get; init; } = true;
    public bool FeeEnabled { get; init; } = true;
    public decimal TradingFeeRate { get; init; } = 0.02m;
    public long MinimumOrderAtoms { get; init; } = 100;
    public long MaximumOrderAtoms { get; init; } = 10_000_000;
    public int PriceTickAtoms { get; init; } = 100;
    public decimal LmsrB { get; init; } = 200;
    public int InitialYesPriceAtoms { get; init; } = 5_000;
    public int MinimumPriceAtoms { get; init; } = 100;
    public int MaximumPriceAtoms { get; init; } = 9_900;
    public long MaxMmFillPerOrderAtoms { get; init; } = 1_000_000;
    public long MaxMmExposurePerUserAtoms { get; init; } = 10_000_000;
    public int UserExposureWindowSeconds { get; init; } = 86_400;
    public long CapitalAtoms { get; init; }
    public long GlobalRiskLimitAtoms { get; init; }
    public long CategoryRiskLimitAtoms { get; init; }
    public long EventRiskLimitAtoms { get; init; } = 5_000_000;
    public long DailyVolumeLimitAtoms { get; init; }
    public long MonthlyVolumeLimitAtoms { get; init; }
    public long DailyStopLossAtoms { get; init; }
    public long MonthlyStopLossAtoms { get; init; }
    public bool AutoMmActivation { get; init; } = true;
    public bool AutoMmDeactivation { get; init; } = true;
    public bool RiskReductionPriority { get; init; } = true;
    public bool PartialFill { get; init; } = true;
    public bool KeepUnfilledOrders { get; init; } = true;
    public bool GuaranteedLossProtection { get; init; } = true;
    public bool AutoSwitching { get; init; } = true;
    public decimal P2pStandbyThreshold { get; init; } = 0.90m;
    public decimal P2pReactivationThreshold { get; init; } = 0.60m;
    public int EvaluationWindowSeconds { get; init; } = 900;
    public int MinimumOrdersForEvaluation { get; init; } = 20;
    public long MinimumP2pDepth { get; init; } = 20;
    public int MaximumSpreadAtoms { get; init; } = 500;
    public bool AutomaticReentry { get; init; } = true;
}

public sealed record AutomaticTradingProfileView(string Scope, Guid? ScopeId, long Revision,
    IReadOnlyDictionary<string, JsonElement> Overrides, AutomaticTradingOptions Effective);
public sealed record AutomaticTradingCategoryView(Guid Id, string Slug, string Title,
    IReadOnlyDictionary<string, JsonElement>? InheritedOverrides = null);
public sealed record AutomaticTradingMarketView(Guid MarketId, Guid EventId, Guid CategoryId, string Title,
    string LifecycleStatus, string Status, string TradingMode, string MmStatus, AutomaticTradingOptions Effective,
    long CurrentRiskAtoms, long ReservedCapitalAtoms, long AvailableCapitalAtoms,
    long DailyVolumeAtoms, long MonthlyVolumeAtoms, long MmVolumeAtoms, long P2pVolumeAtoms,
    decimal P2pFillRate, long FeesEarnedAtoms, long RealizedPnlAtoms, long WorstCaseCompanyPnlAtoms,
    int YesPriceAtoms, int NoPriceAtoms, long YesContracts, long NoContracts,
    long ResultYesAtoms, long ResultNoAtoms, IReadOnlyList<string> Blockers,
    long FundedCapitalAtoms = 0, bool HasOpenMmPositions = false, long OtherCostsAtoms = 0, long NetCompanyPnlAtoms = 0);
public sealed record AutomaticTradingSnapshot(long Revision, bool RuntimeEnabled, bool CanManage,
    AutomaticTradingOptions Defaults, IReadOnlyList<AutomaticTradingProfileView> Profiles,
    IReadOnlyList<AutomaticTradingCategoryView> Categories, IReadOnlyList<AutomaticTradingMarketView> Markets,
    DateTimeOffset UpdatedAt, MarketMakingLimits? CentralCeilings = null, IReadOnlyList<AutomaticLossStopView>? LossStops = null);
public sealed record AutomaticLossStopView(Guid StopId, string Scope, Guid? ScopeId, string Reason, DateTimeOffset TriggeredAt);
public sealed record AutomaticLossStopResetRequest(string Scope, Guid? ScopeId, Guid StopId, string Reason);
public sealed record AutomaticTradingSettingsRequest(long ExpectedRevision, string Scope, Guid? ScopeId,
    IReadOnlyDictionary<string, JsonElement> Overrides, bool ConfirmActivation, string Reason, long? OtherCostsAtoms = null);
public sealed record AutomaticTradingFundingRequest(long ExpectedRevision, Guid OperationId,
    long CapitalAtoms, long MaxLossAtoms, long CompleteSets, string Reason);
public sealed record AutomaticTradingHistoryView(Guid Id, Guid MarketId, Guid OrderId, Guid AccountId,
    Guid? FillId, string LiquiditySource, Guid OutcomeId, string Side, long Quantity, int PriceAtoms,
    long GrossAtoms, long FeeAtoms, int? YesPriceBeforeAtoms, int? YesPriceAfterAtoms,
    long? RiskBeforeAtoms, long? RiskAfterAtoms, string? Reason, string? MmStatus, DateTimeOffset CreatedAt,
    string OutcomeLabel = "", Guid? UserId = null);
public sealed record AutomaticTradingHistoryPage(IReadOnlyList<AutomaticTradingHistoryView> Items, int Total,
    int Offset, int Limit);
public interface IAutomaticTradingControlService
{
    Task<AutomaticTradingSnapshot> GetAsync(Guid actorId, CancellationToken cancellationToken = default);
    Task<AutomaticTradingSnapshot> SaveAsync(Guid actorId, AutomaticTradingSettingsRequest request,
        CancellationToken cancellationToken = default);
    Task<AutomaticTradingSnapshot> ResetLossStopAsync(Guid actorId, AutomaticLossStopResetRequest request,
        CancellationToken cancellationToken = default);
    Task<AutomaticTradingSnapshot> FundAsync(Guid actorId, Guid marketId, AutomaticTradingFundingRequest request,
        CancellationToken cancellationToken = default);
    Task<AutomaticTradingHistoryPage> HistoryAsync(Guid actorId, Guid? marketId, string? source, int offset,
        int limit, CancellationToken cancellationToken = default);
}
