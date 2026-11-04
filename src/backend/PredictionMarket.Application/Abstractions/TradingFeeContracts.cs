namespace PredictionMarket.Application.Abstractions;

public sealed record TradingFeeProfileDto(Guid? ProfileId, long Revision, decimal TakerFeeRate, decimal MakerFeeRate,
    string FeeModel = "ProbabilityWeighted", decimal? TradingFeeRate = null);
public sealed record TradingFeeCategoryRequest(Guid CategoryId, decimal? TakerFeeRate, decimal? MakerFeeRate);
public sealed record TradingFeeSettingsRequest(long ExpectedRevision, decimal TakerFeeRate, decimal MakerFeeRate,
    IReadOnlyList<TradingFeeCategoryRequest> Categories);
public sealed record TradingFeeCategoryDto(Guid CategoryId, string Slug, string Title, decimal? TakerFeeRate,
    decimal? MakerFeeRate, decimal EffectiveTakerFeeRate, decimal EffectiveMakerFeeRate);
public sealed record TradingFeeSettingsDto(long Revision, decimal TakerFeeRate, decimal MakerFeeRate, bool CanEdit,
    DateTimeOffset ObservedAt, IReadOnlyList<TradingFeeCategoryDto> Categories);
public sealed record TradingFeeCategoryRevenueDto(Guid CategoryId, string Title, long RevenueAtoms,
    long TradingVolumeAtoms, decimal EffectiveFeeRate);
public sealed record TradingFeeRevenueDto(long TodayRevenueAtoms, long MonthRevenueAtoms, long TotalRevenueAtoms,
    long TotalTradingVolumeAtoms, decimal EffectiveFeeRate, DateTimeOffset ObservedAt, DateTimeOffset TodayStart,
    DateTimeOffset MonthStart, IReadOnlyList<TradingFeeCategoryRevenueDto> Categories);
public interface ITradingFeeService
{
    Task<TradingFeeSettingsDto> GetSettingsAsync(Guid actorId, CancellationToken cancellationToken = default);
    Task<TradingFeeSettingsDto> UpdateSettingsAsync(Guid actorId, TradingFeeSettingsRequest request, CancellationToken cancellationToken = default);
    Task<TradingFeeRevenueDto> GetRevenueAsync(CancellationToken cancellationToken = default);
    Task<TradingFeeProfileDto?> GetMarketProfileAsync(Guid marketId, CancellationToken cancellationToken = default);
}
