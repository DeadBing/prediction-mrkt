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
    public void Queued_market_events_publish_lifecycle_and_resolution_data_without_their_historical_admin_metadata()
    {
        var marketId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var incident = PredictionMarket.Domain.Integration.OutboxMessage.CreateMarket("market.lifecycle-changed", marketId,
            """{"status":"Suspended","incident":"fault","marketMakerOrders":14,"detectedAt":"2026-11-01"}""", now);
        using var incidentPayload = System.Text.Json.JsonDocument.Parse(incident.PayloadJson);
        var publicIncident = RealtimeOutboxPublisher.ClientPayload(incident, incidentPayload.RootElement);
        Assert.Equal(marketId, publicIncident.GetProperty("marketId").GetGuid());
        Assert.Equal("Suspended", publicIncident.GetProperty("status").GetString());
        Assert.False(publicIncident.TryGetProperty("incident", out _));
        Assert.False(publicIncident.TryGetProperty("marketMakerOrders", out _));
        var confirmation = PredictionMarket.Domain.Integration.OutboxMessage.CreateMarket("market.resolution-confirmed", marketId,
            """{"resolutionId":"official","ConfirmedByUserId":"actor"}""", now);
        using var resolution = System.Text.Json.JsonDocument.Parse(confirmation.PayloadJson);
        var publicResult = RealtimeOutboxPublisher.ClientPayload(confirmation, resolution.RootElement);
        Assert.Equal("official", publicResult.GetProperty("resolutionId").GetString());
        Assert.False(publicResult.TryGetProperty("ConfirmedByUserId", out _));
    }

    [Fact]
    public void Public_and_private_group_names_are_stable_and_disjoint()
    {
        var id = Guid.Parse("c887bcd6-fc61-492d-8e65-a67d73870f59");
        Assert.Equal("market:c887bcd6fc61492d8e65a67d73870f59", MarketHub.MarketGroup(id));
        Assert.Equal("session:c887bcd6fc61492d8e65a67d73870f59:version", MarketHub.PrivateSessionGroup(id, "version"));
        Assert.NotEqual(MarketHub.MarketGroup(id), MarketHub.PrivateSessionGroup(id, "version"));
    }
}
