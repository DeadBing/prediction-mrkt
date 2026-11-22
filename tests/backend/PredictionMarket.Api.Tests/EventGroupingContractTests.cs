using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class EventGroupingContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public EventGroupingContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_event_endpoint_serialises_grouping_series_and_nested_markets()
    {
        var eventId = Guid.NewGuid();
        var market = MarketFixture.Create(eventId, "econ-forexfactory-148387-increase");
        using var factory = WithQueries(new StaticEventQueryService(
            new EventSummaryDto(eventId, Guid.NewGuid(), "econ-forexfactory-148387", "US PPI m/m", "Release description",
                null, Now, MarketGrouping.MutuallyExclusive, "econ:forexfactory:US:ppi-m-m", [market])));
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/events/{eventId}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(eventId, root.GetProperty("id").GetGuid());
        Assert.Equal("econ-forexfactory-148387", root.GetProperty("slug").GetString());
        Assert.Equal("US PPI m/m", root.GetProperty("title").GetString());
        Assert.Equal("Release description", root.GetProperty("description").GetString());
        Assert.Equal("MutuallyExclusive", root.GetProperty("grouping").GetString());
        Assert.Equal("econ:forexfactory:US:ppi-m-m", root.GetProperty("seriesKey").GetString());
        var markets = root.GetProperty("markets").EnumerateArray().ToArray();
        Assert.Single(markets);
        Assert.Equal(market.Id, markets[0].GetProperty("id").GetGuid());
        Assert.Equal("EconomicRelease", markets[0].GetProperty("template").GetString());
        Assert.Equal(2, markets[0].GetProperty("outcomes").GetArrayLength());
    }

    [Fact]
    public async Task An_unknown_event_is_not_found()
    {
        var eventId = Guid.NewGuid();
        using var factory = WithQueries(new StaticEventQueryService(
            new EventSummaryDto(eventId, Guid.NewGuid(), "slug", "Title", null, null, null,
                MarketGrouping.None, null, [MarketFixture.Create(eventId, "slug-market")])));
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/events/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_public_catalog_reports_grouping_series_and_market_count_per_event()
    {
        using var factory = WithDatabase($"event-contract-{Guid.NewGuid():N}");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var category = Category.Create("economy", "Экономика");
            var grouped = PredictionEvent.Create(category.Id, "econ-forexfactory-148387", "US PPI m/m", null, Now);
            grouped.ConfigureGrouping(MarketGrouping.MutuallyExclusive, "econ:forexfactory:US:ppi-m-m", Now);
            var single = PredictionEvent.Create(category.Id, "crypto-hourly-btc-usdt-20260813-1400", "BTC hourly", null, Now);
            single.ConfigureGrouping(MarketGrouping.None, "crypto-hourly:BTC-USDT", Now);
            db.Categories.Add(category);
            db.Events.AddRange(grouped, single);
            foreach (var variant in new[] { "increase", "decrease", "unchanged" })
                db.Markets.Add(OpenMarket(grouped.Id, $"econ-forexfactory-148387-{variant}"));
            db.Markets.Add(OpenMarket(single.Id, "btc-usdt-20260813-1400-live-v2"));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/catalog/events");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var events = json.RootElement.EnumerateArray()
            .ToDictionary(item => item.GetProperty("slug").GetString()!, item => item);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("MutuallyExclusive", events["econ-forexfactory-148387"].GetProperty("grouping").GetString());
        Assert.Equal("econ:forexfactory:US:ppi-m-m", events["econ-forexfactory-148387"].GetProperty("seriesKey").GetString());
        Assert.Equal(3, events["econ-forexfactory-148387"].GetProperty("marketCount").GetInt32());
        Assert.Equal("None", events["crypto-hourly-btc-usdt-20260813-1400"].GetProperty("grouping").GetString());
        Assert.Equal(1, events["crypto-hourly-btc-usdt-20260813-1400"].GetProperty("marketCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, events["crypto-hourly-btc-usdt-20260813-1400"].GetProperty("startsAt").ValueKind);
    }

    private static Market OpenMarket(Guid eventId, string slug)
    {
        var market = Market.Create(eventId, slug, $"Market {slug}", "Rules", MarketTemplate.ManualBinary,
            Now, Now.AddDays(1), Now);
        market.AddOutcome("yes", "Да", 5_000, 0);
        market.AddOutcome("no", "Нет", 5_000, 1);
        market.Open(Now);
        return market;
    }

    private static class MarketFixture
    {
        public static MarketSummaryDto Create(Guid eventId, string slug) => new(
            Guid.NewGuid(), eventId, slug, "US PPI m/m: показатель вырастет относительно -0.4%?", "Rules",
            MarketTemplate.EconomicRelease, MarketStatus.Open, Now, Now.AddHours(2), null, Now.AddHours(2).AddMinutes(5),
            "forexfactory", "148387", "release", null, 1,
            [
                new OutcomeBookDto(Guid.NewGuid(), "yes", "Да", 0, 6_000, null, null, null),
                new OutcomeBookDto(Guid.NewGuid(), "no", "Нет", 1, 4_000, null, null, null)
            ],
            0, 0, 0, [], null,
            new EconomicReleaseMarketDto(EconomicReleaseVariant.Increase, EconomicReleaseCountry.US, "PPI m/m",
                EconomicReleaseEventType.Other, Now.AddHours(2).AddMinutes(5), "-0.3%", "-0.4%", null, null, 0.05m));
    }

    private sealed class StaticEventQueryService(EventSummaryDto? predictionEvent) : IMarketQueryService
    {
        public Task<IReadOnlyList<MarketSummaryDto>> GetMarketsAsync(CancellationToken cancellationToken = default, Guid? whiteLabelId = null) =>
            Task.FromResult<IReadOnlyList<MarketSummaryDto>>(predictionEvent?.Markets ?? []);

        public Task<MarketSummaryDto?> GetMarketAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            Task.FromResult(predictionEvent?.Markets.SingleOrDefault(market => market.Id == marketId));

        public Task<MarketSummaryDto?> GetMarketBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
            Task.FromResult(predictionEvent?.Markets.SingleOrDefault(market => market.Slug == slug));

        public Task<EventSummaryDto?> GetEventAsync(Guid eventId, CancellationToken cancellationToken = default) =>
            Task.FromResult(predictionEvent?.Id == eventId ? predictionEvent : null);
    }

    private WebApplicationFactory<Program> WithQueries(IMarketQueryService queries) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMarketQueryService>();
            services.AddSingleton(queries);
        }));

    private WebApplicationFactory<Program> WithDatabase(string databaseName) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<PredictionMarketDbContext>();
            services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
            services.AddDbContext<PredictionMarketDbContext>(options => options
                .UseInMemoryDatabase(databaseName)
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        }));
}
