using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Abstractions;

public sealed record MarketPublicationResult(
    Guid MarketId,
    MarketStatus Status,
    bool AlreadyApplied,
    Guid SystemAccountId,
    long CompleteSets,
    long CollateralAtoms);

public interface IMarketProvisioningService
{
    Task<MarketPublicationResult> ScheduleAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task<MarketPublicationResult> OpenAsync(Guid marketId, CancellationToken cancellationToken = default);
}
