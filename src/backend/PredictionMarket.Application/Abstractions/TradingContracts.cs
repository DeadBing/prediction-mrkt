using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Application.Abstractions;

public sealed record PlaceOrderCommand(
    Guid AccountId,
    Guid MarketId,
    Guid OutcomeId,
    OrderSide Side,
    OrderTimeInForce TimeInForce,
    OrderSource Source,
    int LimitPriceAtoms,
    long Quantity,
    Guid ClientOrderId,
    Guid? ExpectedFeeProfileId = null,
    long? ExpectedFeeProfileRevision = null);

public sealed record FillResult(Guid FillId, int PriceAtoms, long Quantity, long GrossAtoms, long FeeAtoms = 0,
    decimal AppliedFeeRate = 0, Guid? FeeProfileId = null, long FeeProfileRevision = 0,
    decimal MakerFeeRate = 0, decimal TakerFeeRate = 0);

public sealed record PlaceOrderResult(
    Guid OrderId,
    OrderStatus Status,
    long FilledQuantity,
    long RemainingQuantity,
    bool SelfTradePrevented,
    IReadOnlyList<FillResult> Fills);

public sealed record CancelOrderResult(Guid OrderId, OrderStatus Status, long ReleasedAtoms, long ReleasedQuantity);

public interface IOrderPreviewService
{
    Task<PlaceOrderResult> PreviewAsync(PlaceOrderCommand command, CancellationToken ct = default);
}

public interface IOrderCommandService
{
    Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default);
    Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default);
    Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default);
}

/// <param name="PriceChangeAtoms">
/// Last traded price minus the reference price at <see cref="MarketSummaryDto.PriceChangeSince"/>: the last trade at or
/// before that instant, or the initial probability when there was none. Null when the outcome has not traded since then.
/// </param>
public sealed record OutcomeBookDto(Guid OutcomeId, string Slug, string Title, int SortOrder, int InitialProbabilityBps,
    int? BestBidAtoms, int? BestAskAtoms, int? LastPriceAtoms, int? PriceChangeAtoms = null);
public sealed record RecentTradeDto(Guid Id, Guid OutcomeId, int PriceAtoms, long Quantity, DateTimeOffset CreatedAt);
public sealed record ResolutionPayoutDto(Guid OutcomeId, int PayoutAtoms);
public sealed record MarketResolutionDto(
    Guid Id,
    int RevisionNumber,
    ResolutionCorrectionKind? CorrectionKind,
    ResolutionMethod Method,
    ResolutionStatus Status,
    Guid? WinningOutcomeId,
    IReadOnlyList<ResolutionPayoutDto> Payouts,
    string EvidenceJson,
    string? SourceUrl,
    DateTimeOffset ProposedAt,
    DateTimeOffset? ConfirmedAt,
    MarketDisputeStatus? DisputeStatus,
    long CompensationAtoms,
    DateTimeOffset? CompensatedAt);
/// <summary>
/// One event with every market it owns. A client renders it as a grouped event only when
/// <see cref="Grouping"/> is not <see cref="MarketGrouping.None"/> and more than one market exists; otherwise the
/// markets are surfaced individually, which is what every automated single-question event does.
/// </summary>
public sealed record EventSummaryDto(
    Guid Id,
    Guid CategoryId,
    string Slug,
    string Title,
    string? Description,
    string? ImageUrl,
    DateTimeOffset? StartsAt,
    MarketGrouping Grouping,
    string? SeriesKey,
    IReadOnlyList<MarketSummaryDto> Markets);

/// <summary>
/// Structured facts behind one economic-release variant market. Clients localise their own copy from these
/// fields instead of parsing the authored title, and `previousValueRaw` is the frozen basis the market resolves on.
/// </summary>
public sealed record EconomicReleaseMarketDto(
    EconomicReleaseVariant Variant,
    EconomicReleaseCountry Country,
    string EventName,
    EconomicReleaseEventType EventType,
    DateTimeOffset PublishTime,
    string ForecastValueRaw,
    string PreviousValueRaw,
    string? ActualValueRaw,
    EconomicReleaseDirection? Result,
    decimal Epsilon);
/// <summary>
/// Structured facts behind one earthquake market. Clients localise their own copy from these fields instead of
/// parsing the authored title. <c>threshold</c> is the frozen magnitude or event count the market resolves on, and
/// <c>conditionMetAt</c> reports that a Yes answer is already determined — it is not a settlement.
/// </summary>
public sealed record NaturalEarthquakeMarketDto(
    NaturalEarthquakeMarketKind Kind,
    string CountryCode,
    string CountryNameEn,
    string CountryNameRu,
    /// <summary>The Russian «в …»/«на …» phrase, so a client never has to inflect a country name itself.</summary>
    string CountryLocativeRu,
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd,
    int Threshold,
    decimal MinimumMagnitude,
    int RawProbabilityBps,
    int BaseProbabilityBps,
    NaturalThresholdSource ThresholdSource,
    int HistoryMonths,
    string GeoVersion,
    DateTimeOffset? ConditionMetAt,
    decimal? ObservedMaximumMagnitude,
    int? ObservedCount,
    bool? Result);

