namespace PredictionMarket.Application.Abstractions;

public sealed record MarketMakerValuationView(Guid Id, Guid MarketId, string Model, string BindingHash,
    string InputHash, string EvidenceJson, MarketMakerFairValue FairValue, DateTimeOffset CreatedAt);
public sealed record MarketMakerValuationPreview(bool Available, string? Error, MarketMakerValuationView? Valuation);
public interface IMarketMakerValuationService
{
    Task<MarketMakerValuationPreview> PreviewAsync(Guid marketId, CancellationToken cancellationToken = default);
    Task RefreshApprovedAsync(Guid marketId, CancellationToken cancellationToken = default);
}
