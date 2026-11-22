using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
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
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PredictionMarket.Api.Tests;

public sealed class PublicMarketContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public PublicMarketContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Market_summary_exposes_price_change_and_24_hour_volume_in_camel_case()
    {
        var marketId = Guid.NewGuid();
        var yesId = Guid.NewGuid();
        var noId = Guid.NewGuid();
        var opensAt = new DateTimeOffset(2026, 11, 5, 11, 0, 0, TimeSpan.Zero);
        var market = new MarketSummaryDto(
            marketId, Guid.NewGuid(), "price-change", "Price change", "Public rules", MarketTemplate.ManualBinary,
            MarketStatus.Open, opensAt, opensAt.AddHours(1), opensAt.AddMinutes(42), opensAt.AddHours(1),
            null, null, null, null, 4,
            [
                new OutcomeBookDto(yesId, "yes", "Yes", 0, 5_000, 5_500, 5_700, 5_600, 600),
                new OutcomeBookDto(noId, "no", "No", 1, 5_000, null, null, null)
            ],
            90_000, 3, 0, [], null,
            Volume24hAtoms: 40_000,
            PriceChangeSince: opensAt);
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMarketQueryService>();
            services.AddSingleton<IMarketQueryService>(new StaticMarketQueryService(market));
        }));
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/markets/{marketId}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(40_000, root.GetProperty("volume24hAtoms").GetInt64());
        Assert.Equal(90_000, root.GetProperty("volumeAtoms").GetInt64());
        Assert.Equal(opensAt, root.GetProperty("priceChangeSince").GetDateTimeOffset());
        var outcomes = root.GetProperty("outcomes");
        Assert.Equal(600, outcomes[0].GetProperty("priceChangeAtoms").GetInt32());
        Assert.Equal(JsonValueKind.Null, outcomes[1].GetProperty("priceChangeAtoms").ValueKind);
    }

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
        Assert.Contains("/api/markets/{marketId:guid}/reference-history", patterns);
        Assert.Contains("/api/markets/{marketId:guid}/book", patterns);
        Assert.Contains("/api/admin/market-maker/accounts", patterns);
        var history = Assert.Single(routeEndpoints, endpoint => endpoint.RoutePattern.RawText == "/api/markets/{marketId:guid}/history");
        Assert.Equal(AuthPolicies.HistoryRateLimit, history.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
        var referenceHistory = Assert.Single(routeEndpoints,
            endpoint => endpoint.RoutePattern.RawText == "/api/markets/{marketId:guid}/reference-history");
        Assert.Equal(AuthPolicies.HistoryRateLimit,
            referenceHistory.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
    }

    [Fact]
    public async Task Reference_history_route_rejects_non_whitelisted_intervals_and_non_utc_ranges()
    {
        using var client = _factory.CreateClient();
        var marketId = Guid.NewGuid();

        var interval = await client.GetAsync(
            $"/api/markets/{marketId}/reference-history?interval=1y&from=2026-08-13T00:00:00Z&to=2026-08-14T00:00:00Z");
        var range = await client.GetAsync(
            $"/api/markets/{marketId}/reference-history?interval=15m&from=2026-08-13T00:00:00%2B04:00&to=2026-08-14T00:00:00%2B04:00");

        Assert.Equal(HttpStatusCode.BadRequest, interval.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, range.StatusCode);
        Assert.True(interval.Headers.CacheControl?.NoStore);
        Assert.True(range.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Catalog_keeps_an_old_event_while_it_owns_a_discoverable_long_lived_market()
    {
        var databaseName = $"public-catalog-{Guid.NewGuid():N}";
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<PredictionMarketDbContext>();
            services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
            services.AddDbContext<PredictionMarketDbContext>(options => options
                .UseInMemoryDatabase(databaseName)
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        }));
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Guid longLivedEventId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var category = Category.Create("forex", "Forex and CFDs");
            var longLived = PredictionEvent.Create(category.Id, "forex-automatic", "Forex", null, start);
            longLivedEventId = longLived.Id;
            var market = Market.Create(longLived.Id, "eur-usd-year", "EUR/USD year", "Rules",
                MarketTemplate.ManualBinary, start, start.AddYears(1), start);
            market.AddOutcome("yes", "YES", 5_000, 0);
            market.AddOutcome("no", "NO", 5_000, 1);
            market.Open(start);
            db.AddRange(category, longLived, market);
            for (var index = 0; index < 101; index++)
                db.Events.Add(PredictionEvent.Create(category.Id, $"newer-{index}", $"Newer {index}", null,
                    start.AddDays(index + 1)));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        var events = await client.GetFromJsonAsync<CatalogEventResponse[]>("/api/catalog/events");

        Assert.NotNull(events);
        Assert.Contains(events!, predictionEvent => predictionEvent.Id == longLivedEventId);
        Assert.Equal(101, events!.Length);
    }

    [Fact]
    public async Task Reference_history_serializes_display_ticks_beside_completed_candles()
    {
        var marketId = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
        var history = new ReferenceHistoryDto(
            marketId,
            "twelvedata",
            "EUR-USD",
            "15m",
            at.AddMinutes(16),
            [new ReferenceHistoryPointDto(at, 1.17m, 1.171m, 1.169m, 1.1705m, null)],
            [new ReferenceTickDto(at.AddMinutes(16), 1.1708m)]);
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IReferenceHistoryQueryService>();
            services.AddSingleton<IReferenceHistoryQueryService>(new StaticReferenceHistoryQueryService(history));
        }));
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            $"/api/markets/{marketId}/reference-history?interval=15m&from=2026-08-13T12:00:00Z&to=2026-08-13T13:00:00Z");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("15m", json.RootElement.GetProperty("interval").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("points").GetArrayLength());
        Assert.Equal(1.1705m, json.RootElement.GetProperty("points")[0].GetProperty("close").GetDecimal());
        Assert.Equal(1, json.RootElement.GetProperty("ticks").GetArrayLength());
        Assert.Equal(["at", "price"],
            json.RootElement.GetProperty("ticks")[0].EnumerateObject().Select(property => property.Name));
        Assert.Equal(1.1708m, json.RootElement.GetProperty("ticks")[0].GetProperty("price").GetDecimal());
        Assert.False(json.RootElement.GetProperty("ticks")[0].TryGetProperty("open", out _));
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

    [Fact]
    public async Task Market_detail_serializes_the_resolution_transparency_block()
    {
        var marketId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var loserId = Guid.NewGuid();
        var proposedAt = new DateTimeOffset(2026, 8, 10, 12, 5, 0, TimeSpan.Zero);
        var confirmedAt = proposedAt.AddMinutes(2);
        var market = new MarketSummaryDto(
            marketId,
            eventId,
            "transparent-result",
            "Transparent result",
            "Public rules",
            MarketTemplate.ManualBinary,
            MarketStatus.Resolving,
            proposedAt.AddHours(-2),
            proposedAt.AddHours(-1),
            null,
            proposedAt,
            "official",
            "RESULT",
            "final",
            null,
            3,
            [
                new OutcomeBookDto(winnerId, "yes", "Yes", 0, 5_000, null, null, 10_000),
                new OutcomeBookDto(loserId, "no", "No", 1, 5_000, null, null, 0)
            ],
            42_000,
            7,
            0,
            [],
            new MarketResolutionDto(
                Guid.NewGuid(),
                1,
                null,
                ResolutionMethod.Manual,
                ResolutionStatus.Confirmed,
                winnerId,
                [new ResolutionPayoutDto(winnerId, 10_000), new ResolutionPayoutDto(loserId, 0)],
                "{\"source\":\"official\"}",
                "https://example.test/evidence",
                proposedAt,
                confirmedAt,
                null,
                0,
                null));
        using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMarketQueryService>();
            services.AddSingleton<IMarketQueryService>(new StaticMarketQueryService(market));
        }));
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/markets/{marketId}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var resolution = json.RootElement.GetProperty("resolution");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Manual", resolution.GetProperty("method").GetString());
        Assert.Equal(1, resolution.GetProperty("revisionNumber").GetInt32());
        Assert.Equal("Confirmed", resolution.GetProperty("status").GetString());
        Assert.Equal(winnerId, resolution.GetProperty("winningOutcomeId").GetGuid());
        Assert.Equal(2, resolution.GetProperty("payouts").GetArrayLength());
        Assert.Equal("{\"source\":\"official\"}", resolution.GetProperty("evidenceJson").GetString());
        Assert.Equal("https://example.test/evidence", resolution.GetProperty("sourceUrl").GetString());
        Assert.Equal(proposedAt, resolution.GetProperty("proposedAt").GetDateTimeOffset());
        Assert.Equal(confirmedAt, resolution.GetProperty("confirmedAt").GetDateTimeOffset());
    }

    private sealed record InvalidRangeResponse(string Error, string[] Allowed);
    private sealed record CatalogEventResponse(Guid Id);

    private sealed class StaticMarketQueryService(MarketSummaryDto market) : IMarketQueryService
    {
        public Task<IReadOnlyList<MarketSummaryDto>> GetMarketsAsync(CancellationToken cancellationToken = default, Guid? whiteLabelId = null) =>
            Task.FromResult<IReadOnlyList<MarketSummaryDto>>([market]);

        public Task<MarketSummaryDto?> GetMarketAsync(Guid marketId, CancellationToken cancellationToken = default) =>
            Task.FromResult<MarketSummaryDto?>(market.Id == marketId ? market : null);

        public Task<MarketSummaryDto?> GetMarketBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
            Task.FromResult<MarketSummaryDto?>(market.Slug == slug ? market : null);

        public Task<EventSummaryDto?> GetEventAsync(Guid eventId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EventSummaryDto?>(market.EventId == eventId
                ? new EventSummaryDto(eventId, Guid.NewGuid(), "event-slug", "Event title", null, null, null,
                    MarketGrouping.MutuallyExclusive, "series:key", [market])
                : null);
    }

    private sealed class StaticReferenceHistoryQueryService(ReferenceHistoryDto history) : IReferenceHistoryQueryService
    {
        public Task<ReferenceHistoryDto?> GetAsync(
            Guid marketId,
            string interval,
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ReferenceHistoryDto?>(history.MarketId == marketId ? history : null);
    }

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
