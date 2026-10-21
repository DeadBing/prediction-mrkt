using System.Net;
using System.Text;
using System.Text.Json;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakerWeatherEvidenceTests
{
    [Theory]
    [InlineData("°C", true)]
    [InlineData("°F", false)]
    [InlineData(null, false)]
    public async Task Ensemble_MM_identity_requires_Celsius_metadata_while_publication_keeps_its_legacy_path(string? unit, bool usable)
    {
        var payload = JsonSerializer.Serialize(new { latitude = 1m, longitude = 2m, elevation = 3m, timezone = "UTC",
            daily_units = new Dictionary<string, string?> { ["temperature_2m_max"] = unit, ["temperature_2m_min"] = unit },
            daily = new Dictionary<string, object> { ["time"] = new[] { "2026-10-23" }, ["temperature_2m_max"] = new[] { 25m }, ["temperature_2m_min"] = new[] { 15m } } });
        using var client = new HttpClient(new Reply(payload)) { BaseAddress = new Uri("https://weather.test/") };
        var provider = new OpenMeteoWeatherProvider(client, client, client, client);
        var location = new NaturalWeatherLocation(1, 2, 3, "UTC", "land");
        var result = await provider.FetchEnsembleAsync(location, new DateOnly(2026, 10, 23), "gfs_seamless");
        Assert.True(result.IsAvailable);
        if (usable) Assert.Equal(location, result.ResolvedLocation);
        else Assert.Null(result.ResolvedLocation);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Malformed_ensemble_shapes_remain_retryable_before_MM_metadata_is_read(string payload)
    {
        using var client = new HttpClient(new Reply(payload)) { BaseAddress = new Uri("https://weather.test/") };
        var provider = new OpenMeteoWeatherProvider(client, client, client, client);
        var result = await provider.FetchEnsembleAsync(new NaturalWeatherLocation(1, 2, 3, "UTC", "land"), new DateOnly(2026, 10, 23), "gfs_seamless");
        Assert.False(result.IsAvailable);
        Assert.Null(result.ResolvedLocation);
        Assert.NotNull(result.RetryableError);
    }

    private sealed class Reply(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") });
    }
}
