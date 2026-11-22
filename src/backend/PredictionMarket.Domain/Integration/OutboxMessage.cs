using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Integration;

public sealed class OutboxMessage
{
    private OutboxMessage() { }
    private OutboxMessage(string type, string payloadJson, OutboxAudience audience, Guid? marketId, Guid? userId, DateTimeOffset now)
    { Id = Guid.NewGuid(); Type = type; PayloadJson = payloadJson; Audience = audience; MarketId = marketId; UserId = userId; OccurredAt = now; }
    public Guid Id { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = "{}";
    public long Sequence { get; private set; }
    public OutboxAudience Audience { get; private set; }
    public Guid? MarketId { get; private set; }
    public Guid? UserId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public Guid? DispatchLeaseId { get; private set; }
    public DateTimeOffset? NextDispatchAt { get; private set; }
    public static OutboxMessage CreateSystem(string type, string payloadJson, DateTimeOffset now) => new(type, payloadJson, OutboxAudience.System, null, null, now);
    public static OutboxMessage CreateMarket(string type, Guid marketId, string payloadJson, DateTimeOffset now) => new(type, payloadJson, OutboxAudience.PublicMarket, marketId, null, now);
    public static OutboxMessage CreateUser(string type, Guid userId, string payloadJson, DateTimeOffset now) => new(type, payloadJson, OutboxAudience.PrivateUser, null, userId, now);
    public void MarkProcessed(DateTimeOffset now) => ProcessedAt = now;
    public void MarkFailed(string error) { Attempts = checked(Attempts + 1); LastError = error.Length <= 2000 ? error : error[..2000]; }

    public void ClaimDispatch(Guid lease, DateTimeOffset expiresAt)
    {
        DispatchLeaseId = lease;
        NextDispatchAt = expiresAt;
    }

    public void ReleaseDispatch(DateTimeOffset? retryAt = null)
    {
        DispatchLeaseId = null;
        NextDispatchAt = retryAt;
    }
}
