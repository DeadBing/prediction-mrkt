using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Trading;

/// <summary>Binary LMSR in whole contracts; cash conversion and tick rounding happen only at execution.</summary>
public static class LmsrQuoteEngine
{
    public static double YesProbability(decimal b, int initialYesPriceBps, long yesContracts, long noContracts)
    {
        Validate(b, initialYesPriceBps);
        var initial = initialYesPriceBps / 10_000d;
        var logOdds = Math.Log(initial / (1 - initial)) + ((double)yesContracts - noContracts) / (double)b;
        return Logistic(logOdds);
    }

    public static double Cost(decimal b, int initialYesPriceBps, long yesContracts, long noContracts)
    {
        Validate(b, initialYesPriceBps);
        var initial = initialYesPriceBps / 10_000d;
        var y = (double)yesContracts / (double)b + Math.Log(initial);
        var n = (double)noContracts / (double)b + Math.Log(1 - initial);
        return (double)b * LogSumExp(y, n);
    }

    // Avoid subtracting two large cost-function values. Re-anchor at the selected outcome's
    // current log odds, keeping both tails stable even after long runs of one-sided trading.
    public static double TradeCost(decimal b, int initialYesPriceBps, long yesContracts, long noContracts,
        bool yes, long signedQuantity)
    {
        Validate(b, initialYesPriceBps);
        if (signedQuantity == 0) return 0;
        var initial = initialYesPriceBps / 10_000d;
        var odds = Math.Log(initial / (1 - initial)) + ((double)yesContracts - noContracts) / (double)b;
        if (!yes) odds = -odds;
        var delta = signedQuantity / (double)b;
        var result = (double)b * (SoftPlusDifference(odds, delta));
        if (!double.IsFinite(result)) throw new DomainException("automatic_lmsr_calculation_failed");
        return result;
    }

    public static int? NextContractPrice(decimal b, int initialYesPriceBps, long yesContracts, long noContracts,
        bool yes, OrderSide clientSide, int minimumPriceAtoms, int maximumPriceAtoms, int priceTickAtoms)
    {
        if (minimumPriceAtoms < 100 || maximumPriceAtoms > 9900 || minimumPriceAtoms >= maximumPriceAtoms ||
            priceTickAtoms <= 0 || priceTickAtoms > maximumPriceAtoms - minimumPriceAtoms)
            throw new DomainException("automatic_lmsr_parameters_invalid");
        var delta = clientSide == OrderSide.Buy ? 1L : -1L;
        var before = YesProbability(b, initialYesPriceBps, yesContracts, noContracts);
        var after = YesProbability(b, initialYesPriceBps, checked(yesContracts + (yes ? delta : 0)),
            checked(noContracts + (yes ? 0 : delta)));
        if (!yes) { before = 1 - before; after = 1 - after; }
        // A tick is not permission to trade indefinitely at a clamped boundary.
        if (Math.Min(before, after) * 10_000 < minimumPriceAtoms - 1e-9 ||
            Math.Max(before, after) * 10_000 > maximumPriceAtoms + 1e-9) return null;
        var integral = Math.Abs(TradeCost(b, initialYesPriceBps, yesContracts, noContracts, yes, delta)) * 10_000;
        var rounded = clientSide == OrderSide.Buy ? Math.Ceiling(integral / priceTickAtoms - 1e-10) :
            Math.Floor(integral / priceTickAtoms + 1e-10);
        var price = checked((int)rounded * priceTickAtoms);
        return price < minimumPriceAtoms || price > maximumPriceAtoms ? null : price;
    }

    public static decimal TheoreticalMaximumLoss(decimal b, int initialYesPriceBps = 5000)
    {
        Validate(b, initialYesPriceBps);
        return b * (decimal)-Math.Log(Math.Min(initialYesPriceBps, 10_000 - initialYesPriceBps) / 10_000d);
    }

    private static double Logistic(double value) => value >= 0 ? 1 / (1 + Math.Exp(-value)) :
        Math.Exp(value) / (1 + Math.Exp(value));
    private static double LogSumExp(double left, double right)
    {
        var maximum = Math.Max(left, right);
        return maximum + Math.Log(Math.Exp(left - maximum) + Math.Exp(right - maximum));
    }
    private static double SoftPlusDifference(double value, double delta)
    {
        // log(1+exp(x+d))-log(1+exp(x)); separate the dominant linear component.
        var shifted = value + delta;
        var linear = value >= 0 && shifted >= 0 ? delta : value <= 0 && shifted <= 0 ? 0 :
            shifted > 0 ? shifted : -value;
        return linear +
            Math.Log(1 + Math.Exp(-Math.Abs(shifted))) - Math.Log(1 + Math.Exp(-Math.Abs(value)));
    }
    private static void Validate(decimal b, int initial)
    {
        if (b <= 0 || b > 1_000_000_000 || initial < 100 || initial > 9900)
            throw new DomainException("automatic_lmsr_parameters_invalid");
    }
}
