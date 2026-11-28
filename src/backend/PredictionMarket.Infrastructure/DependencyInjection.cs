using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Minio;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Infrastructure.Media;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure;

public static class DependencyInjection
{
    private const string BinancePrimaryClientName = "BinancePrimary";
    private const string BinanceVerificationClientName = "BinanceVerification";
    private const string TwelveDataRestClientName = "TwelveDataRest";
    private const string EconomicCalendarPrimaryClientName = "EconomicCalendarPrimary";
    private const string EconomicCalendarVerificationClientName = "EconomicCalendarVerification";
    private const string EarthquakePrimaryClientName = "NaturalEarthquakePrimary";
    private const string EarthquakeVerificationClientName = "NaturalEarthquakeVerification";
    private const string WeatherForecastClientName = "NaturalWeatherForecast";
    private const string WeatherEnsembleClientName = "NaturalWeatherEnsemble";
    private const string WeatherSettlementPrimaryClientName = "NaturalWeatherSettlementPrimary";
    private const string WeatherSettlementVerificationClientName = "NaturalWeatherSettlementVerification";
    private const string FootballOddsClientName = "FootballOddsApi";

    public static IServiceCollection AddPredictionMarketInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? "Host=localhost;Port=5432;Database=prediction_market;Username=postgres;Password=postgres";
        var twelveDataOptions = TwelveDataRestOptions.Read(configuration,
            configuration.GetValue("ForexAutomation:Enabled", false));
        // Commands own explicit multi-aggregate transactions. Retries happen at the idempotent command boundary,
        // not inside EF's execution strategy, which cannot safely replay a user-managed transaction.
        services.AddDbContext<PredictionMarketDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider => LiveReferenceQuoteTransportOptions.Read(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<LiveReferenceQuoteBuffer>();
        services.AddSingleton<OrderMatchingEngine>();
        services.AddScoped<IOrderCommandService, EfOrderCommandService>();
        services.AddScoped<IOrderPreviewService, EfOrderCommandService>();
        services.AddScoped<ITradingFeeService, EfTradingFeeService>();
        services.AddScoped<IMarketQueryService, EfMarketQueryService>();
        services.AddScoped<IMarketHistoryQueryService, EfMarketHistoryQueryService>();
        services.AddScoped<IReferenceHistoryQueryService, EfReferenceHistoryQueryService>();
        services.AddScoped<IMarketSettlementService, EfMarketSettlementService>();
        services.AddScoped<IDisputeWorkflowService, EfDisputeWorkflowService>();
        services.AddScoped<IResolutionCorrectionService, EfResolutionCorrectionService>();
        services.AddScoped<IPlatformSafetyService, EfPlatformSafetyService>();
        services.AddScoped<IMarketMakerService, EfMarketMakerService>();
        services.AddScoped<IMarketMakerCapitalService, EfMarketMakerCapitalService>();
        services.AddScoped<MarketMakerPriceData>();
        services.AddScoped<IMarketMakerValuationService, EfMarketMakerValuationService>();
        services.AddScoped<IMarketMakingControlService, EfMarketMakingControlService>();
        services.AddScoped<IAutomaticTradingControlService, EfAutomaticTradingControlService>();
        services.AddScoped<IMarketProvisioningService, EfMarketProvisioningService>();
        services.AddSingleton<IMinioClient>(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>();
            var endpoint = ReadMediaEndpoint(settings);
            return new MinioClient()
                .WithEndpoint(endpoint.Host, endpoint.Port)
                .WithCredentials(
                    GetRequiredSetting(settings, "Media:AccessKey"),
                    GetRequiredSetting(settings, "Media:SecretKey"))
                .WithSSL(string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                .Build();
        });
        services.AddHttpClient(MinioMediaStorage.AnonymousClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>();
            return new MinioMediaStorage(provider.GetRequiredService<IMinioClient>(),
                provider.GetRequiredService<IHttpClientFactory>(), ReadMediaEndpoint(settings),
                GetRequiredSetting(settings, "Media:Bucket"), settings["Media:PrivateBucket"]?.Trim() ?? "prediction-market-private");
        });
        services.AddSingleton<IMediaStorage>(sp => sp.GetRequiredService<MinioMediaStorage>());
        services.AddSingleton<IPrivateDocumentStorage>(sp => sp.GetRequiredService<MinioMediaStorage>());
        services.AddSingleton<IBrandMediaMaintenance>(sp => sp.GetRequiredService<MinioMediaStorage>());
        services.AddHttpClient(BinancePrimaryClientName, (provider, client) => ConfigureBinanceClient(
            provider.GetRequiredService<IConfiguration>(), client, "PriceProvider:BinancePrimaryBaseUrl", "https://api.binance.com"))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(BinanceVerificationClientName, (provider, client) => ConfigureBinanceClient(
            provider.GetRequiredService<IConfiguration>(), client, "PriceProvider:BinanceVerificationBaseUrl", "https://data-api.binance.vision"))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<BinanceReferencePriceProvider>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            var primary = factory.CreateClient(BinancePrimaryClientName);
            var verification = factory.CreateClient(BinanceVerificationClientName);
            if (primary.BaseAddress == verification.BaseAddress)
                throw new InvalidOperationException("Binance primary and verification base URLs must be different.");
            return new BinanceReferencePriceProvider(primary, verification);
        });
        services.AddSingleton<MockReferencePriceProvider>();
        services.AddSingleton(twelveDataOptions);
        services.AddSingleton<TwelveDataLiveQuoteStore>();
        services.AddSingleton<TwelveDataSubscriptionState>();
        services.AddSingleton<TwelveDataCandleAggregator>();
        services.AddSingleton(provider => new TwelveDataCreditLimiter(
            provider.GetRequiredService<TimeProvider>(),
            twelveDataOptions.CreditsPerMinute,
            twelveDataOptions.CreditsPerDay,
            provider.GetRequiredService<IServiceScopeFactory>()));
        services.AddScoped<TwelveDataDailyCreditLedger>();
        services.AddHttpClient(TwelveDataRestClientName, client =>
        {
            client.BaseAddress = twelveDataOptions.RestBaseAddress;
            client.Timeout = twelveDataOptions.Timeout;
            client.MaxResponseContentBufferSize = 2_000_000;
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);
        services.AddTransient<TwelveDataRestClient>(provider => new TwelveDataRestClient(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(TwelveDataRestClientName),
            twelveDataOptions,
            provider.GetRequiredService<TwelveDataCreditLimiter>()));
        services.AddSingleton<TwelveDataPeriodStartCache>();
        services.AddScoped<TwelveDataReferencePriceProvider>();
        services.AddScoped<ReferencePriceProviderRouter>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["PriceProvider:Mode"] ?? "Binance";
            var binance = provider.GetRequiredService<BinanceReferencePriceProvider>();
            IReferencePriceProvider defaultProvider = mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockReferencePriceProvider>()
                : mode.Equals("Binance", StringComparison.OrdinalIgnoreCase)
                    ? binance
                    : throw new InvalidOperationException("PriceProvider:Mode must be Mock or Binance.");
            return new ReferencePriceProviderRouter(
                defaultProvider,
                binance,
                provider.GetRequiredService<TwelveDataReferencePriceProvider>(),
                provider.GetRequiredService<MockReferencePriceProvider>());
        });
        services.AddScoped<IReferencePriceProvider>(provider =>
            provider.GetRequiredService<ReferencePriceProviderRouter>());
        services.AddScoped<IHourlyMarketAutomationService, EfHourlyMarketAutomationService>();
        services.AddScoped<IMarketLifecycleAutomationService, EfMarketLifecycleAutomationService>();
        // The economic calendar is served by a self-hosted ForexFactoryScrapper. Both confirmations may point at the
        // same instance, in which case the guarantee is two independent reads rather than two independent hosts.
        services.AddHttpClient(EconomicCalendarPrimaryClientName, (provider, client) => ConfigureCalendarClient(
            provider.GetRequiredService<IConfiguration>(), client, "EconomicCalendar:PrimaryBaseUrl"))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(EconomicCalendarVerificationClientName, (provider, client) => ConfigureCalendarClient(
            provider.GetRequiredService<IConfiguration>(), client, "EconomicCalendar:VerificationBaseUrl"))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<ForexFactoryCalendarProvider>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            return new ForexFactoryCalendarProvider(
                factory.CreateClient(EconomicCalendarPrimaryClientName),
                factory.CreateClient(EconomicCalendarVerificationClientName));
        });
        services.AddTransient<MockEconomicCalendarProvider>(provider =>
            new MockEconomicCalendarProvider(provider.GetRequiredService<TimeProvider>()));
        services.AddTransient<IEconomicCalendarProvider>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["EconomicCalendar:Mode"] ?? "ForexFactory";
            return mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockEconomicCalendarProvider>()
                : mode.Equals("ForexFactory", StringComparison.OrdinalIgnoreCase)
                    ? provider.GetRequiredService<ForexFactoryCalendarProvider>()
                    : throw new InvalidOperationException("EconomicCalendar:Mode must be Mock or ForexFactory.");
        });
        services.AddScoped<IEconomicCalendarAutomationService, EfEconomicCalendarAutomationService>();
        AddNaturalMarketAutomation(services);
        AddFootballOddsAutomation(services, configuration);
        return services;
    }

    /// <summary>
    /// Registers the Natural families. Country boundaries are a singleton because parsing and indexing the embedded
    /// dataset once per process is far cheaper than once per request, and the data is immutable.
    /// </summary>
    private static void AddNaturalMarketAutomation(IServiceCollection services)
    {
        services.AddSingleton<INaturalCountryLocator>(_ => NaturalCountryLocator.Shared);
        // Both earthquake confirmations may point at the same catalogue host, in which case the guarantee is two
        // independent reads rather than two independent hosts.
        services.AddHttpClient(EarthquakePrimaryClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalEarthquake:PrimaryBaseUrl",
            "https://earthquake.usgs.gov", "NaturalEarthquake:UserAgent", "NaturalEarthquake:TimeoutSeconds", 30, 48_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(EarthquakeVerificationClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalEarthquake:VerificationBaseUrl",
            "https://earthquake.usgs.gov", "NaturalEarthquake:UserAgent", "NaturalEarthquake:TimeoutSeconds", 30, 48_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<UsgsEarthquakeProvider>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            return new UsgsEarthquakeProvider(factory.CreateClient(EarthquakePrimaryClientName),
                factory.CreateClient(EarthquakeVerificationClientName));
        });
        services.AddTransient<MockNaturalEarthquakeProvider>(provider =>
            new MockNaturalEarthquakeProvider(provider.GetRequiredService<TimeProvider>()));
        services.AddTransient<INaturalEarthquakeProvider>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["NaturalEarthquake:Mode"] ?? "Usgs";
            return mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockNaturalEarthquakeProvider>()
                : mode.Equals("Usgs", StringComparison.OrdinalIgnoreCase)
                    ? provider.GetRequiredService<UsgsEarthquakeProvider>()
                    : throw new InvalidOperationException("NaturalEarthquake:Mode must be Mock or Usgs.");
        });
        services.AddHttpClient(WeatherForecastClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalWeather:ForecastBaseUrl",
            "https://api.open-meteo.com", "NaturalWeather:UserAgent", "NaturalWeather:TimeoutSeconds", 20, 4_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(WeatherEnsembleClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalWeather:EnsembleBaseUrl",
            "https://ensemble-api.open-meteo.com", "NaturalWeather:UserAgent", "NaturalWeather:TimeoutSeconds", 20, 8_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(WeatherSettlementPrimaryClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalWeather:SettlementBaseUrl",
            "https://historical-forecast-api.open-meteo.com", "NaturalWeather:UserAgent", "NaturalWeather:TimeoutSeconds", 20, 4_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient(WeatherSettlementVerificationClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "NaturalWeather:SettlementVerificationBaseUrl",
            "https://historical-forecast-api.open-meteo.com", "NaturalWeather:UserAgent", "NaturalWeather:TimeoutSeconds", 20, 4_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<OpenMeteoWeatherProvider>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            return new OpenMeteoWeatherProvider(factory.CreateClient(WeatherForecastClientName),
                factory.CreateClient(WeatherEnsembleClientName),
                factory.CreateClient(WeatherSettlementPrimaryClientName),
                factory.CreateClient(WeatherSettlementVerificationClientName));
        });
        services.AddSingleton<MockNaturalWeatherProvider>();
        services.AddTransient<INaturalWeatherProvider>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["NaturalWeather:Mode"] ?? "OpenMeteo";
            return mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockNaturalWeatherProvider>()
                : mode.Equals("OpenMeteo", StringComparison.OrdinalIgnoreCase)
                    ? provider.GetRequiredService<OpenMeteoWeatherProvider>()
                    : throw new InvalidOperationException("NaturalWeather:Mode must be Mock or OpenMeteo.");
        });
        services.AddScoped<EfNaturalEarthquakeAutomationService>();
        services.AddScoped<INaturalEarthquakeAutomationService>(sp => sp.GetRequiredService<EfNaturalEarthquakeAutomationService>());
        services.AddScoped<IGroupResolutionReviewService, EfGroupResolutionReviewService>();
        services.AddScoped<INaturalWeatherAutomationService, EfNaturalWeatherAutomationService>();
    }

    private static void AddFootballOddsAutomation(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<OddsApiCreditLedger>();
        services.AddHttpClient(FootballOddsClientName, (provider, client) => ConfigureJsonClient(
            provider.GetRequiredService<IConfiguration>(), client, "FootballOdds:BaseUrl",
            "https://api.the-odds-api.com/v4", "FootballOdds:UserAgent", "FootballOdds:TimeoutSeconds", 20, 4_000_000))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddTransient<OddsApiFootballOddsProvider>(provider =>
            new OddsApiFootballOddsProvider(
                provider.GetRequiredService<IHttpClientFactory>().CreateClient(FootballOddsClientName),
                provider.GetRequiredService<OddsApiCreditLedger>(),
                provider.GetRequiredService<PredictionMarketDbContext>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<IConfiguration>()));
        services.AddTransient<MockFootballOddsProvider>(provider =>
            new MockFootballOddsProvider(provider.GetRequiredService<TimeProvider>()));
        services.AddTransient<IFootballOddsProvider>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["FootballOdds:Mode"] ?? "OddsApi";
            return mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockFootballOddsProvider>()
                : mode.Equals("OddsApi", StringComparison.OrdinalIgnoreCase)
                    ? provider.GetRequiredService<OddsApiFootballOddsProvider>()
                    : throw new InvalidOperationException("FootballOdds:Mode must be Mock or OddsApi.");
        });
        services.AddScoped<EfFootballOddsAutomationService>();
        services.AddScoped<IFootballOddsAutomationService>(sp => sp.GetRequiredService<EfFootballOddsAutomationService>());
        services.AddScoped<IFootballProtocolService>(sp => sp.GetRequiredService<EfFootballOddsAutomationService>());
    }

    private static void ConfigureJsonClient(
        IConfiguration settings,
        HttpClient client,
        string baseUrlSettingName,
        string defaultBaseUrl,
        string userAgentSettingName,
        string timeoutSettingName,
        int defaultTimeoutSeconds,
        long maximumResponseBytes)
    {
        var baseUrl = settings[baseUrlSettingName] ?? defaultBaseUrl;
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
            throw new InvalidOperationException($"{baseUrlSettingName} must be an absolute HTTP(S) base URL without credentials, query or fragment.");
        var userAgent = settings[userAgentSettingName] ?? "PredictionMarket/1.0";
        if (userAgent.Length is < 3 or > 100 || userAgent.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '/')))
            throw new InvalidOperationException($"{userAgentSettingName} contains unsafe characters.");
        client.BaseAddress = baseUri;
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.GetValue(timeoutSettingName, defaultTimeoutSeconds), 2, 120));
        client.MaxResponseContentBufferSize = maximumResponseBytes;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    private static Uri ReadMediaEndpoint(IConfiguration settings)
    {
        var rawEndpoint = GetRequiredSetting(settings, "Media:Endpoint");
        if (!Uri.TryCreate(rawEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.AbsolutePath != "/")
            throw new InvalidOperationException("Media:Endpoint must be an HTTP(S) origin without credentials, path, query or fragment.");
        return endpoint;
    }

    private static string GetRequiredSetting(IConfiguration configuration, string name)
    {
        var value = configuration[name]?.Trim();
        return !string.IsNullOrEmpty(value)
            ? value
            : throw new InvalidOperationException($"Configuration value '{name}' is required.");
    }

    private static void ConfigureBinanceClient(IConfiguration settings, HttpClient client, string settingName, string defaultBaseUrl)
    {
        var baseUrl = settings[settingName] ?? defaultBaseUrl;
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
            throw new InvalidOperationException($"{settingName} must be an absolute HTTP(S) base URL without credentials, query or fragment.");
        var userAgent = settings["PriceProvider:UserAgent"] ?? "PredictionMarket/1.0";
        if (userAgent.Length is < 3 or > 100 || userAgent.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '/')))
            throw new InvalidOperationException("PriceProvider:UserAgent contains unsafe characters.");
        client.BaseAddress = baseUri;
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.GetValue("PriceProvider:TimeoutSeconds", 10), 2, 30));
        client.MaxResponseContentBufferSize = 1_000_000;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    private static void ConfigureCalendarClient(IConfiguration settings, HttpClient client, string settingName)
    {
        var baseUrl = settings[settingName] ?? settings["EconomicCalendar:PrimaryBaseUrl"] ?? "http://economic-calendar:5000";
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
            throw new InvalidOperationException($"{settingName} must be an absolute HTTP(S) base URL without credentials, query or fragment.");
        var userAgent = settings["EconomicCalendar:UserAgent"] ?? "PredictionMarket/1.0";
        if (userAgent.Length is < 3 or > 100 || userAgent.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '/')))
            throw new InvalidOperationException("EconomicCalendar:UserAgent contains unsafe characters.");
        client.BaseAddress = baseUri;
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.GetValue("EconomicCalendar:TimeoutSeconds", 15), 2, 60));
        client.MaxResponseContentBufferSize = 4_000_000;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }
}
