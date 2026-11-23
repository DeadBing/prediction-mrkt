using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class AutomaticMarketPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Equal_explicit_loss_limits_keep_their_respective_scopes()
    {
        var category = Guid.NewGuid(); var market = Guid.NewGuid();
        var defaults = new AutomaticTradingOptions { DailyStopLossAtoms = 100, MonthlyStopLossAtoms = 1000 };
        var categorySettings = AutomaticTradingProfile.Create("Category", category);
        categorySettings.Update("""{"dailyStopLossAtoms":100}""", 1, Now);
        var marketSettings = AutomaticTradingProfile.Create("Market", market);
        marketSettings.Update("""{"monthlyStopLossAtoms":1000}""", 1, Now);
        var policy = AutomaticMarketPolicy.Resolve(defaults, [categorySettings, marketSettings], category, market);
        Assert.True(policy.CategoryDailyStopConfigured);
        Assert.False(policy.CategoryMonthlyStopConfigured);
        Assert.False(policy.MarketDailyStopConfigured);
        Assert.True(policy.MarketMonthlyStopConfigured);
    }

    [Fact]
    public void Lmsr_b_must_fit_the_persisted_decimal_scale_without_silent_rounding()
    {
        AutomaticMarketPolicy.Validate(new() { LmsrB = 200.123456m });
        var error = Assert.Throws<DomainException>(() => AutomaticMarketPolicy.Validate(new() { LmsrB = 200.1234567m }));
        Assert.Equal("automatic_settings_invalid", error.Message);
    }

    [Fact]
    public void Existing_category_limits_are_inherited_and_new_category_fields_override_only_their_field()
    {
        var category = Guid.NewGuid();
        var defaults = new AutomaticTradingOptions { CapitalAtoms = 1000, GlobalRiskLimitAtoms = 800,
            CategoryRiskLimitAtoms = 800, EventRiskLimitAtoms = 600, DailyVolumeLimitAtoms = 500,
            MonthlyVolumeLimitAtoms = 2000, DailyStopLossAtoms = 200, MonthlyStopLossAtoms = 700 };
        var baseline = new AutomaticPolicyBaseline(defaults, null, new Dictionary<Guid, MarketMakingLimitOverrides>
        { [category] = new(CapitalAtoms: 900, GlobalRiskLimitAtoms: 400, EventRiskLimitAtoms: 350,
            DailyVolumeLimitAtoms: 100, MonthlyVolumeLimitAtoms: 1500, DailyStopLossAtoms: 50, MonthlyStopLossAtoms: 300) });
        var configured = AutomaticTradingProfile.Create("Category", category);
        configured.Update("{\"dailyVolumeLimitAtoms\":150}", 1, Now);
        var policy = AutomaticMarketPolicy.Resolve(baseline, [configured], category, Guid.NewGuid());
        Assert.Equal(900, policy.Options.CapitalAtoms);
        Assert.Equal(400, policy.Options.CategoryRiskLimitAtoms);
        Assert.Equal(350, policy.Options.EventRiskLimitAtoms);
        Assert.Equal(150, policy.Options.DailyVolumeLimitAtoms);
        Assert.Equal(1500, policy.Options.MonthlyVolumeLimitAtoms);
        Assert.Equal(50, policy.Options.DailyStopLossAtoms);
        Assert.Equal(300, policy.Options.MonthlyStopLossAtoms);
    }

    [Fact]
    public void Configured_central_global_ceiling_always_bounds_smart_overrides_and_later_decreases()
    {
        var central = new MarketMakingLimits(1000, 500, 300, 200, 800, 25, 50, 100);
        var global = AutomaticTradingProfile.Create("Global", null);
        global.Update(JsonSerializer.Serialize(new { capitalAtoms = 10000, globalRiskLimitAtoms = 10000,
            categoryRiskLimitAtoms = 10000, eventRiskLimitAtoms = 10000, dailyVolumeLimitAtoms = 10000,
            monthlyVolumeLimitAtoms = 10000, dailyStopLossAtoms = 10000, monthlyStopLossAtoms = 10000 }), 1, Now);
        var baseline = new AutomaticPolicyBaseline(new(), central, new Dictionary<Guid, MarketMakingLimitOverrides>());
        var policy = AutomaticMarketPolicy.Resolve(baseline, [global], Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(central.CapitalAtoms, policy.GlobalOptions.CapitalAtoms);
        Assert.Equal(central.GlobalRiskLimitAtoms, policy.GlobalOptions.GlobalRiskLimitAtoms);
        Assert.Equal(central.EventRiskLimitAtoms, policy.Options.EventRiskLimitAtoms);
        Assert.Equal(central.DailyVolumeLimitAtoms, policy.Options.DailyVolumeLimitAtoms);
        Assert.Equal(central.MonthlyVolumeLimitAtoms, policy.Options.MonthlyVolumeLimitAtoms);
        Assert.Equal(central.DailyStopLossAtoms, policy.Options.DailyStopLossAtoms);
        Assert.Equal(central.MonthlyStopLossAtoms, policy.Options.MonthlyStopLossAtoms);
        var reduced = AutomaticMarketPolicy.Resolve(baseline with { CentralLimits = central with { GlobalRiskLimitAtoms = 25 } },
            [global], Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(25, reduced.GlobalOptions.GlobalRiskLimitAtoms);
    }

    [Fact]
    public void Independent_smart_budget_is_available_when_no_central_profile_was_ever_configured()
    {
        var global = AutomaticTradingProfile.Create("Global", null);
        global.Update("{\"capitalAtoms\":1000000,\"globalRiskLimitAtoms\":500000}", 1, Now);
        var baseline = new AutomaticPolicyBaseline(new(), null, new Dictionary<Guid, MarketMakingLimitOverrides>());
        var policy = AutomaticMarketPolicy.Resolve(baseline, [global], Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(1000000, policy.GlobalOptions.CapitalAtoms);
        Assert.Equal(500000, policy.GlobalOptions.GlobalRiskLimitAtoms);
    }

    [Fact]
    public async Task Classic_limits_remain_unchanged_without_smart_capital_and_share_lower_budget_once_it_exists()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>().UseInMemoryDatabase($"shared-limits-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var classic = new MarketMakingLimits(1000, 900, 700, 800, 900, 25, 700, 800);
        var global = AutomaticTradingProfile.Create("Global", null);
        global.Update("{\"capitalAtoms\":500,\"globalRiskLimitAtoms\":400,\"eventRiskLimitAtoms\":300,\"dailyVolumeLimitAtoms\":200,\"monthlyVolumeLimitAtoms\":600,\"dailyStopLossAtoms\":100,\"monthlyStopLossAtoms\":200}", 1, Now);
        db.AutomaticTradingProfiles.Add(global); await db.SaveChangesAsync();
        Assert.Equal(classic, await AutomaticMarketPolicy.SharedClassicGlobalLimitsAsync(db, classic, default));
        var market = Guid.NewGuid();
        var capital = MarketMakerCapital.Create(market, Guid.NewGuid()); capital.Approve(Guid.NewGuid(), 500, 200, 0);
        db.MarketMakerCapitals.Add(capital);
        db.AutomaticMarketStates.Add(AutomaticMarketState.Create(market, Guid.NewGuid(), Guid.NewGuid(), 200, 5000, Now));
        await db.SaveChangesAsync();
        var shared = await AutomaticMarketPolicy.SharedClassicGlobalLimitsAsync(db, classic, default);
        Assert.Equal(new MarketMakingLimits(500, 400, 300, 200, 600, 25, 100, 200), shared);
    }
}
