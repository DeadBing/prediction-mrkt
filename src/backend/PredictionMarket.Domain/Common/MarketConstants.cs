namespace PredictionMarket.Domain.Common;

public static class MarketConstants
{
    public const int AtomsPerVusd = 10_000;
    public const int PayoutAtoms = AtomsPerVusd;
    public const int MinContractPriceAtoms = 100;
    public const int MaxContractPriceAtoms = 9_900;
    public const long MaxUserOrderNotionalVusd = 25;
    public const long MaxUserOrderNotionalAtoms = MaxUserOrderNotionalVusd * AtomsPerVusd;
    public const int ProbabilityBasisPoints = 10_000;
    public const int MinOutcomes = 2;
    public const int MaxOutcomes = 10;

    public static bool SupportsParticipantMint(MarketTemplate template, int outcomeCount) =>
        outcomeCount == 2 && template is MarketTemplate.ManualBinary or MarketTemplate.PriceDirection
            or MarketTemplate.EconomicRelease or MarketTemplate.NaturalEarthquake or MarketTemplate.NaturalWeather
            or MarketTemplate.FootballMatch;

    public static long Notional(int priceAtoms, long quantity)
    {
        if (priceAtoms is < MinContractPriceAtoms or > MaxContractPriceAtoms)
        {
            throw new DomainException(
                $"Price must be between {MinContractPriceAtoms} and {MaxContractPriceAtoms} atoms (0.01-0.99 VUSD).");
        }

        if (quantity <= 0)
        {
            throw new DomainException("Quantity must be positive.");
        }

        return checked((long)priceAtoms * quantity);
    }

    public static long ValidateOrderNotional(int priceAtoms, long quantity, OrderSource source)
    {
        var notionalAtoms = Notional(priceAtoms, quantity);
        if (source != OrderSource.MarketMaker && notionalAtoms > MaxUserOrderNotionalAtoms)
        {
            throw new DomainException(
                $"User order notional cannot exceed {MaxUserOrderNotionalVusd} VUSD ({MaxUserOrderNotionalAtoms} atoms).");
        }

        return notionalAtoms;
    }

    public static long VusdToAtoms(long vusd)
    {
        if (vusd < 0) throw new DomainException("VUSD cannot be negative.");
        return checked(vusd * AtomsPerVusd);
    }

    public static decimal AtomsToVusd(long atoms) => atoms / (decimal)AtomsPerVusd;
}
