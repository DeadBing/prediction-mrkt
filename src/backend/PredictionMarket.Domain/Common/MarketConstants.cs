namespace PredictionMarket.Domain.Common;

public static class MarketConstants
{
    public const int AtomsPerCredit = 100;
    public const int PayoutAtoms = 100 * AtomsPerCredit;
    public const int ProbabilityBasisPoints = 10_000;
    public const int MinOutcomes = 2;
    public const int MaxOutcomes = 10;

    public static long Notional(int priceAtoms, long quantity)
    {
        if (priceAtoms is <= 0 or >= PayoutAtoms)
        {
            throw new DomainException($"Price must be between 1 and {PayoutAtoms - 1} atoms.");
        }

        if (quantity <= 0)
        {
            throw new DomainException("Quantity must be positive.");
        }

        return checked((long)priceAtoms * quantity);
    }

    public static long CreditsToAtoms(long credits)
    {
        if (credits < 0) throw new DomainException("Credits cannot be negative.");
        return checked(credits * AtomsPerCredit);
    }
}
