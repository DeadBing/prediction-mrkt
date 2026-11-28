using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

public sealed record AutomaticResolvedPolicy(AutomaticTradingOptions Options, AutomaticTradingOptions GlobalOptions,
    AutomaticTradingOptions CategoryOptions, Guid CategoryId, long Revision, bool IsConfigured)
{
    public bool IncludesClassicQuotes => Options.TradingMode == "ClassicMm";
    public bool IncludesParticipantOrders => IncludesClassicQuotes || Options.P2pEnabled;
    internal bool CategoryDailyStopConfigured { get; init; }
    internal bool CategoryMonthlyStopConfigured { get; init; }
    internal bool MarketDailyStopConfigured { get; init; }
    internal bool MarketMonthlyStopConfigured { get; init; }
}
public sealed record AutomaticPolicyBaseline(AutomaticTradingOptions Defaults, MarketMakingLimits? CentralLimits,
    IReadOnlyDictionary<Guid, MarketMakingLimitOverrides> CategoryOverrides);

public static class AutomaticMarketPolicy
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private static readonly HashSet<string> Fields = JsonSerializer.SerializeToElement(new AutomaticTradingOptions(), Json)
        .EnumerateObject().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);

    public static async Task<AutomaticResolvedPolicy> LoadAsync(PredictionMarketDbContext db, Guid marketId, CancellationToken ct) =>
        await LoadAsync(db, await db.Markets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == marketId, ct)
            ?? throw new DomainException("Market was not found."), ct);

    public static async Task<AutomaticResolvedPolicy> LoadAsync(PredictionMarketDbContext db, Market market, CancellationToken ct)
    {
        var categoryId = await db.Events.Where(x => x.Id == market.EventId).Select(x => (Guid?)x.CategoryId).SingleOrDefaultAsync(ct) ?? Guid.Empty;
        var profiles = await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(ct);
        var policy = Resolve(await ReadBaselineAsync(db, ct), profiles, categoryId, market.Id);
        return policy.Options.TradingMode == "Automatic"
            ? ForOutcomeCount(policy, await db.Outcomes.CountAsync(x => x.MarketId == market.Id, ct)) : policy;
    }

    internal static AutomaticResolvedPolicy ForOutcomeCount(AutomaticResolvedPolicy policy, int outcomeCount) =>
        policy.Options.TradingMode == "Automatic" && outcomeCount != 2
            ? policy with { Options = policy.Options with { TradingMode = "P2POnly" } } : policy;

    // Bind capital to the immutable funding operation. The same super administrator may approve
    // either channel, and a later mode change does not move a historical loss between envelopes.
    internal static IQueryable<MarketMakerCapital> ClassicApprovedCapital(PredictionMarketDbContext db)
    {
        if (db.Database.IsNpgsql())
            return db.MarketMakerCapitals.FromSqlRaw("""
                SELECT c.* FROM market_maker_capital c
                WHERE NOT EXISTS (SELECT 1 FROM outbox_messages a WHERE a."Type" = 'admin.automatic-trading-funded'
                    AND a."PayloadJson"->>'OperationId' = c."ApprovedProposalId"::text)
                """);
        var smartIds = db.OutboxMessages.AsNoTracking().Where(a => a.Type == "admin.automatic-trading-funded")
            .Select(a => a.PayloadJson).AsEnumerable().Select(json =>
            {
                using var payload = JsonDocument.Parse(json);
                return payload.RootElement.GetProperty("OperationId").GetGuid();
            }).ToHashSet();
        return db.MarketMakerCapitals.Where(c => !smartIds.Contains(c.ApprovedProposalId));
    }

    internal static async Task<HashSet<Guid>> ClassicMarketsAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var markets = await (from c in ClassicApprovedCapital(db) join m in db.Markets on c.MarketId equals m.Id
            join e in db.Events on m.EventId equals e.Id
            where c.ReturnedAt == null && m.Status == MarketStatus.Open && m.OpensAt <= now && m.ClosesAt > now &&
                (m.TradingClosesAt == null || m.TradingClosesAt > now) && m.TradingEndedAt == null
            select new { m.Id, e.CategoryId }).ToArrayAsync(ct);
        var profiles = await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(ct);
        var baseline = await ReadBaselineAsync(db, ct);
        return markets.Where(m => Resolve(baseline, profiles, m.CategoryId, m.Id).Options.TradingMode == "ClassicMm")
            .Select(m => m.Id).ToHashSet();
    }

    public static async Task<AutomaticPolicyBaseline> ReadBaselineAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        var setting = await db.SystemTradingSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
        var profile = setting?.RiskProfileId is Guid id ? await db.RiskProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        var limits = MarketMakingControlReadModel.Limits(profile);
        var categories = await (from category in db.MarketMakingCategorySettings.AsNoTracking()
            join risk in db.RiskProfiles.AsNoTracking() on category.RiskProfileId equals risk.Id
            select new { category.CategoryId, Profile = risk }).ToArrayAsync(ct);
        var defaults = new AutomaticTradingOptions { CapitalAtoms = limits.CapitalAtoms, GlobalRiskLimitAtoms = limits.GlobalRiskLimitAtoms,
            CategoryRiskLimitAtoms = limits.GlobalRiskLimitAtoms, DailyVolumeLimitAtoms = limits.DailyVolumeLimitAtoms,
            MonthlyVolumeLimitAtoms = limits.MonthlyVolumeLimitAtoms, DailyStopLossAtoms = limits.DailyStopLossAtoms,
            MonthlyStopLossAtoms = limits.MonthlyStopLossAtoms };
        return new(defaults, profile is null ? null : limits,
            categories.ToDictionary(x => x.CategoryId, x => MarketMakingControlReadModel.Overrides(x.Profile)));
    }

    public static AutomaticResolvedPolicy Resolve(AutomaticTradingOptions defaults,
        IReadOnlyList<AutomaticTradingProfile> profiles, Guid categoryId, Guid marketId)
        => Resolve(new AutomaticPolicyBaseline(defaults, null, new Dictionary<Guid, MarketMakingLimitOverrides>()), profiles, categoryId, marketId);

    public static AutomaticResolvedPolicy Resolve(AutomaticPolicyBaseline baseline,
        IReadOnlyList<AutomaticTradingProfile> profiles, Guid categoryId, Guid marketId)
    {
        var globalRow = profiles.SingleOrDefault(x => x.Scope == "Global");
        var categoryRow = profiles.SingleOrDefault(x => x.Scope == "Category" && x.ScopeId == categoryId);
        var marketRow = profiles.SingleOrDefault(x => x.Scope == "Market" && x.ScopeId == marketId);
        var global = Merge(baseline.Defaults, Read(globalRow));
        if (baseline.CentralLimits is { } central) global = CentralCeiling(global, central);
        var centralCategory = baseline.CategoryOverrides.GetValueOrDefault(categoryId);
        var categoryOverrides = Read(categoryRow);
        var marketOverrides = Read(marketRow);
        var category = Ceiling(Merge(InheritCategory(global, centralCategory), categoryOverrides), global);
        var market = Ceiling(Merge(category, marketOverrides), global);
        return new(market, global, category, categoryId, globalRow?.Revision ?? 0,
            globalRow is not null || categoryRow is not null || marketRow is not null)
        {
            CategoryDailyStopConfigured = centralCategory?.DailyStopLossAtoms.HasValue == true || categoryOverrides.ContainsKey("dailyStopLossAtoms"),
            CategoryMonthlyStopConfigured = centralCategory?.MonthlyStopLossAtoms.HasValue == true || categoryOverrides.ContainsKey("monthlyStopLossAtoms"),
            MarketDailyStopConfigured = marketOverrides.ContainsKey("dailyStopLossAtoms"),
            MarketMonthlyStopConfigured = marketOverrides.ContainsKey("monthlyStopLossAtoms")
        };
    }

    private static AutomaticTradingOptions InheritCategory(AutomaticTradingOptions global, MarketMakingLimitOverrides? existing) => existing is null ? global : global with
    {
        CapitalAtoms = existing.CapitalAtoms ?? global.CapitalAtoms,
        CategoryRiskLimitAtoms = existing.GlobalRiskLimitAtoms ?? global.CategoryRiskLimitAtoms,
        EventRiskLimitAtoms = existing.EventRiskLimitAtoms ?? global.EventRiskLimitAtoms,
        DailyVolumeLimitAtoms = existing.DailyVolumeLimitAtoms ?? global.DailyVolumeLimitAtoms,
        MonthlyVolumeLimitAtoms = existing.MonthlyVolumeLimitAtoms ?? global.MonthlyVolumeLimitAtoms,
        DailyStopLossAtoms = existing.DailyStopLossAtoms ?? global.DailyStopLossAtoms,
        MonthlyStopLossAtoms = existing.MonthlyStopLossAtoms ?? global.MonthlyStopLossAtoms
    };

    public static AutomaticTradingOptions CentralCeiling(AutomaticTradingOptions value, MarketMakingLimits central) => value with
    {
        CapitalAtoms = Math.Min(value.CapitalAtoms, central.CapitalAtoms),
        GlobalRiskLimitAtoms = Math.Min(value.GlobalRiskLimitAtoms, central.GlobalRiskLimitAtoms),
        CategoryRiskLimitAtoms = Math.Min(value.CategoryRiskLimitAtoms, central.GlobalRiskLimitAtoms),
        EventRiskLimitAtoms = Math.Min(value.EventRiskLimitAtoms, central.EventRiskLimitAtoms),
        DailyVolumeLimitAtoms = Math.Min(value.DailyVolumeLimitAtoms, central.DailyVolumeLimitAtoms),
        MonthlyVolumeLimitAtoms = Math.Min(value.MonthlyVolumeLimitAtoms, central.MonthlyVolumeLimitAtoms),
        DailyStopLossAtoms = Math.Min(value.DailyStopLossAtoms, central.DailyStopLossAtoms),
        MonthlyStopLossAtoms = Math.Min(value.MonthlyStopLossAtoms, central.MonthlyStopLossAtoms)
    };

    // Called under the established settings lock, never while holding a new lock namespace.
    // Classic-only installations retain exactly their existing limits and algorithm.
    public static async Task<MarketMakingLimits> SharedClassicGlobalLimitsAsync(PredictionMarketDbContext db,
        MarketMakingLimits classic, CancellationToken ct)
    {
        var shared = await ActiveSmartGlobalOptionsAsync(db, ct);
        if (shared is null) return classic;
        return classic with
        {
            CapitalAtoms = Math.Min(classic.CapitalAtoms, shared.CapitalAtoms),
            GlobalRiskLimitAtoms = Math.Min(classic.GlobalRiskLimitAtoms, shared.GlobalRiskLimitAtoms),
            EventRiskLimitAtoms = Math.Min(classic.EventRiskLimitAtoms, shared.EventRiskLimitAtoms),
            DailyVolumeLimitAtoms = Math.Min(classic.DailyVolumeLimitAtoms, shared.DailyVolumeLimitAtoms),
            MonthlyVolumeLimitAtoms = Math.Min(classic.MonthlyVolumeLimitAtoms, shared.MonthlyVolumeLimitAtoms),
            DailyStopLossAtoms = Math.Min(classic.DailyStopLossAtoms, shared.DailyStopLossAtoms),
            MonthlyStopLossAtoms = Math.Min(classic.MonthlyStopLossAtoms, shared.MonthlyStopLossAtoms)
        };
    }

    private static async Task<AutomaticTradingOptions?> ActiveSmartGlobalOptionsAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        if (!await db.MarketMakerCapitals.AnyAsync(c => c.ReturnedAt == null &&
            db.AutomaticMarketStates.Any(s => s.MarketId == c.MarketId), ct)) return null;
        return Resolve(await ReadBaselineAsync(db, ct), await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(ct),
            Guid.Empty, Guid.Empty).GlobalOptions;
    }

    public static async Task EnsureClassicFundingWithinSharedLimitsAsync(PredictionMarketDbContext db, Market market,
        long capitalAtoms, long reservedRiskAtoms, CancellationToken ct)
    {
        var shared = await ActiveSmartGlobalOptionsAsync(db, ct);
        if (shared is null) return;
        var other = await (from c in db.MarketMakerCapitals.AsNoTracking()
            join m in db.Markets on c.MarketId equals m.Id where c.MarketId != market.Id
            select new { m.EventId, Capital = c.ReturnedAt == null ? c.FundedAtoms : c.FinalLossAtoms,
                Risk = c.ReservedRiskAtoms + c.FinalLossAtoms }).ToArrayAsync(ct);
        if (checked(other.Sum(x => x.Capital) + capitalAtoms) > shared.CapitalAtoms ||
            checked(other.Sum(x => x.Risk) + reservedRiskAtoms) > shared.GlobalRiskLimitAtoms ||
            checked(other.Where(x => x.EventId == market.EventId).Sum(x => x.Risk) + reservedRiskAtoms) > shared.EventRiskLimitAtoms)
            throw new DomainException("mm_capital_limit_exceeded");
    }

    public static Dictionary<string, JsonElement> Read(AutomaticTradingProfile? profile) => profile is null ? [] :
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(profile.OverridesJson, Json) ?? [];

    public static AutomaticTradingOptions Merge(AutomaticTradingOptions inherited, IReadOnlyDictionary<string, JsonElement> overrides)
    {
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(inherited, Json), Json)!;
        foreach (var (key, value) in overrides)
        {
            if (!Fields.Contains(key)) throw new DomainException("automatic_settings_invalid");
            if (value.ValueKind != JsonValueKind.Null) values[key] = value;
        }
        try { return JsonSerializer.Deserialize<AutomaticTradingOptions>(JsonSerializer.Serialize(values, Json), Json)!; }
        catch (JsonException) { throw new DomainException("automatic_settings_invalid"); }
    }

    public static AutomaticTradingOptions Ceiling(AutomaticTradingOptions value, AutomaticTradingOptions global) => value with
    {
        CapitalAtoms = Math.Min(value.CapitalAtoms, global.CapitalAtoms),
        GlobalRiskLimitAtoms = global.GlobalRiskLimitAtoms,
        CategoryRiskLimitAtoms = Math.Min(value.CategoryRiskLimitAtoms, global.CategoryRiskLimitAtoms),
        EventRiskLimitAtoms = Math.Min(value.EventRiskLimitAtoms, global.EventRiskLimitAtoms),
        DailyVolumeLimitAtoms = Math.Min(value.DailyVolumeLimitAtoms, global.DailyVolumeLimitAtoms),
        MonthlyVolumeLimitAtoms = Math.Min(value.MonthlyVolumeLimitAtoms, global.MonthlyVolumeLimitAtoms),
        MaxMmFillPerOrderAtoms = Math.Min(value.MaxMmFillPerOrderAtoms, global.MaxMmFillPerOrderAtoms),
        MaxMmExposurePerUserAtoms = Math.Min(value.MaxMmExposurePerUserAtoms, global.MaxMmExposurePerUserAtoms),
        DailyStopLossAtoms = Math.Min(value.DailyStopLossAtoms, global.DailyStopLossAtoms),
        MonthlyStopLossAtoms = Math.Min(value.MonthlyStopLossAtoms, global.MonthlyStopLossAtoms)
    };

    public static void Validate(AutomaticTradingOptions o)
    {
        long[] money = [o.MinimumOrderAtoms, o.MaximumOrderAtoms, o.CapitalAtoms, o.GlobalRiskLimitAtoms,
            o.CategoryRiskLimitAtoms, o.EventRiskLimitAtoms, o.MaxMmFillPerOrderAtoms, o.MaxMmExposurePerUserAtoms,
            o.DailyVolumeLimitAtoms, o.MonthlyVolumeLimitAtoms, o.DailyStopLossAtoms, o.MonthlyStopLossAtoms];
        if (o.TradingMode is not ("ClassicMm" or "P2POnly" or "Automatic") || money.Any(x => x < 0 || x > 9_000_000_000_000_000) ||
            o.MaximumOrderAtoms < o.MinimumOrderAtoms || o.MaximumOrderAtoms <= 0 ||
            o.TradingFeeRate is < 0 or > 1 || decimal.Round(o.TradingFeeRate, 6) != o.TradingFeeRate ||
            o.LmsrB is < 1 or > 1_000_000 || decimal.Round(o.LmsrB, 6) != o.LmsrB || o.InitialYesPriceAtoms is < 100 or > 9900 ||
            o.MinimumPriceAtoms < 100 || o.MaximumPriceAtoms > 9900 || o.MinimumPriceAtoms >= o.MaximumPriceAtoms ||
            o.InitialYesPriceAtoms < o.MinimumPriceAtoms || o.InitialYesPriceAtoms > o.MaximumPriceAtoms ||
            o.PriceTickAtoms is < 1 or > 1000 || 10000 % o.PriceTickAtoms != 0 ||
            o.MinimumPriceAtoms % o.PriceTickAtoms != 0 || o.MaximumPriceAtoms % o.PriceTickAtoms != 0 ||
            o.P2pReactivationThreshold < 0 || o.P2pStandbyThreshold > 1 || o.P2pReactivationThreshold >= o.P2pStandbyThreshold ||
            o.EvaluationWindowSeconds is < 1 or > 86400 || o.UserExposureWindowSeconds is < 1 or > 2678400 ||
            o.MinimumOrdersForEvaluation is < 1 or > 100000 || o.MinimumP2pDepth is < 0 or > 1_000_000 ||
            o.MaximumSpreadAtoms is < 0 or > 9800) throw new DomainException("automatic_settings_invalid");
    }
}
