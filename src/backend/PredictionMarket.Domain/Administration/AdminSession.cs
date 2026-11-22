namespace PredictionMarket.Domain.Administration;

public sealed class AdminSession
{
    private AdminSession() { }
    public Guid Id { get; private set; }
    public Guid AdminId { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public static AdminSession Start(Guid adminId, DateTimeOffset now) =>
        new() { Id = Guid.NewGuid(), AdminId = adminId, ExpiresAt = now.AddHours(8) };

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}
