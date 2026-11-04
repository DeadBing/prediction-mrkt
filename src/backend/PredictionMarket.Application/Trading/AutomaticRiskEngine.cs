using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

public sealed record AutomaticRiskSnapshot(long ResultYesAtoms, long ResultNoAtoms)
{
    public long TradingRiskAtoms => Math.Max(0, checked(-Math.Min(ResultYesAtoms, ResultNoAtoms)));
    public long GuaranteedLossAtoms => Math.Max(0, checked(-Math.Max(ResultYesAtoms, ResultNoAtoms)));
}

/// <summary>Checks cash and obligations independently of the pricing algorithm and fee revenue.</summary>
public static class AutomaticRiskEngine
{
    public static AutomaticRiskSnapshot Calculate(long fundingAtoms, long cashAtoms, long yesInventory, long noInventory) =>
        new(checked(cashAtoms + yesInventory * 10_000 - fundingAtoms),
            checked(cashAtoms + noInventory * 10_000 - fundingAtoms));

    public static AutomaticRiskSnapshot Apply(AutomaticRiskSnapshot before, bool yes, OrderSide clientSide,
        int priceAtoms, long quantity, long mmFeeAtoms = 0)
    {
        if (quantity <= 0 || priceAtoms is < 100 or > 9900 || mmFeeAtoms < 0)
            throw new DomainException("automatic_risk_calculation_failed");
        var proceeds = checked(priceAtoms * quantity);
        var liability = checked(10_000 * quantity);
        var cashChange = checked((clientSide == OrderSide.Buy ? proceeds : -proceeds) - mmFeeAtoms);
        var tokenChange = clientSide == OrderSide.Buy ? -liability : liability;
        return new(checked(before.ResultYesAtoms + cashChange + (yes ? tokenChange : 0)),
            checked(before.ResultNoAtoms + cashChange + (yes ? 0 : tokenChange)));
    }

    public static bool Allows(AutomaticRiskSnapshot before, AutomaticRiskSnapshot after, long maximumRiskAtoms,
        bool guaranteedLossProtection) =>
        maximumRiskAtoms >= 0 && after.TradingRiskAtoms <= maximumRiskAtoms &&
        (!guaranteedLossProtection || after.GuaranteedLossAtoms <= before.GuaranteedLossAtoms);
}
