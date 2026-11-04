using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

public static class AutomaticLiquidityMetrics
{
    public static decimal P2pFillRate(long p2pGrossAtoms, long smartGrossAtoms)
    {
        if (p2pGrossAtoms < 0 || smartGrossAtoms < 0) throw new DomainException("automatic_liquidity_metrics_invalid");
        var total = checked(p2pGrossAtoms + smartGrossAtoms);
        return total == 0 ? 0 : p2pGrossAtoms / (decimal)total;
    }
}
