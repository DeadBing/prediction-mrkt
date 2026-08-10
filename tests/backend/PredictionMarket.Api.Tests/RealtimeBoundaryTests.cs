using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using PredictionMarket.Api.Realtime;

namespace PredictionMarket.Api.Tests;

public sealed class RealtimeBoundaryTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    public RealtimeBoundaryTests(WebApplicationFactory<Program> factory) =>
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task SignalR_negotiate_is_public_for_market_book_subscriptions()
    {
        var response = await _client.PostAsync("/hubs/market/negotiate?negotiateVersion=1", new StringContent(string.Empty));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Public_and_private_group_names_are_stable_and_disjoint()
    {
        var id = Guid.Parse("c887bcd6-fc61-492d-8e65-a67d73870f59");
        Assert.Equal("market:c887bcd6fc61492d8e65a67d73870f59", MarketHub.MarketGroup(id));
        Assert.Equal("user:c887bcd6fc61492d8e65a67d73870f59", MarketHub.PrivateUserGroup(id));
        Assert.NotEqual(MarketHub.MarketGroup(id), MarketHub.PrivateUserGroup(id));
    }
}
