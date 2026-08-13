using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

public sealed class TwelveDataDailyCreditUsage
{
    private TwelveDataDailyCreditUsage() { }

    private TwelveDataDailyCreditUsage(DateOnly utcDay, int credits, DateTimeOffset now)
    {
        if (credits <= 0) throw new DomainException("Twelve Data credit reservation must be positive.");
        UtcDay = utcDay;
        CreditsUsed = credits;
        UpdatedAt = now.ToUniversalTime();
    }

    public DateOnly UtcDay { get; private set; }
    public int CreditsUsed { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static TwelveDataDailyCreditUsage Create(DateOnly utcDay, int credits, DateTimeOffset now) =>
        new(utcDay, credits, now);

    public bool TryReserve(int credits, int limit, DateTimeOffset now)
    {
        if (credits <= 0 || limit <= 0) throw new DomainException("Twelve Data credit limits must be positive.");
        if (CreditsUsed > limit - credits) return false;
        CreditsUsed += credits;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}
