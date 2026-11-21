namespace PredictionMarket.Domain.Trading;

public sealed class AutomaticTradingProfile
{
    private AutomaticTradingProfile() { }
    public string ScopeKey { get; private set; } = "Global";
    public string Scope { get; private set; } = "Global";
    public Guid? ScopeId { get; private set; }
    public string OverridesJson { get; private set; } = "{}";
    public long OtherCostsAtoms { get; private set; }
    public void SetOtherCosts(long atoms)
    {
        if (Scope != "Market" || atoms is < 0 or > 9_000_000_000_000_000)
            throw new Common.DomainException("automatic_settings_invalid");
        OtherCostsAtoms = atoms;
    }
    public long Revision { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public static string Key(string scope, Guid? id) => id is null ? scope : $"{scope}:{id:D}";
    public static AutomaticTradingProfile Create(string scope, Guid? id) =>
        new() { Scope = scope, ScopeId = id, ScopeKey = Key(scope, id) };
    public void Update(string json, long revision, DateTimeOffset now)
    { OverridesJson = json; Revision = revision; UpdatedAt = now; }
}

public sealed class AutomaticTradingSettingsHistory
{
    private AutomaticTradingSettingsHistory() { }
    public Guid Id { get; private set; }
    public long Revision { get; private set; }
    public Guid ActorId { get; private set; }
    public string ScopeKey { get; private set; } = "";
    public string Reason { get; private set; } = "";
    public string BeforeJson { get; private set; } = "{}";
    public string AfterJson { get; private set; } = "{}";
    public DateTimeOffset CreatedAt { get; private set; }
    public static AutomaticTradingSettingsHistory Create(long revision, Guid actorId, string scopeKey,
        string reason, string before, string after, DateTimeOffset now) => new()
    { Id = Guid.NewGuid(), Revision = revision, ActorId = actorId, ScopeKey = scopeKey,
        Reason = reason, BeforeJson = before, AfterJson = after, CreatedAt = now };
}
