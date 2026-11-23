namespace PredictionMarket.Domain.Trading;

// One durable breaker per policy scope, independent of the lifecycle of the market that incurred the loss.
public sealed class AutomaticLossStop
{
    private AutomaticLossStop() { }
    public Guid StopId { get; private set; }
    public string ScopeKey { get; private set; } = "";
    public string Reason { get; private set; } = "";
    public DateTimeOffset TriggeredAt { get; private set; }
    public static AutomaticLossStop Create(string scopeKey, string reason, DateTimeOffset now)
        => new() { StopId = Guid.NewGuid(), ScopeKey = scopeKey, Reason = reason, TriggeredAt = now };
}
