using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace PredictionMarket.Api.Tests;

public sealed class PublicMarketContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public PublicMarketContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public void Exact_slug_detail_route_is_registered_alongside_guid_detail_and_book()
    {
        _ = _factory.CreateClient();
        var patterns = _factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("/api/markets/by-slug/{slug}", patterns);
        Assert.Contains("/api/markets/{marketId:guid}", patterns);
        Assert.Contains("/api/markets/{marketId:guid}/book", patterns);
        Assert.Contains("/api/admin/market-maker/accounts", patterns);
    }
}