/// <summary>
/// Structured facts behind one daily temperature market. <c>thresholdCelsius</c> is the rounded, frozen threshold and
/// <c>actualCelsius</c> is the unrounded settlement reading it was compared against.
/// </summary>
public sealed record NaturalWeatherMarketDto(
    NaturalWeatherMarketKind Kind,
    string CityCode,
    string CityNameEn,
    string CityNameRu,
    /// <summary>The Russian «в …» phrase, so a client never has to inflect a city name itself.</summary>
    string CityLocativeRu,
    string CountryCode,
    string CountryNameEn,
    string CountryNameRu,
    DateOnly TargetDate,
    string TimeZoneId,
    /// <summary>Inclusive start of the observed local day, expressed in UTC.</summary>
    DateTimeOffset LocalDayStart,
    /// <summary>Exclusive end of the observed local day, expressed in UTC.</summary>
    DateTimeOffset LocalDayEnd,
    int ThresholdCelsius,
    decimal ForecastCelsius,
    int RawProbabilityBps,
    int BaseProbabilityBps,
    NaturalProbabilitySource ProbabilitySource,
    /// <summary><c>None</c> unless the probability is a fallback. A stable code, localisable by a client.</summary>
    NaturalFallbackReason FallbackReason,
    /// <summary>Provider diagnostic behind the fallback. Never localised and never a contract value.</summary>
    string? FallbackDetail,
    int EnsembleMembers,
    string EnsembleModel,
    decimal? ActualCelsius,
    bool? Result);

// Marginal LMSR prices describe the curve; they are not executable orders or depth.
public sealed record SmartMmQuoteDto(Guid YesOutcomeId, Guid NoOutcomeId,
    int YesMarginalPriceAtoms, int NoMarginalPriceAtoms, DateTimeOffset UpdatedAt);

public sealed record MarketSummaryDto(
    Guid Id,
    Guid EventId,
    string Slug,
    string Title,
    string Rules,
    MarketTemplate Template,
    MarketStatus Status,
    DateTimeOffset OpensAt,
    DateTimeOffset ClosesAt,
    DateTimeOffset? TradingClosesAt,
    DateTimeOffset? ExpectedResolutionAt,
    string? SourceProvider,
    string? SourceSymbol,
    string? SourceInterval,
    decimal? StrikePrice,
    long BookVersion,
    IReadOnlyList<OutcomeBookDto> Outcomes,
    long VolumeAtoms,
    int TraderCount,
    long LiquidityAtoms,
    IReadOnlyList<RecentTradeDto> RecentTrades,
    MarketResolutionDto? Resolution,
    EconomicReleaseMarketDto? EconomicRelease = null,
    NaturalEarthquakeMarketDto? NaturalEarthquake = null,
    NaturalWeatherMarketDto? NaturalWeather = null,
    FootballMatchMarketDto? FootballMatch = null,
    TradingFeeProfileDto? TradingFees = null,
    string TradingMode = "ClassicMm",
    long MinimumOrderAtoms = 100,
    long MaximumOrderAtoms = 250_000,
    int PriceTickAtoms = 1,
    SmartMmQuoteDto? SmartMmQuote = null,
    // Gross atoms of fills executed in the 24 hours before the read, so a client never sums lifetime volume as a day.
    long Volume24hAtoms = 0,
    // Start of the price-change period: the later of OpensAt and 24 hours before the read; null before the market opens.
    DateTimeOffset? PriceChangeSince = null, DateTimeOffset? TradingEndedAt = null);

public interface IMarketQueryService
{
    Task<IReadOnlyList<MarketSummaryDto>> GetMarketsAsync(CancellationToken cancellationToken = default, Guid? whiteLabelId = null);
    Task<MarketSummaryDto?> GetMarketAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task<MarketSummaryDto?> GetMarketBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>The event and every non-draft market it owns, ordered so the grouped view is stable.</summary>
    Task<EventSummaryDto?> GetEventAsync(Guid eventId, CancellationToken cancellationToken = default);
}

public sealed record SettlementExecutionResult(Guid MarketId, MarketStatus Status, bool AlreadyTerminal, long PaidAtoms, int PositionsBurned);
public sealed record SettlementBatchResult(int Processed, int AlreadyTerminal, int Failed);
public sealed record SettlementReconciliationResult(Guid MarketId, bool IsValid, long OutstandingSets, long CollateralAtoms,
    long ExpectedCollateralAtoms, IReadOnlyList<string> Errors);

public interface IMarketSettlementService
{
    Task<SettlementExecutionResult> SettleAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task<SettlementBatchResult> ProcessPendingAsync(int maxMarkets, CancellationToken cancellationToken = default);
    Task<SettlementReconciliationResult> ReconcileAsync(Guid marketId, CancellationToken cancellationToken = default);
}

public sealed record MarketMakerRefreshResult(Guid MarketId, bool Refreshed, bool Halted, int QuotesPlaced, int QuotesCancelled, string? Error);
public sealed record MarketMakerBatchResult(int Refreshed, int Halted, int Skipped, int Failed);
public sealed record MarketMakerConfiguration(Guid SystemAccountId, bool Enabled, int SpreadAtoms = 200, int Levels = 3,
    int LevelSpacingAtoms = 100, long QuoteSize = 10, long MaxCashBudgetAtoms = 10_000_000, long MaxInventoryPerOutcome = 1_000,
    string? Reason = null);
public interface IMarketMakerService
{
    Task<MarketMakerRefreshResult> ConfigureMarketAsync(Guid marketId, MarketMakerConfiguration request, Guid actorId, CancellationToken cancellationToken = default);
    Task<MarketMakerRefreshResult?> SetKillSwitchAsync(Guid marketId, bool active, Guid actorId, string? reason = null, CancellationToken cancellationToken = default);
    Task<MarketMakerRefreshResult> RefreshMarketAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task<MarketMakerBatchResult> RefreshConfiguredMarketsAsync(int maxMarkets, CancellationToken cancellationToken = default);
}
