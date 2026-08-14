using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class EconomicCalendarAdminContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_admin_calendar_read_model_exposes_the_traded_basis_and_the_three_variant_markets()
    {
        await using var db = CreateDb();
        var seeded = await SeedResolvedReleaseAsync(db);

        var payload = await AdminReadEndpoints.LoadEconomicCalendarAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var release = json.RootElement.GetProperty("Releases").EnumerateArray().Single();

        Assert.Equal("forexfactory", release.GetProperty("Provider").GetString());
        Assert.Equal("148387", release.GetProperty("ExternalId").GetString());
        Assert.Equal("PPI m/m", release.GetProperty("EventName").GetString());
        Assert.Equal("US", release.GetProperty("Country").GetString());
        Assert.Equal("USD", release.GetProperty("Currency").GetString());
        Assert.Equal("Other", release.GetProperty("EventType").GetString());
        Assert.Equal("High", release.GetProperty("Impact").GetString());
        Assert.Equal(Publish, release.GetProperty("PublishTime").GetDateTimeOffset());
        Assert.Equal("Resolved", release.GetProperty("Status").GetString());
        Assert.Equal("Up", release.GetProperty("Result").GetString());

        // Raw and normalised values travel together so the UI can display one and compare the other.
        Assert.Equal("-0.3%", release.GetProperty("ForecastValueRaw").GetString());
        Assert.Equal(-0.3m, release.GetProperty("ForecastValueNum").GetDecimal());
        Assert.Equal("-0.4%", release.GetProperty("PreviousValueRaw").GetString());
        Assert.Equal(-0.4m, release.GetProperty("PreviousValueNum").GetDecimal());
        Assert.Equal("0.0%", release.GetProperty("ActualValueRaw").GetString());
        Assert.Equal(0m, release.GetProperty("ActualValueNum").GetDecimal());
        Assert.Equal("-0.1%", release.GetProperty("ObservedPreviousValueRaw").GetString());
        Assert.Equal(-0.1m, release.GetProperty("ObservedPreviousValueNum").GetDecimal());
        Assert.Equal(0.05m, release.GetProperty("EpsilonUsed").GetDecimal());
        Assert.Equal("https://calendar.test/day", release.GetProperty("SourceUrl").GetString());
        Assert.Equal("https://calendar.test/day#verify", release.GetProperty("VerificationSourceUrl").GetString());
        Assert.Equal(seeded.PredictionEventId, release.GetProperty("PredictionEventId").GetGuid());
        Assert.Contains("previous value revised", release.GetProperty("ProviderDriftNote").GetString()!, StringComparison.Ordinal);

        var markets = release.GetProperty("Markets").EnumerateArray().ToArray();
        Assert.Equal(3, markets.Length);
        Assert.Equal(["Decrease", "Increase", "Unchanged"], markets.Select(market => market.GetProperty("Variant").GetString()));
        Assert.All(markets, market =>
        {
            Assert.Equal(Publish.AddMinutes(-5), market.GetProperty("ClosesAt").GetDateTimeOffset());
            Assert.Equal(Publish, market.GetProperty("ExpectedResolutionAt").GetDateTimeOffset());
            Assert.StartsWith("econ-forexfactory-148387-", market.GetProperty("Slug").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_release_stored_without_markets_reports_why_it_was_skipped()
    {
        await using var db = CreateDb();
        var release = EconomicRelease.Create("forexfactory", "999", "Trade Balance", EconomicReleaseCountry.GB, "GBP",
            EconomicReleaseEventType.Other, Publish, Now);
        release.ApplyCalendarReading("Trade Balance", EconomicReleaseEventType.Other, Publish, null, null, "-1B", -1_000_000_000m, Now);
        release.RecordSkipReason("Forecast value is missing or not numeric.", Now);
        db.EconomicReleases.Add(release);
        await db.SaveChangesAsync();

        var payload = await AdminReadEndpoints.LoadEconomicCalendarAsync(db, EconomicReleaseStatus.Discovered, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var stored = json.RootElement.GetProperty("Releases").EnumerateArray().Single();

        Assert.Equal("Discovered", stored.GetProperty("Status").GetString());
        Assert.Equal("Forecast value is missing or not numeric.", stored.GetProperty("SkipReason").GetString());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("ProviderDriftNote").ValueKind);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("PredictionEventId").ValueKind);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("ForecastValueRaw").ValueKind);
        Assert.Empty(stored.GetProperty("Markets").EnumerateArray());
    }

    [Fact]
    public async Task The_status_filter_selects_only_matching_releases()
    {
        await using var db = CreateDb();
        await SeedResolvedReleaseAsync(db);

        var resolved = await AdminReadEndpoints.LoadEconomicCalendarAsync(db, EconomicReleaseStatus.Resolved, 100, CancellationToken.None);
        var stalled = await AdminReadEndpoints.LoadEconomicCalendarAsync(db, EconomicReleaseStatus.Stalled, 100, CancellationToken.None);

        using var resolvedJson = JsonDocument.Parse(JsonSerializer.Serialize(resolved));
        using var stalledJson = JsonDocument.Parse(JsonSerializer.Serialize(stalled));
        Assert.Single(resolvedJson.RootElement.GetProperty("Releases").EnumerateArray());
        Assert.Empty(stalledJson.RootElement.GetProperty("Releases").EnumerateArray());
    }

    [Fact]
    public async Task The_sync_state_of_each_provider_is_reported()
    {
        await using var db = CreateDb();
        var epoch = new DateTimeOffset(2026, 8, 10, 5, 0, 0, TimeSpan.Zero);
        var state = EconomicCalendarSyncState.Create("forexfactory", Now);
        state.RecordSuccess(epoch, Now);
        db.EconomicCalendarSyncStates.Add(state);
        await db.SaveChangesAsync();

        var payload = await AdminReadEndpoints.LoadEconomicCalendarAsync(db, null, 100, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var sync = json.RootElement.GetProperty("Sync").EnumerateArray().Single();

        Assert.Equal("forexfactory", sync.GetProperty("Provider").GetString());
        Assert.Equal(epoch, sync.GetProperty("CompletedEpoch").GetDateTimeOffset());
        Assert.Equal(0, sync.GetProperty("Attempts").GetInt32());
        Assert.Equal(JsonValueKind.Null, sync.GetProperty("LastError").ValueKind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_single_variant_market_cannot_be_resolved_by_hand(bool asVoid)
    {
        await using var db = CreateDb();
        var seeded = await SeedResolvedReleaseAsync(db);
        var link = await db.EconomicReleaseMarkets.AsNoTracking().FirstAsync(x => x.ReleaseId == seeded.ReleaseId);
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleAsync(x => x.Id == link.MarketId);
        await CloseAsync(db, market.Id);

        var result = await AdminEndpoints.PreviewResolutionAsync(market.Id,
            new ResolutionPreviewRequest(asVoid ? null : market.Outcomes[0].Id, asVoid, "{}", null),
            db, Guid.NewGuid(), Publish.AddMinutes(1), CancellationToken.None);

        // Resolving one variant by hand would settle it while its siblings stay closed.
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("economic_release_group_resolution_required", json.RootElement.GetProperty("error").GetString());
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("open")]
    [InlineData("suspend")]
    [InlineData("resume")]
    [InlineData("close")]
    public async Task Per_market_lifecycle_actions_are_rejected_before_mutating_an_economic_release_group(
        string action)
    {
        await using var db = CreateDb();
        var seeded = await SeedResolvedReleaseAsync(db);
        var link = await db.EconomicReleaseMarkets.AsNoTracking()
            .FirstAsync(candidate => candidate.ReleaseId == seeded.ReleaseId);
        var market = await db.Markets.AsNoTracking().Include(candidate => candidate.Outcomes)
            .SingleAsync(candidate => candidate.Id == link.MarketId);
        var order = Order.Create(Guid.NewGuid(), market.Id, market.Outcomes[0].Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1, Now.AddMinutes(1));
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var beforeStatuses = await db.Markets.AsNoTracking().OrderBy(candidate => candidate.Id)
            .Select(candidate => new { candidate.Id, candidate.Status }).ToListAsync();
        var beforeOutboxCount = await db.OutboxMessages.CountAsync();

        var result = await AdminEndpoints.GuardEconomicReleaseLifecycleAsync(
            market.Id, action, db, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("economic_release_group_lifecycle_required",
            json.RootElement.GetProperty("error").GetString());
        db.ChangeTracker.Clear();
        Assert.Equal(beforeStatuses, await db.Markets.AsNoTracking().OrderBy(candidate => candidate.Id)
            .Select(candidate => new { candidate.Id, candidate.Status }).ToListAsync());
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(beforeOutboxCount, await db.OutboxMessages.CountAsync());
    }

    [Theory]
    [InlineData("suspend")]
    [InlineData("resume")]
    public async Task Halt_rechecks_economic_release_containment_under_the_market_lock(string action)
    {
        await using var db = CreateDb();
        var seeded = await SeedResolvedReleaseAsync(db);
        var link = await db.EconomicReleaseMarkets.AsNoTracking()
            .FirstAsync(candidate => candidate.ReleaseId == seeded.ReleaseId);
        var beforeStatus = await db.Markets.AsNoTracking()
            .Where(candidate => candidate.Id == link.MarketId)
            .Select(candidate => candidate.Status)
            .SingleAsync();
        var beforeOutboxCount = await db.OutboxMessages.CountAsync();

        var result = await AdminEndpoints.ApplyMarketHaltAsync(
            link.MarketId, action, Guid.NewGuid(), "Linked economic halt must stay blocked",
            db, TimeProvider.System, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("economic_release_group_lifecycle_required",
            json.RootElement.GetProperty("error").GetString());
        db.ChangeTracker.Clear();
        Assert.Equal(beforeStatus, await db.Markets.AsNoTracking()
            .Where(candidate => candidate.Id == link.MarketId)
            .Select(candidate => candidate.Status)
            .SingleAsync());
        Assert.Equal(beforeOutboxCount, await db.OutboxMessages.CountAsync());
    }

    [Fact]
    public async Task Generic_admin_market_creation_cannot_create_an_orphan_economic_release_template()
    {
        await using var db = CreateDb();
        var category = Category.Create("economy", "Экономика");
        var predictionEvent = PredictionEvent.Create(
            category.Id, "manual-economic-release", "Manual economic release", null, Now);
        db.AddRange(category, predictionEvent);
        await db.SaveChangesAsync();
        var beforeEvents = await db.Events.CountAsync();
        var beforeOutbox = await db.OutboxMessages.CountAsync();

        var result = AdminEndpoints.GuardEconomicReleaseCreation(MarketTemplate.EconomicRelease);

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ConflictValue(result)));
        Assert.Equal("economic_release_automation_only", json.RootElement.GetProperty("error").GetString());
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());
        Assert.Empty(await db.EconomicReleaseMarkets.AsNoTracking().ToListAsync());
        Assert.Equal(beforeEvents, await db.Events.CountAsync());
        Assert.Equal(beforeOutbox, await db.OutboxMessages.CountAsync());
    }

    [Fact]
    public async Task Economic_release_variants_do_not_enter_the_manual_resolution_queue()
    {
        await using var db = CreateDb();
        var seeded = await SeedResolvedReleaseAsync(db);
        var link = await db.EconomicReleaseMarkets.AsNoTracking().FirstAsync(x => x.ReleaseId == seeded.ReleaseId);
        await CloseAsync(db, link.MarketId);

        var candidates = await AdminReadEndpoints.LoadResolutionCandidatesAsync(
            db, Publish.AddMinutes(1), 100, CancellationToken.None);

        Assert.DoesNotContain(candidates, candidate =>
            candidate.GetType().GetProperty("MarketId")?.GetValue(candidate)?.ToString() == link.MarketId.ToString());
    }

    private static async Task CloseAsync(PredictionMarketDbContext db, Guid marketId)
    {
        var market = await db.Markets.Include(x => x.Outcomes).SingleAsync(x => x.Id == marketId);
        market.BeginClosing(Publish.AddMinutes(-5));
        market.CompleteClosing(Publish.AddMinutes(-5));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static object ConflictValue(IResult result)
    {
        var value = result.GetType().GetProperty("Value")?.GetValue(result);
        return value ?? throw new InvalidOperationException($"Expected a conflict payload but got {result.GetType().Name}.");
    }

    [Fact]
    public async Task The_jobs_snapshot_reports_the_economic_calendar_automation()
    {
        await using var db = CreateDb();
        await SeedResolvedReleaseAsync(db);
        var stalled = EconomicRelease.Create("forexfactory", "1000", "CPI y/y", EconomicReleaseCountry.EU, "EUR",
            EconomicReleaseEventType.InflationCpiYoY, Publish, Now);
        stalled.ApplyCalendarReading("CPI y/y", EconomicReleaseEventType.InflationCpiYoY, Publish, "2.6%", 2.6m, "2.4%", 2.4m, Now);
        stalled.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now);
        stalled.MarkAwaitingActual(Publish);
        stalled.MarkStalled(Publish.AddMinutes(11));
        db.EconomicReleases.Add(stalled);
        var sync = EconomicCalendarSyncState.Create("forexfactory", Now);
        sync.RecordSuccess(EconomicCalendarSyncSchedule.CurrentEpoch(Now), Now);
        db.EconomicCalendarSyncStates.Add(sync);
        await db.SaveChangesAsync();

        var jobs = await AdminReadEndpoints.LoadJobsAsync(db, Now, CalendarEnabled(), CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(jobs));
        var calendar = json.RootElement.EnumerateArray()
            .Single(job => job.GetProperty("Id").GetString() == "economic-calendar");

        Assert.Equal("Экономический календарь: создание и разрешение", calendar.GetProperty("Name").GetString());
        Assert.Equal("Lifecycle", calendar.GetProperty("Group").GetString());
        Assert.Equal("warning", calendar.GetProperty("Status").GetString());
        Assert.Equal(1, calendar.GetProperty("Processed").GetInt32());
        Assert.Equal(1, calendar.GetProperty("Failed").GetInt32());
    }

    [Fact]
    public async Task The_calendar_job_distinguishes_paused_missing_stale_current_and_failed_sync()
    {
        await using var db = CreateDb();

        Assert.Equal("paused", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, new ConfigurationBuilder().Build(), CancellationToken.None)));
        Assert.Equal("warning", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, CalendarEnabled(), CancellationToken.None)));

        var currentEpoch = EconomicCalendarSyncSchedule.CurrentEpoch(Now);
        var sync = EconomicCalendarSyncState.Create("forexfactory", Now.AddDays(-8));
        sync.RecordSuccess(currentEpoch.AddDays(-7), Now.AddDays(-7));
        db.EconomicCalendarSyncStates.Add(sync);
        await db.SaveChangesAsync();
        Assert.Equal("warning", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, CalendarEnabled(), CancellationToken.None)));

        sync.RecordSuccess(currentEpoch, Now);
        await db.SaveChangesAsync();
        Assert.Equal("healthy", JobStatus(await AdminReadEndpoints.LoadJobsAsync(
            db, Now, CalendarEnabled(), CancellationToken.None)));

        sync.RecordFailure("scraper unavailable", Now.AddMinutes(1));
        await db.SaveChangesAsync();
        var failedJobs = await AdminReadEndpoints.LoadJobsAsync(
            db, Now.AddMinutes(1), CalendarEnabled(), CancellationToken.None);
        Assert.Equal("warning", JobStatus(failedJobs));
        Assert.Equal(1, JobInt(failedJobs, "Failed"));
        Assert.Equal(Now.AddMinutes(1), JobDate(failedJobs, "LastRunAt"));
    }

    private static IConfiguration CalendarEnabled() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = "true",
            ["EconomicCalendar:Mode"] = "ForexFactory"
        })
        .Build();

    private static object CalendarJob(IReadOnlyList<object> jobs) => Assert.Single(jobs,
        job => job.GetType().GetProperty("Id")?.GetValue(job) as string == "economic-calendar");

    private static string JobStatus(IReadOnlyList<object> jobs) =>
        Assert.IsType<string>(CalendarJob(jobs).GetType().GetProperty("Status")!.GetValue(CalendarJob(jobs)));

    private static int JobInt(IReadOnlyList<object> jobs, string property) =>
        Assert.IsType<int>(CalendarJob(jobs).GetType().GetProperty(property)!.GetValue(CalendarJob(jobs)));

    private static DateTimeOffset JobDate(IReadOnlyList<object> jobs, string property) =>
        Assert.IsType<DateTimeOffset>(CalendarJob(jobs).GetType().GetProperty(property)!.GetValue(CalendarJob(jobs)));

    private static async Task<(Guid ReleaseId, Guid PredictionEventId)> SeedResolvedReleaseAsync(PredictionMarketDbContext db)
    {
        var category = Category.Create("economy", "Экономика");
        var predictionEvent = PredictionEvent.Create(category.Id, "econ-forexfactory-148387", "US PPI m/m", null, Now);
        var release = EconomicRelease.Create("forexfactory", "148387", "PPI m/m", EconomicReleaseCountry.US, "USD",
            EconomicReleaseEventType.Other, Publish, Now);
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);
        release.AttachMarketGroup(predictionEvent.Id, 0.05m, Now);
        release.MarkAwaitingActual(Publish);
        release.RecordActual("0.0%", 0m, "-0.1%", -0.1m, "https://calendar.test/day", "https://calendar.test/day#verify", Publish);
        release.MarkResolved(EconomicReleaseDirection.Up, "{\"direction\":\"Up\"}", Publish.AddMinutes(1));
        // The provider revised the previous value after creation; the drift is reported, the basis is not changed.
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.1%", -0.1m, Publish.AddMinutes(2));
        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        db.EconomicReleases.Add(release);

        foreach (var variant in new[] { EconomicReleaseVariant.Increase, EconomicReleaseVariant.Decrease, EconomicReleaseVariant.Unchanged })
        {
            var market = Market.Create(predictionEvent.Id,
                $"econ-forexfactory-148387-{variant.ToString().ToLowerInvariant()}",
                $"US PPI m/m: {variant}", "Rules", MarketTemplate.EconomicRelease, Now, Publish.AddMinutes(-5), Now);
            market.ConfigureEconomicRelease("forexfactory", "148387", Publish);
            market.AddOutcome("yes", "Да", 5_000, 0);
            market.AddOutcome("no", "Нет", 5_000, 1);
            market.Open(Now);
            db.Markets.Add(market);
            db.EconomicReleaseMarkets.Add(EconomicReleaseMarket.Create(release.Id, market.Id, variant, Now));
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (release.Id, predictionEvent.Id);
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"economic-calendar-admin-{Guid.NewGuid():N}").Options);
}
