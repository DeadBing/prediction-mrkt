using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Safety;

public sealed class PlatformSafetyState
{
    public static readonly Guid SingletonId = Guid.Parse("3f33f3e2-7ac8-48cb-a31b-4642b43307d9");

    private PlatformSafetyState() { }

    private PlatformSafetyState(DateTimeOffset now)
    {
        Id = SingletonId;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public bool IsStopped { get; private set; }
    public string? StopReason { get; private set; }
    public Guid? TriggerMarketId { get; private set; }
    public DateTimeOffset? StoppedAt { get; private set; }
    public Guid? RecoveredByUserId { get; private set; }
    public string? RecoveryReason { get; private set; }
    public DateTimeOffset? RecoveredAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static PlatformSafetyState CreateOperational(DateTimeOffset now) => new(now);

    public bool StopForReconciliationDrift(Guid marketId, IEnumerable<string> errors, DateTimeOffset now)
    {
        var reason = $"Reconciliation drift in market {marketId}: {string.Join("; ", errors)}";
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A platform safe-stop requires a reason.");
        if (IsStopped) return false;

        IsStopped = true;
        StopReason = reason.Length <= 2_000 ? reason : reason[..2_000];
        TriggerMarketId = marketId;
        StoppedAt = now;
        RecoveredByUserId = null;
        RecoveryReason = null;
        RecoveredAt = null;
        UpdatedAt = now;
        return true;
    }

    public void Recover(Guid actorUserId, string reason, DateTimeOffset now)
    {
        reason = reason.Trim();
        if (!IsStopped) throw new DomainException("The platform safe-stop is not active.");
        if (reason.Length is < 5 or > 500 || reason.Count(char.IsLetterOrDigit) < 3)
            throw new DomainException("A meaningful recovery reason between 5 and 500 characters is required.");

        IsStopped = false;
        RecoveredByUserId = actorUserId;
        RecoveryReason = reason;
        RecoveredAt = now;
        UpdatedAt = now;
    }
}
