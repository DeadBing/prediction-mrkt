using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

/// <summary>Immutable model evidence. A renewal never updates a prior source timestamp or approval.</summary>
public sealed class MarketMakerValuation
{
    private MarketMakerValuation() { }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid? ApprovedProposalId { get; private set; }
    public string Model { get; private set; } = "";
    public string BindingHash { get; private set; } = "";
    public string InputHash { get; private set; } = "";
    public string EvidenceJson { get; private set; } = "";
    public string FairValueJson { get; private set; } = "";
    public DateTimeOffset ObservedAt { get; private set; }
    public DateTimeOffset ValidUntil { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static MarketMakerValuation Create(Guid marketId, Guid? approvedProposalId, string model,
        string bindingHash, string inputHash, string evidenceJson, string fairValueJson,
        DateTimeOffset observedAt, DateTimeOffset validUntil, DateTimeOffset now)
    {
        if (marketId == Guid.Empty || string.IsNullOrWhiteSpace(model) || model.Length > 80 || bindingHash.Length != 64 ||
            inputHash.Length != 64 || evidenceJson.Length is 0 or > 262144 || fairValueJson.Length is 0 or > 4000 ||
            observedAt > now || validUntil <= now || validUntil <= observedAt || validUntil - observedAt > TimeSpan.FromMinutes(15))
            throw new DomainException("mm_model_invalid_evidence");
        return new() { Id = Guid.NewGuid(), MarketId = marketId, ApprovedProposalId = approvedProposalId,
            Model = model, BindingHash = bindingHash, InputHash = inputHash, EvidenceJson = evidenceJson,
            FairValueJson = fairValueJson, ObservedAt = observedAt, ValidUntil = validUntil, CreatedAt = now };
    }
}
