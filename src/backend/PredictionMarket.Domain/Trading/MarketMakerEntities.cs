using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public sealed class MarketMakerConfig
{
    private MarketMakerConfig() { }
    private MarketMakerConfig(Guid marketId, Guid systemAccountId, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); MarketId = marketId; SystemAccountId = systemAccountId; CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid SystemAccountId { get; private set; }
    public bool Enabled { get; private set; }
    public bool KillSwitch { get; private set; }
    public int SpreadAtoms { get; private set; } = 200;
    public int Levels { get; private set; } = 3;
    public int LevelSpacingAtoms { get; private set; } = 100;
    public long QuoteSize { get; private set; } = 10;
    public long MaxCashBudgetAtoms { get; private set; } = 10_000_000;
    public long MaxInventoryPerOutcome { get; private set; } = 1_000;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static MarketMakerConfig Create(Guid marketId, Guid systemAccountId, DateTimeOffset now) => new(marketId, systemAccountId, now);

    public void Update(bool enabled, int spreadAtoms, int levels, int spacingAtoms, long quoteSize,
        long maxCashBudgetAtoms, long maxInventoryPerOutcome, DateTimeOffset now)
    {
        if (spreadAtoms is < 2 or >= MarketConstants.PayoutAtoms) throw new DomainException("MM spread must be between 2 and 9,999 atoms.");
        if (levels is < 1 or > 10) throw new DomainException("MM levels must be between 1 and 10.");
        if (spacingAtoms is < 1 or >= MarketConstants.PayoutAtoms) throw new DomainException("MM level spacing is invalid.");
        if (quoteSize <= 0 || maxCashBudgetAtoms <= 0 || maxInventoryPerOutcome <= 0) throw new DomainException("MM quote size and risk budgets must be positive.");
        Enabled = enabled; SpreadAtoms = spreadAtoms; Levels = levels; LevelSpacingAtoms = spacingAtoms; QuoteSize = quoteSize;
        MaxCashBudgetAtoms = maxCashBudgetAtoms; MaxInventoryPerOutcome = maxInventoryPerOutcome; UpdatedAt = now;
    }

    public void SetKillSwitch(bool active, DateTimeOffset now) { KillSwitch = active; UpdatedAt = now; }

    public void BindRiskAccount(Guid accountId, DateTimeOffset now)
    {
        if (Enabled) throw new DomainException("Stop MM before binding its risk account.");
        SystemAccountId = accountId; UpdatedAt = now;
    }
}

public sealed class MarketMakerState
{
    private MarketMakerState() { }
    private MarketMakerState(Guid marketId, DateTimeOffset now) { Id = Guid.NewGuid(); MarketId = marketId; UpdatedAt = now; }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public DateTimeOffset? LastRefreshAt { get; private set; }
    public long LastRefreshVersion { get; private set; }
    public long LastBookVersion { get; private set; }
    public string? LastError { get; private set; }
    public int ConsecutiveErrors { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public static MarketMakerState Create(Guid marketId, DateTimeOffset now) => new(marketId, now);
    // Queue progress is independent from the successful heartbeat that authorizes existing quotes.
    public void RecordAttempt(DateTimeOffset now) => UpdatedAt = now;
    public long BeginRefresh(DateTimeOffset now) { LastRefreshVersion = checked(LastRefreshVersion + 1); UpdatedAt = now; return LastRefreshVersion; }
    public void RecordSuccess(long bookVersion, DateTimeOffset now)
    {
        RecordHeartbeat(bookVersion, now);
        LastError = null; ConsecutiveErrors = 0; UpdatedAt = now;
    }
    public void RecordHeartbeat(long bookVersion, DateTimeOffset now)
    {
        LastRefreshAt = now; LastBookVersion = bookVersion; UpdatedAt = now;
    }
    public void RecordError(string error, DateTimeOffset now)
    {
        LastError = error.Length <= 2_000 ? error : error[..2_000]; ConsecutiveErrors = checked(ConsecutiveErrors + 1); UpdatedAt = now;
    }
}
