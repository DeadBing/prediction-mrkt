using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

public sealed class TwelveDataMinuteCreditUsage
{
    private TwelveDataMinuteCreditUsage() { }

    private TwelveDataMinuteCreditUsage(DateTimeOffset minuteStart, int credits, DateTimeOffset now)
    {
        if (minuteStart.Offset != TimeSpan.Zero || minuteStart.Second != 0 || minuteStart.Millisecond != 0 ||
            credits <= 0)
            throw new DomainException("Twelve Data minute credit reservation is invalid.");
        MinuteStart = minuteStart;
        CreditsUsed = credits;
        UpdatedAt = now.ToUniversalTime();
    }

    public DateTimeOffset MinuteStart { get; private set; }
    public int CreditsUsed { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static TwelveDataMinuteCreditUsage Create(DateTimeOffset minuteStart, int credits, DateTimeOffset now) =>
        new(minuteStart, credits, now);

    public bool TryReserve(int credits, int limit, DateTimeOffset now)
    {
        if (credits <= 0 || limit <= 0) throw new DomainException("Twelve Data credit limits must be positive.");
        if (CreditsUsed > limit - credits) return false;
        CreditsUsed += credits;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}
