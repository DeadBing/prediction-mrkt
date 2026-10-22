using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Infrastructure.Settlement;

// Infrastructure-only read optimization. The caller owns the transaction and safety gate.
internal interface ISettlementReconciliationBatch
{
    Task<IReadOnlyList<SettlementReconciliationResult>> ReconcileBatchAsync(
        IReadOnlyCollection<Guid> marketIds, CancellationToken cancellationToken = default);
}
