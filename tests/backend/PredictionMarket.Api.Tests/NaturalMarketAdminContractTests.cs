using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class NaturalMarketAdminContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly DateTimeOffset Now = new(2026, 4, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodStart = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpectedResolution = PeriodEnd.AddHours(12);
    private static readonly DateTimeOffset LocalDayStart = new(2026, 8, 4, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LocalDayEnd = new(2026, 8, 5, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly TargetDate = new(2026, 8, 5);

    private readonly WebApplicationFactory<Program> _factory;
    public NaturalMarketAdminContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task The_earthquake_read_model_exposes_both_questions_and_the_early_determination()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync();
        occurrence.RecordConditionMet(NaturalEarthquakeMarketKind.MaximumMagnitude, PeriodStart.AddDays(4),
            "us7000abcd", Now);
        occurrence.RecordFinalObservation(7.4m, 11, "https://earthquake.usgs.gov/fdsnws",
            "https://earthquake.usgs.gov/fdsnws#verify", Now);
        occurrence.MarkResolved(true, true, """{"family":"earthquake"}""", Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var payload = await AdminReadEndpoints.LoadNaturalEarthquakesAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var row = json.RootElement.GetProperty("Occurrences").EnumerateArray().Single();

        Assert.Equal("usgs", row.GetProperty("Provider").GetString());
        Assert.Equal("JP", row.GetProperty("CountryCode").GetString());
        Assert.Equal(PeriodStart, row.GetProperty("PeriodStart").GetDateTimeOffset());
        Assert.Equal(PeriodEnd, row.GetProperty("PeriodEnd").GetDateTimeOffset());
        Assert.Equal(7, row.GetProperty("CalculatedMagnitude").GetInt32());
        Assert.Equal(8, row.GetProperty("CalculatedCount").GetInt32());
        Assert.Equal(3.0m, row.GetProperty("MinimumMagnitude").GetDecimal());
        Assert.Equal(4_167, row.GetProperty("MagnitudeRawProbabilityBps").GetInt32());
        Assert.Equal(4_167, row.GetProperty("MagnitudeBaseProbabilityBps").GetInt32());
        Assert.Equal("History", row.GetProperty("MagnitudeThresholdSource").GetString());
        Assert.Equal("History", row.GetProperty("CountThresholdSource").GetString());
        Assert.Equal(24, row.GetProperty("HistoryMonths").GetInt32());
        Assert.Equal("natural-earth-10m-v1", row.GetProperty("GeoVersion").GetString());
        Assert.Equal("Resolved", row.GetProperty("Status").GetString());
        Assert.Equal(seeded.EventId, row.GetProperty("PredictionEventId").GetGuid());
        Assert.Equal(PeriodStart.AddDays(4), row.GetProperty("MagnitudeConditionMetAt").GetDateTimeOffset());
        Assert.Equal("us7000abcd", row.GetProperty("MagnitudeTriggerEventId").GetString());
        Assert.Equal(7.4m, row.GetProperty("ObservedMaximumMagnitude").GetDecimal());
        Assert.Equal(11, row.GetProperty("ObservedCount").GetInt32());
        Assert.True(row.GetProperty("MagnitudeResult").GetBoolean());
        Assert.True(row.GetProperty("CountResult").GetBoolean());
        Assert.Equal(1, json.RootElement.GetProperty("ObservationCount").GetInt32());
        Assert.Equal("usgs", json.RootElement.GetProperty("Ingestion").EnumerateArray().Single()
            .GetProperty("Provider").GetString());
    }

    [Fact]
    public async Task The_weather_read_model_keeps_the_fallback_code_separate_from_the_provider_diagnostic()
    {
        await using var db = CreateDb();
        await SeedWeatherAsync(db, NaturalProbabilitySource.Fallback, NaturalFallbackReason.EnsembleUnavailable,
            "Ensemble endpoint returned HTTP 503 after 3 attempts.");

        var payload = await AdminReadEndpoints.LoadNaturalWeatherAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var row = json.RootElement.GetProperty("Occurrences").EnumerateArray().Single();

        Assert.Equal("openmeteo", row.GetProperty("Provider").GetString());
        Assert.Equal("tokyo", row.GetProperty("CityCode").GetString());
        Assert.Equal("2026-08-05", row.GetProperty("TargetDate").GetString());
        Assert.Equal("Asia/Tokyo", row.GetProperty("TimeZoneId").GetString());
        Assert.Equal(LocalDayStart, row.GetProperty("LocalDayStart").GetDateTimeOffset());
        Assert.Equal(LocalDayEnd, row.GetProperty("LocalDayEnd").GetDateTimeOffset());
        Assert.Equal(34, row.GetProperty("MaximumThresholdCelsius").GetInt32());
        Assert.Equal(26, row.GetProperty("MinimumThresholdCelsius").GetInt32());
        Assert.Equal(33.6m, row.GetProperty("ForecastMaximumCelsius").GetDecimal());
        Assert.Equal("Fallback", row.GetProperty("ProbabilitySource").GetString());
        Assert.Equal("EnsembleUnavailable", row.GetProperty("FallbackReason").GetString());
        Assert.Equal("Ensemble endpoint returned HTTP 503 after 3 attempts.",
            row.GetProperty("FallbackDetail").GetString());
        Assert.Equal(0, row.GetProperty("EnsembleMembers").GetInt32());
        Assert.Equal("MarketsCreated", row.GetProperty("Status").GetString());
    }

    [Fact]
    public async Task The_status_filter_selects_only_matching_occurrences()
    {
        await using var db = CreateDb();
        await SeedEarthquakeAsync(db);
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync();
        occurrence.MarkStalled(Now);
        await db.SaveChangesAsync();

        var stalled = await AdminReadEndpoints.LoadNaturalEarthquakesAsync(
            db, NaturalOccurrenceStatus.Stalled, 100, CancellationToken.None);
        var resolved = await AdminReadEndpoints.LoadNaturalEarthquakesAsync(
            db, NaturalOccurrenceStatus.Resolved, 100, CancellationToken.None);

        using var stalledJson = JsonDocument.Parse(JsonSerializer.Serialize(stalled));
        using var resolvedJson = JsonDocument.Parse(JsonSerializer.Serialize(resolved));
        Assert.Single(stalledJson.RootElement.GetProperty("Occurrences").EnumerateArray());
        Assert.Empty(resolvedJson.RootElement.GetProperty("Occurrences").EnumerateArray());
    }

    [Fact]
    public async Task The_config_read_model_reports_coverage_and_the_running_boundary_dataset()
    {
        await using var db = CreateDb();
        await SeedEarthquakeAsync(db);
        await SeedWeatherAsync(db);

        var payload = await AdminReadEndpoints.LoadNaturalConfigAsync(db, NaturalCountryLocator.Shared,
            CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));

        Assert.Equal(NaturalCountryLocator.Shared.GeoVersion, json.RootElement.GetProperty("GeoVersion").GetString());
        var country = json.RootElement.GetProperty("Countries").EnumerateArray().Single();
        Assert.Equal("JP", country.GetProperty("Code").GetString());
        Assert.Equal("Japan", country.GetProperty("NameEn").GetString());
        Assert.Equal("Япония", country.GetProperty("NameRu").GetString());
        Assert.True(country.GetProperty("IsActive").GetBoolean());
        Assert.False(country.TryGetProperty("LocativePhraseRu", out _));
        var city = json.RootElement.GetProperty("Cities").EnumerateArray().Single();
        Assert.Equal("tokyo", city.GetProperty("Code").GetString());
        Assert.Equal("Tokyo", city.GetProperty("CityNameEn").GetString());
        Assert.Equal("Japan", city.GetProperty("CountryNameEn").GetString());
        Assert.Equal("Asia/Tokyo", city.GetProperty("TimeZoneId").GetString());
    }

    [Fact]
    public async Task The_jobs_snapshot_reports_both_natural_families()
    {
        await using var db = CreateDb();
        await SeedEarthquakeAsync(db);
        await SeedWeatherAsync(db, NaturalProbabilitySource.Fallback, NaturalFallbackReason.EnsembleInsufficientMembers,
            "only 2 valid ensemble member(s) were returned, below the required 10");
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync();
        occurrence.MarkStalled(Now);
        await db.SaveChangesAsync();

        Assert.Equal("paused", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, new ConfigurationBuilder().Build(), CancellationToken.None), "natural-earthquake"));
        Assert.Equal("paused", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, new ConfigurationBuilder().Build(), CancellationToken.None), "natural-weather"));

        var enabled = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["NaturalEarthquake:Enabled"] = "true",
                ["NaturalWeather:Enabled"] = "true"
            })
            .Build();
        var jobs = await AdminReadEndpoints.LoadJobsAsync(db, Now, enabled, CancellationToken.None);
        Assert.Equal("warning", JobStatus(jobs, "natural-earthquake"));
        Assert.Equal("warning", JobStatus(jobs, "natural-weather"));
        Assert.Equal(1, JobInt(jobs, "natural-earthquake", "Failed"));
        Assert.Equal(1, JobInt(jobs, "natural-weather", "Failed"));
    }

    [Theory]
    [InlineData(MarketTemplate.NaturalEarthquake)]
    [InlineData(MarketTemplate.NaturalWeather)]
    public async Task Generic_admin_market_creation_cannot_create_an_orphan_natural_template(MarketTemplate template)
    {
        await using var db = CreateDb();
        var beforeMarkets = await db.Markets.CountAsync();

        var result = AdminEndpoints.GuardNaturalMarketCreation(template);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("natural_market_automation_only", json.RootElement.GetProperty("error").GetString());
        Assert.Equal(beforeMarkets, await db.Markets.CountAsync());
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("open")]
    [InlineData("suspend")]
    [InlineData("resume")]
    [InlineData("close")]
    public async Task Per_market_lifecycle_actions_are_rejected_before_mutating_a_natural_market(string action)
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        var beforeStatuses = await db.Markets.AsNoTracking().OrderBy(candidate => candidate.Id)
            .Select(candidate => new { candidate.Id, candidate.Status }).ToListAsync();

        var result = await AdminEndpoints.GuardNaturalMarketLifecycleAsync(
            seeded.MagnitudeMarketId, action, db, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("natural_market_lifecycle_automation_only", json.RootElement.GetProperty("error").GetString());
        db.ChangeTracker.Clear();
        Assert.Equal(beforeStatuses, await db.Markets.AsNoTracking().OrderBy(candidate => candidate.Id)
            .Select(candidate => new { candidate.Id, candidate.Status }).ToListAsync());
    }

    [Fact]
    public async Task A_single_natural_market_cannot_be_resolved_by_hand()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes)
            .SingleAsync(x => x.Id == seeded.MagnitudeMarketId);
        market = await CloseAsync(db, market.Id);

        var result = await AdminEndpoints.PreviewResolutionAsync(market.Id,
            new ResolutionPreviewRequest(market.Outcomes[0].Id, false, "{}", null),
            db, Guid.NewGuid(), ExpectedResolution.AddMinutes(1), CancellationToken.None);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("natural_market_resolution_automation_only", json.RootElement.GetProperty("error").GetString());
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Natural_markets_do_not_enter_the_manual_resolution_queue()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        await CloseAsync(db, seeded.MagnitudeMarketId);
        await CloseAsync(db, seeded.CountMarketId);

        var candidates = await AdminReadEndpoints.LoadResolutionCandidatesAsync(
            db, ExpectedResolution.AddMinutes(1), 100, CancellationToken.None);

        Assert.DoesNotContain(candidates, candidate =>
        {
            var id = candidate.GetType().GetProperty("MarketId")?.GetValue(candidate)?.ToString();
            return id == seeded.MagnitudeMarketId.ToString() || id == seeded.CountMarketId.ToString();
        });
    }

    [Fact]
    public async Task A_stalled_earthquake_occurrence_is_previewed_and_confirmed_as_one_group()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        await CloseAsync(db, seeded.MagnitudeMarketId);
        await CloseAsync(db, seeded.CountMarketId);
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync();
        occurrence.MarkStalled(Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var proposingAdminId = Guid.NewGuid();
        var confirmingAdminId = Guid.NewGuid();
        var due = ExpectedResolution.AddMinutes(1);

        var preview = await NaturalOccurrenceAdminEndpoints.PreviewEarthquakeAsync(occurrence.Id,
            new NaturalEarthquakeResolutionPreviewRequest(true, false, "Каталог противоречит опубликованному условию",
                "{\"note\":\"operator\"}", "https://earthquake.usgs.gov/fdsnws", 6.4m, 7),
            db, proposingAdminId, due, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(preview).StatusCode);
        var resolutions = await db.MarketResolutions.AsNoTracking().OrderBy(x => x.MarketId).ToListAsync();
        Assert.Equal(2, resolutions.Count);
        Assert.All(resolutions, resolution => Assert.Equal(ResolutionStatus.Proposed, resolution.Status));
        Assert.Contains("AdminIntervention", resolutions[0].EvidenceJson, StringComparison.Ordinal);
        Assert.Equal(NaturalOccurrenceStatus.Stalled,
            (await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync()).Status);

        var selfConfirm = await NaturalOccurrenceAdminEndpoints.ConfirmEarthquakeAsync(occurrence.Id, db,
            proposingAdminId, due, CancellationToken.None);
        using var selfJson = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(selfConfirm)));
        Assert.Equal("second_admin_required", selfJson.RootElement.GetProperty("error").GetString());

        var confirm = await NaturalOccurrenceAdminEndpoints.ConfirmEarthquakeAsync(occurrence.Id, db,
            confirmingAdminId, due, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(confirm).StatusCode);
        Assert.All(await db.MarketResolutions.AsNoTracking().ToListAsync(),
            resolution => Assert.Equal(ResolutionStatus.Confirmed, resolution.Status));
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
        var resolved = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalOccurrenceStatus.Resolved, resolved.Status);
        Assert.True(resolved.MagnitudeResult);
        Assert.False(resolved.CountResult);
        Assert.Equal(6.4m, resolved.ObservedMaximumMagnitude);
        Assert.Equal(7, resolved.ObservedCount);

        var again = await NaturalOccurrenceAdminEndpoints.ConfirmEarthquakeAsync(occurrence.Id, db,
            confirmingAdminId, due, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(again).StatusCode);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking()
            .SingleAsync(x => x.Id == seeded.MagnitudeMarketId)).Status);
    }

    [Fact]
    public async Task A_stalled_earthquake_without_observations_rejects_an_empty_preview()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        await CloseAsync(db, seeded.MagnitudeMarketId);
        await CloseAsync(db, seeded.CountMarketId);
        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync();
        occurrence.MarkStalled(Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await NaturalOccurrenceAdminEndpoints.PreviewEarthquakeAsync(occurrence.Id,
            new NaturalEarthquakeResolutionPreviewRequest(true, true, "Наблюдение ещё не введено", "{}",
                "https://earthquake.usgs.gov/fdsnws", null, null),
            db, Guid.NewGuid(), ExpectedResolution.AddMinutes(1), CancellationToken.None);

        Assert.Equal(StatusCodes.Status400BadRequest,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        Assert.Equal("natural_observation_required",
            JsonSerializer.SerializeToElement(value).GetProperty("error").GetString());
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Null((await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync()).ObservedMaximumMagnitude);
    }

    [Fact]
    public async Task A_non_stalled_earthquake_occurrence_cannot_be_resolved_by_hand()
    {
        await using var db = CreateDb();
        var seeded = await SeedEarthquakeAsync(db);
        await CloseAsync(db, seeded.MagnitudeMarketId);
        await CloseAsync(db, seeded.CountMarketId);
        var occurrenceId = await db.NaturalEarthquakeOccurrences.Select(x => x.Id).SingleAsync();

        var result = await NaturalOccurrenceAdminEndpoints.PreviewEarthquakeAsync(occurrenceId,
            new NaturalEarthquakeResolutionPreviewRequest(true, true, "Попытка обойти автоматику", "{}",
                "https://earthquake.usgs.gov/fdsnws", 7.1m, 9),
            db, Guid.NewGuid(), ExpectedResolution.AddMinutes(1), CancellationToken.None);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("natural_occurrence_not_stalled", json.RootElement.GetProperty("error").GetString());
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_stalled_weather_occurrence_is_previewed_and_confirmed_as_one_group()
    {
        await using var db = CreateDb();
        var seeded = await SeedWeatherAsync(db);
        await CloseAsync(db, seeded.MaximumMarketId);
        await CloseAsync(db, seeded.MinimumMarketId);
        var occurrence = await db.NaturalWeatherOccurrences.SingleAsync();
        occurrence.MarkStalled(Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var due = LocalDayEnd.AddHours(6);

        var preview = await NaturalOccurrenceAdminEndpoints.PreviewWeatherAsync(occurrence.Id,
            new NaturalWeatherResolutionPreviewRequest(true, false, "Источник не подтвердил фактические значения",
                "{}", "https://api.open-meteo.com/v1/forecast", 35.2m, 24.8m),
            db, Guid.NewGuid(), due, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(preview).StatusCode);

        var confirm = await NaturalOccurrenceAdminEndpoints.ConfirmWeatherAsync(occurrence.Id, db, Guid.NewGuid(),
            due, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(confirm).StatusCode);

        var resolved = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalOccurrenceStatus.Resolved, resolved.Status);
        Assert.True(resolved.MaximumResult);
        Assert.False(resolved.MinimumResult);
        Assert.Equal(35.2m, resolved.ActualMaximumCelsius);
        Assert.Equal(24.8m, resolved.ActualMinimumCelsius);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
    }

    [Fact]
    public async Task The_public_market_payload_serialises_the_earthquake_facts_a_client_localises_from()
    {
        var databaseName = $"natural-eq-public-{Guid.NewGuid():N}";
        using var factory = WithDatabase(databaseName);
        Guid marketId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            marketId = (await SeedEarthquakeAsync(db)).MagnitudeMarketId;
        }

        using var client = factory.CreateClient();
        var response = await client.GetAsync($"/api/markets/{marketId}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var facts = json.RootElement.GetProperty("naturalEarthquake");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("NaturalEarthquake", json.RootElement.GetProperty("template").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("naturalWeather").ValueKind);
        Assert.Equal("MaximumMagnitude", facts.GetProperty("kind").GetString());
        Assert.Equal("JP", facts.GetProperty("countryCode").GetString());
        Assert.Equal("Japan", facts.GetProperty("countryNameEn").GetString());
        Assert.Equal("Япония", facts.GetProperty("countryNameRu").GetString());
        Assert.Equal("в Японии", facts.GetProperty("countryLocativeRu").GetString());
        Assert.Equal(7, facts.GetProperty("threshold").GetInt32());
        Assert.Equal(3.0m, facts.GetProperty("minimumMagnitude").GetDecimal());
        Assert.Equal(4_167, facts.GetProperty("rawProbabilityBps").GetInt32());
        Assert.Equal("History", facts.GetProperty("thresholdSource").GetString());
        Assert.Equal("natural-earth-10m-v1", facts.GetProperty("geoVersion").GetString());
        Assert.Equal(JsonValueKind.Null, facts.GetProperty("conditionMetAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, facts.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task The_public_market_payload_serialises_the_weather_facts_including_the_reported_local_day()
    {
        var databaseName = $"natural-wx-public-{Guid.NewGuid():N}";
        using var factory = WithDatabase(databaseName);
        Guid marketId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            marketId = (await SeedWeatherAsync(db)).MaximumMarketId;
        }

        using var client = factory.CreateClient();
        var response = await client.GetAsync($"/api/markets/{marketId}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var facts = json.RootElement.GetProperty("naturalWeather");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("NaturalWeather", json.RootElement.GetProperty("template").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("naturalEarthquake").ValueKind);
        Assert.Equal("MaximumTemperature", facts.GetProperty("kind").GetString());
        Assert.Equal("tokyo", facts.GetProperty("cityCode").GetString());
        Assert.Equal("Tokyo", facts.GetProperty("cityNameEn").GetString());
        Assert.Equal("в Токио", facts.GetProperty("cityLocativeRu").GetString());
        Assert.Equal("JP", facts.GetProperty("countryCode").GetString());
        Assert.Equal("Japan", facts.GetProperty("countryNameEn").GetString());
        Assert.Equal("Япония", facts.GetProperty("countryNameRu").GetString());
        Assert.Equal("2026-08-05", facts.GetProperty("targetDate").GetString());
        Assert.Equal("Asia/Tokyo", facts.GetProperty("timeZoneId").GetString());
        Assert.Equal(LocalDayStart, facts.GetProperty("localDayStart").GetDateTimeOffset());
        Assert.Equal(LocalDayEnd, facts.GetProperty("localDayEnd").GetDateTimeOffset());
        Assert.Equal(34, facts.GetProperty("thresholdCelsius").GetInt32());
        Assert.Equal(33.6m, facts.GetProperty("forecastCelsius").GetDecimal());
        Assert.Equal("Ensemble", facts.GetProperty("probabilitySource").GetString());
        Assert.Equal("None", facts.GetProperty("fallbackReason").GetString());
        Assert.Equal(JsonValueKind.Null, facts.GetProperty("fallbackDetail").ValueKind);
        Assert.Equal(31, facts.GetProperty("ensembleMembers").GetInt32());
        Assert.Equal("gfs_seamless", facts.GetProperty("ensembleModel").GetString());
    }

    private static async Task<EarthquakeSeed> SeedEarthquakeAsync(PredictionMarketDbContext db)
    {
        var category = Category.Create("natural", "Природа");
        var predictionEvent = PredictionEvent.Create(category.Id, "natural-eq-usgs-jp-202604",
            "Землетрясения в Японии — апрель 2026", null, Now);
        predictionEvent.ConfigureGrouping(MarketGrouping.Independent, "natural-earthquake:usgs:JP", Now);
        var country = NaturalEarthquakeCountry.Create("JP", "Japan", "Япония", "в Японии", true, 1, Now);
        var occurrence = NaturalEarthquakeOccurrence.Create("usgs", "JP", PeriodStart, PeriodEnd, 7, 8, 4_167, 4_167,
            4_167, 4_167, NaturalThresholdSource.History, NaturalThresholdSource.History, PeriodStart.AddMonths(-24),
            PeriodStart, 24, 3.0m, "natural-earth-10m-v1", "[6.4]", "[8]", Now);
        occurrence.AttachMarketGroup(predictionEvent.Id, Now);
        var magnitude = OpenNaturalMarket(predictionEvent.Id, "natural-eq-usgs-jp-202604-magnitude",
            MarketTemplate.NaturalEarthquake, "usgs", "JP-202604", PeriodEnd, ExpectedResolution);
        var count = OpenNaturalMarket(predictionEvent.Id, "natural-eq-usgs-jp-202604-count",
            MarketTemplate.NaturalEarthquake, "usgs", "JP-202604", PeriodEnd, ExpectedResolution);
        var ledger = NaturalEarthquakeIngestion.Create("usgs", PeriodStart.AddMonths(-1), PeriodStart, 3.0m,
            "natural-earth-10m-v1", Now);
        ledger.RecordSuccess(1, Now);
        db.AddRange(category, predictionEvent, country, occurrence, magnitude, count,
            NaturalEarthquakeMarket.Create(occurrence.Id, magnitude.Id, NaturalEarthquakeMarketKind.MaximumMagnitude, Now),
            NaturalEarthquakeMarket.Create(occurrence.Id, count.Id, NaturalEarthquakeMarketKind.EarthquakeCount, Now),
            ledger,
            NaturalEarthquakeObservation.Create("usgs", "us7000hist", "JP", PeriodStart.AddMonths(-1).AddDays(2), 6.4m,
                35.6895m, 139.69171m, 10m, "Tokyo", Now.AddDays(-20), "natural-earth-10m-v1", Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new EarthquakeSeed(predictionEvent.Id, magnitude.Id, count.Id);
    }

    private static async Task<WeatherSeed> SeedWeatherAsync(
        PredictionMarketDbContext db,
        NaturalProbabilitySource probabilitySource = NaturalProbabilitySource.Ensemble,
        NaturalFallbackReason fallbackReason = NaturalFallbackReason.None,
        string? fallbackDetail = null)
    {
        var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == "natural")
            ?? Category.Create("natural", "Природа");
        if (db.Entry(category).State == EntityState.Detached) db.Categories.Add(category);
        var predictionEvent = PredictionEvent.Create(category.Id, "natural-wx-openmeteo-tokyo-20260805",
            "Температура в Токио — 5 августа 2026", null, Now);
        predictionEvent.ConfigureGrouping(MarketGrouping.Independent, "natural-weather:openmeteo:tokyo", Now);
        var city = NaturalWeatherCity.Create("tokyo", "Tokyo", "Токио", "в Токио", "Japan", "Япония", "JP", 1850147,
            35.6895m, 139.69171m, 40m, "Asia/Tokyo", true, 1, Now);
        var occurrence = NaturalWeatherOccurrence.Create("openmeteo", "tokyo", TargetDate, "Asia/Tokyo", LocalDayStart,
            LocalDayEnd, 35.6895m, 139.69171m, 40m, "celsius", "land", "gfs_seamless", 33.6m, 25.8m, 34, 26,
            probabilitySource == NaturalProbabilitySource.Ensemble ? 5_806 : 5_000,
            probabilitySource == NaturalProbabilitySource.Ensemble ? 5_806 : 5_000,
            probabilitySource == NaturalProbabilitySource.Ensemble ? 3_910 : 5_000,
            probabilitySource == NaturalProbabilitySource.Ensemble ? 3_910 : 5_000,
            probabilitySource, fallbackReason, fallbackDetail,
            probabilitySource == NaturalProbabilitySource.Ensemble ? 31 : 0,
            "https://api.open-meteo.com/v1/forecast",
            probabilitySource == NaturalProbabilitySource.Ensemble
                ? "https://ensemble-api.open-meteo.com/v1/ensemble"
                : null,
            Now);
        occurrence.AttachMarketGroup(predictionEvent.Id, Now);
        var tradingClosesAt = LocalDayStart.AddMinutes(-5);
        var maximum = OpenNaturalMarket(predictionEvent.Id, "natural-wx-openmeteo-tokyo-20260805-max",
            MarketTemplate.NaturalWeather, "openmeteo", "tokyo-20260805", LocalDayEnd, LocalDayEnd.AddHours(6),
            tradingClosesAt);
        var minimum = OpenNaturalMarket(predictionEvent.Id, "natural-wx-openmeteo-tokyo-20260805-min",
            MarketTemplate.NaturalWeather, "openmeteo", "tokyo-20260805", LocalDayEnd, LocalDayEnd.AddHours(6),
            tradingClosesAt);
        db.AddRange(predictionEvent, city, occurrence, maximum, minimum,
            NaturalWeatherMarket.Create(occurrence.Id, maximum.Id, NaturalWeatherMarketKind.MaximumTemperature, Now),
            NaturalWeatherMarket.Create(occurrence.Id, minimum.Id, NaturalWeatherMarketKind.MinimumTemperature, Now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new WeatherSeed(predictionEvent.Id, maximum.Id, minimum.Id);
    }

    private static Market OpenNaturalMarket(Guid eventId, string slug, MarketTemplate template, string provider,
        string occurrenceKey, DateTimeOffset closesAt, DateTimeOffset expectedResolutionAt,
        DateTimeOffset? tradingClosesAt = null)
    {
        var market = Market.Create(eventId, slug, slug, "Rules", template, Now, closesAt, Now, tradingClosesAt);
        if (template == MarketTemplate.NaturalEarthquake)
            market.ConfigureNaturalEarthquake(provider, occurrenceKey, expectedResolutionAt);
        else
            market.ConfigureNaturalWeather(provider, occurrenceKey, expectedResolutionAt);
        market.AddOutcome("yes", "Да", 5_000, 0);
        market.AddOutcome("no", "Нет", 5_000, 1);
        market.Open(Now);
        return market;
    }

    private static async Task<Market> CloseAsync(PredictionMarketDbContext db, Guid marketId)
    {
        var market = await db.Markets.Include(x => x.Outcomes).SingleAsync(x => x.Id == marketId);
        market.BeginClosing(Now);
        market.CompleteClosing(Now);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == marketId);
    }

    private static object ConflictValue(IResult result)
    {
        var value = result.GetType().GetProperty("Value")?.GetValue(result);
        return value ?? throw new InvalidOperationException($"Expected a conflict payload but got {result.GetType().Name}.");
    }

    private static object Job(IReadOnlyList<object> jobs, string id) => Assert.Single(jobs,
        job => job.GetType().GetProperty("Id")?.GetValue(job) as string == id);

    private static string JobStatus(IReadOnlyList<object> jobs, string id) =>
        Assert.IsType<string>(Job(jobs, id).GetType().GetProperty("Status")!.GetValue(Job(jobs, id)));

    private static int JobInt(IReadOnlyList<object> jobs, string id, string property) =>
        Assert.IsType<int>(Job(jobs, id).GetType().GetProperty(property)!.GetValue(Job(jobs, id)));

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"natural-admin-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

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

    private sealed record EarthquakeSeed(Guid EventId, Guid MagnitudeMarketId, Guid CountMarketId);
    private sealed record WeatherSeed(Guid EventId, Guid MaximumMarketId, Guid MinimumMarketId);
}
