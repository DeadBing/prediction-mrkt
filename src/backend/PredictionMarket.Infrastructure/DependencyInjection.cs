using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Minio;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Infrastructure.Media;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Settlement;

namespace PredictionMarket.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPredictionMarketInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? "Host=localhost;Port=5432;Database=prediction_market;Username=postgres;Password=postgres";
        // Commands own explicit multi-aggregate transactions. Retries happen at the idempotent command boundary,
        // not inside EF's execution strategy, which cannot safely replay a user-managed transaction.
        services.AddDbContext<PredictionMarketDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<OrderMatchingEngine>();
        services.AddScoped<IOrderCommandService, EfOrderCommandService>();
        services.AddScoped<IMarketQueryService, EfMarketQueryService>();
        services.AddScoped<IMarketHistoryQueryService, EfMarketHistoryQueryService>();
        services.AddScoped<IMarketSettlementService, EfMarketSettlementService>();
        services.AddScoped<IMarketMakerService, EfMarketMakerService>();
        services.AddScoped<IMarketProvisioningService, EfMarketProvisioningService>();
        services.AddSingleton<IMinioClient>(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>();
            var rawEndpoint = GetRequiredSetting(settings, "Media:Endpoint");
            if (!Uri.TryCreate(rawEndpoint, UriKind.Absolute, out var endpoint) ||
                (!string.Equals(endpoint.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
                !string.IsNullOrEmpty(endpoint.UserInfo) ||
                !string.IsNullOrEmpty(endpoint.Query) ||
                !string.IsNullOrEmpty(endpoint.Fragment) ||
                endpoint.AbsolutePath != "/")
            {
                throw new InvalidOperationException("Media:Endpoint must be an HTTP(S) origin without credentials, path, query or fragment.");
            }

            return new MinioClient()
                .WithEndpoint(endpoint.Host, endpoint.Port)
                .WithCredentials(
                    GetRequiredSetting(settings, "Media:AccessKey"),
                    GetRequiredSetting(settings, "Media:SecretKey"))
                .WithSSL(string.Equals(endpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                .Build();
        });
        services.AddSingleton<IMediaStorage>(provider => new MinioMediaStorage(
            provider.GetRequiredService<IMinioClient>(),
            GetRequiredSetting(provider.GetRequiredService<IConfiguration>(), "Media:Bucket")));
        services.AddHttpClient<CoinbaseReferencePriceProvider>((provider, client) =>
        {
            var settings = provider.GetRequiredService<IConfiguration>();
            var baseUrl = settings["PriceProvider:CoinbaseBaseUrl"] ?? "https://api.exchange.coinbase.com";
            if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
                throw new InvalidOperationException("PriceProvider:CoinbaseBaseUrl must be an absolute HTTP(S) URL.");
            var userAgent = settings["PriceProvider:UserAgent"] ?? "PredictionMarket/1.0";
            if (userAgent.Length is < 3 or > 100 || userAgent.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '/')))
                throw new InvalidOperationException("PriceProvider:UserAgent contains unsafe characters.");
            client.BaseAddress = baseUri;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.GetValue("PriceProvider:TimeoutSeconds", 10), 2, 30));
            client.MaxResponseContentBufferSize = 1_000_000;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        services.AddSingleton<MockReferencePriceProvider>();
        services.AddTransient<IReferencePriceProvider>(provider =>
        {
            var mode = provider.GetRequiredService<IConfiguration>()["PriceProvider:Mode"] ?? "Mock";
            return mode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<MockReferencePriceProvider>()
                : mode.Equals("Coinbase", StringComparison.OrdinalIgnoreCase)
                    ? provider.GetRequiredService<CoinbaseReferencePriceProvider>()
                    : throw new InvalidOperationException("PriceProvider:Mode must be Mock or Coinbase.");
        });
        services.AddScoped<IHourlyMarketAutomationService, EfHourlyMarketAutomationService>();
        return services;
    }

    private static string GetRequiredSetting(IConfiguration configuration, string name)
    {
        var value = configuration[name]?.Trim();
        return !string.IsNullOrEmpty(value)
            ? value
            : throw new InvalidOperationException($"Configuration value '{name}' is required.");
    }
}
