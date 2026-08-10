using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PredictionMarket.Application.Abstractions;
using System.Net;
using System.Net.Http.Json;

namespace PredictionMarket.Api.Tests;

public sealed class PublicMarketContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public PublicMarketContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public void Exact_slug_detail_route_is_registered_alongside_guid_detail_and_book()
    {
        _ = _factory.CreateClient();
        var routeEndpoints = _factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        var patterns = routeEndpoints.Select(endpoint => endpoint.RoutePattern.RawText).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("/api/markets/by-slug/{slug}", patterns);
        Assert.Contains("/api/markets/{marketId:guid}", patterns);
        Assert.Contains("/api/markets/{marketId:guid}/history", patterns);
        Assert.Contains("/api/markets/{marketId:guid}/book", patterns);
        Assert.Contains("/api/admin/market-maker/accounts", patterns);
        var history = Assert.Single(routeEndpoints, endpoint => endpoint.RoutePattern.RawText == "/api/markets/{marketId:guid}/history");
        Assert.Equal(AuthPolicies.HistoryRateLimit, history.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
    }

    [Fact]
    public async Task History_route_rejects_ranges_outside_the_public_whitelist()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/markets/{Guid.NewGuid()}/history?range=24h");
        var body = await response.Content.ReadFromJsonAsync<InvalidRangeResponse>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(body);
        Assert.Equal("invalid_history_range", body!.Error);
        Assert.Equal(["1h", "1d", "1w", "1mo", "all"], body.Allowed);
    }

    [Fact]
    public async Task History_is_never_output_cached_so_a_one_shot_trade_event_cannot_leave_a_stale_chart()
    {
        var service = new CountingHistoryQueryService();
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMarketHistoryQueryService>();
            services.AddSingleton<IMarketHistoryQueryService>(service);
        }));
        using var client = factory.CreateClient();
        var marketId = Guid.NewGuid();

        var first = await client.GetAsync($"/api/markets/{marketId}/history?range=1h");
        var second = await client.GetAsync($"/api/markets/{marketId}/history?range=1h");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoStore);
        Assert.True(second.Headers.CacheControl?.NoStore);
        Assert.Equal(2, service.Calls);
    }

    private sealed record InvalidRangeResponse(string Error, string[] Allowed);

    private sealed class CountingHistoryQueryService : IMarketHistoryQueryService
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<MarketHistoryDto?> GetHistoryAsync(Guid marketId, MarketHistoryRange range, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            var definition = MarketHistoryRangePolicy.Get(range);
            return Task.FromResult<MarketHistoryDto?>(new MarketHistoryDto(marketId, definition.Name,
                definition.BucketSeconds, new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero), false, []));
        }
    }
}
