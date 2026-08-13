using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class HourlyAutomationSettingsTests
{
    [Fact]
    public void Defaults_use_only_binance_spot_usdt_symbols()
    {
        var settings = HourlyAutomationSettings.Read(new ConfigurationBuilder().Build());

        Assert.Equal(["BTC-USDT", "ETH-USDT"], settings.Symbols);
        Assert.Equal(0, settings.CompleteSets);
        Assert.Equal(TimeSpan.FromMinutes(2), settings.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(180), settings.EffectiveCreationGrace);
    }

    [Fact]
    public void Forex_defaults_use_only_the_production_allowlist()
    {
        var settings = ForexAutomationSettings.Read(new ConfigurationBuilder().Build());

        Assert.Equal(["EUR-USD", "XAU-USD"], settings.Symbols);
    }

    [Fact]
    public void Forex_configuration_rejects_legacy_symbols()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForexAutomation:Symbols:0"] = "EUR-USD",
            ["ForexAutomation:Symbols:1"] = "GBP-USD"
        }).Build();

        Assert.Throws<DomainException>(() => ForexAutomationSettings.Read(configuration));
    }

    [Fact]
    public void Pre_minted_inventory_is_explicit_opt_in()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HourlyAutomation:CompleteSets"] = "50"
        }).Build();

        Assert.Equal(50, HourlyAutomationSettings.Read(configuration).CompleteSets);
    }

    [Fact]
    public void Maintenance_keeps_provider_specific_grace_and_retry_settings()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HourlyAutomation:CandleGraceMinutes"] = "4",
            ["HourlyAutomation:RetryMinutes"] = "5",
            ["ForexAutomation:CandleGraceMinutes"] = "7",
            ["ForexAutomation:RetryMinutes"] = "9"
        }).Build();

        var settings = AutomationMaintenanceSettings.From(
            HourlyAutomationSettings.Read(configuration),
            ForexAutomationSettings.Read(configuration));

        Assert.Equal(new AutomationMaintenanceTiming(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5)),
            settings.ForProvider("binance"));
        Assert.Equal(new AutomationMaintenanceTiming(TimeSpan.FromMinutes(7), TimeSpan.FromMinutes(9)),
            settings.ForProvider("twelvedata"));
    }

    [Fact]
    public void Legacy_usd_product_ids_are_rejected()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HourlyAutomation:Symbols:0"] = "BTC-USD"
        }).Build();

        Assert.Throws<DomainException>(() => HourlyAutomationSettings.Read(configuration));
    }

    [Fact]
    public void Missing_provider_mode_fails_closed_to_binance()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPredictionMarketInfrastructure(configuration);
        using var provider = services.BuildServiceProvider();

        var prices = Assert.IsType<ReferencePriceProviderRouter>(provider.GetRequiredService<IReferencePriceProvider>());
        Assert.Equal("binance", prices.Name);
        Assert.IsAssignableFrom<IReferencePriceProviderRouter>(prices);
    }

    [Fact]
    public void Resolution_provider_identity_must_match_binance_market_metadata()
    {
        Assert.Equal(ResolutionMethod.BinanceSpotKline,
            EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity("binance", "binance", "binance"));

        var error = Assert.Throws<DomainException>(() =>
            EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity("binance", "mock", "mock"));
        Assert.Contains("match the market source", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mock_resolution_is_accepted_only_for_explicit_mock_market_metadata()
    {
        Assert.Equal(ResolutionMethod.MockKline,
            EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity("mock", "mock", "mock"));
        Assert.Throws<DomainException>(() =>
            EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity(null, "mock", "mock"));
        Assert.Throws<DomainException>(() =>
            EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity("mock", "binance", "binance"));
    }
}
