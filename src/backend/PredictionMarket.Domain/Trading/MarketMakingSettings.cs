using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public sealed class SystemTradingSettings
{
    public const int SingletonId = 1;
    public const string ExchangeOnly = "EXCHANGE_ONLY";
    public const string ExchangeWithMm = "EXCHANGE_WITH_MM";
    private SystemTradingSettings() { }
    public int Id { get; private set; } = SingletonId;
    public string Mode { get; private set; } = ExchangeOnly;
    public long Revision { get; private set; }
    public Guid? RiskProfileId { get; private set; }
    public int QuoteLevels { get; private set; } = 3;
    public long BaseQuoteSize { get; private set; } = 4;
    public string? StopReason { get; private set; }
    public DateTimeOffset? DailyPausedUntil { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public static SystemTradingSettings Create(DateTimeOffset now) => new() { UpdatedAt = now };
    public void Update(string mode, Guid riskProfileId, int quoteLevels, long baseQuoteSize, DateTimeOffset now)
    {
        if (mode is not (ExchangeOnly or ExchangeWithMm) || quoteLevels is < 1 or > 10 || baseQuoteSize is < 1 or > 1_000_000)
            throw new DomainException("mm_settings_invalid");
        Mode = mode; RiskProfileId = riskProfileId; QuoteLevels = quoteLevels; BaseQuoteSize = baseQuoteSize;
        if (mode == ExchangeWithMm) { StopReason = null; DailyPausedUntil = null; }
        Revision = checked(Revision + 1); UpdatedAt = now;
    }
    public void Stop(string reason, DateTimeOffset now, DateTimeOffset? dailyPausedUntil = null)
    {
        Mode = ExchangeOnly; StopReason = reason; DailyPausedUntil = dailyPausedUntil;
        Revision = checked(Revision + 1); UpdatedAt = now;
    }
    public void Touch(DateTimeOffset now) { Revision = checked(Revision + 1); UpdatedAt = now; }
}

public sealed class RiskProfile
{
    private RiskProfile() { }
    public Guid Id { get; private set; }
    public Guid? CategoryId { get; private set; }
    public long Version { get; private set; }
    public long? CapitalAtoms { get; private set; }
    public long? GlobalRiskLimitAtoms { get; private set; }
    public long? EventRiskLimitAtoms { get; private set; }
    public long? DailyVolumeLimitAtoms { get; private set; }
    public long? MonthlyVolumeLimitAtoms { get; private set; }
    public long? MaxOrderSizeAtoms { get; private set; }
    public long? DailyStopLossAtoms { get; private set; }
    public long? MonthlyStopLossAtoms { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public static RiskProfile Create(Guid? categoryId, long version, Guid actorId, DateTimeOffset now,
        long? capitalAtoms, long? globalRiskLimitAtoms, long? eventRiskLimitAtoms, long? dailyVolumeLimitAtoms,
        long? monthlyVolumeLimitAtoms, long? maxOrderSizeAtoms, long? dailyStopLossAtoms, long? monthlyStopLossAtoms)
    {
        var amounts = new[] { capitalAtoms, globalRiskLimitAtoms, eventRiskLimitAtoms, dailyVolumeLimitAtoms,
            monthlyVolumeLimitAtoms, maxOrderSizeAtoms, dailyStopLossAtoms, monthlyStopLossAtoms };
        if (version < 1 || actorId == Guid.Empty || amounts.Any(x => x is < 0 or > 9_000_000_000_000_000) ||
            (categoryId is null && amounts.Any(x => x is null))) throw new DomainException("mm_settings_invalid");
        return new() { Id = Guid.NewGuid(), CategoryId = categoryId, Version = version, CreatedBy = actorId,
            CreatedAt = now, CapitalAtoms = capitalAtoms, GlobalRiskLimitAtoms = globalRiskLimitAtoms,
            EventRiskLimitAtoms = eventRiskLimitAtoms, DailyVolumeLimitAtoms = dailyVolumeLimitAtoms,
            MonthlyVolumeLimitAtoms = monthlyVolumeLimitAtoms, MaxOrderSizeAtoms = maxOrderSizeAtoms,
            DailyStopLossAtoms = dailyStopLossAtoms, MonthlyStopLossAtoms = monthlyStopLossAtoms };
    }
}

public sealed class MarketMakingCategorySettings
{
    private MarketMakingCategorySettings() { }
    public Guid CategoryId { get; private set; }
    public bool Enabled { get; private set; }
    public Guid RiskProfileId { get; private set; }
    public string? StopReason { get; private set; }
    public DateTimeOffset? DailyPausedUntil { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public static MarketMakingCategorySettings Create(Guid categoryId, bool enabled, Guid profileId, DateTimeOffset now) =>
        new() { CategoryId = categoryId, Enabled = enabled, RiskProfileId = profileId, UpdatedAt = now };
    public void Update(bool enabled, Guid profileId, DateTimeOffset now)
    {
        Enabled = enabled; RiskProfileId = profileId;
        if (enabled) { StopReason = null; DailyPausedUntil = null; }
        UpdatedAt = now;
    }
    public void Stop(string reason, DateTimeOffset now, DateTimeOffset? dailyPausedUntil = null)
    { Enabled = false; StopReason = reason; DailyPausedUntil = dailyPausedUntil; UpdatedAt = now; }
}

public sealed class MarketMakingSettingsHistory
{
    private MarketMakingSettingsHistory() { }
    public Guid Id { get; private set; }
    public long Revision { get; private set; }
    public Guid ActorId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public string BeforeJson { get; private set; } = string.Empty;
    public string AfterJson { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public static MarketMakingSettingsHistory Create(long revision, Guid actorId, string reason,
        string beforeJson, string afterJson, DateTimeOffset now) => new()
        { Id = Guid.NewGuid(), Revision = revision, ActorId = actorId, Reason = reason,
            BeforeJson = beforeJson, AfterJson = afterJson, CreatedAt = now };
}
