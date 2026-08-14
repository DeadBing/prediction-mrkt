using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using Xunit.Abstractions;

namespace PredictionMarket.Infrastructure.Tests;

internal sealed class LiveEconomicCalendarFactAttribute : FactAttribute
{
    public LiveEconomicCalendarFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ECONOMIC_CALENDAR_E2E_BASE_URL")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")))
        {
            Skip = "Set ECONOMIC_CALENDAR_E2E_BASE_URL and ConnectionStrings__Postgres to run the live end-to-end path.";
        }
    }
}

/// <summary>
/// End-to-end run of the economic-calendar automation against a real ForexFactoryScrapper instance and a real
/// PostgreSQL database. It is opt-in: without both <c>ConnectionStrings__Postgres</c> and
/// <c>ECONOMIC_CALENDAR_E2E_BASE_URL</c> the test is reported as skipped, never as a false green live check.
/// <para>
/// Run it with:
/// <c>ECONOMIC_CALENDAR_E2E_BASE_URL=http://127.0.0.1:5055 ConnectionStrings__Postgres='...' dotnet test --filter FullyQualifiedName~LiveEconomicCalendar</c>
/// </para>
/// </summary>
public sealed class LiveEconomicCalendarEndToEndTests(ITestOutputHelper output)
{
    /// <summary>How many past provider days to try before giving up on finding an eligible high-impact release.</summary>
    private const int MaximumCandidateDays = 8;

    [LiveEconomicCalendarFact]
    public async Task Live_calendar_creates_variant_markets_and_resolves_them_from_the_published_actual()
    {
        var baseUrl = Environment.GetEnvironmentVariable("ECONOMIC_CALENDAR_E2E_BASE_URL")!;
        var postgres = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")!;

        await using var database = await LiveDatabase.CreateAsync(postgres);
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync();
        var realNow = DateTimeOffset.UtcNow;
        await SeedPlatformAsync(db, realNow);

        var provider = CreateProvider(baseUrl);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = "true",
            ["EconomicCalendar:Mode"] = "ForexFactory",
            ["EconomicCalendar:SyncHorizonDays"] = "1"
        }).Build();

        // The clock is wound back to the start of a past provider day so its releases are still in the future for the
        // planner. The calendar data itself is live, including the actual values published that day.
        EconomicCalendarSyncResult? sync = null;
        DateTimeOffset syncClock = default;
        for (var daysBack = 2; daysBack <= MaximumCandidateDays; daysBack++)
        {
            syncClock = new DateTimeOffset(realNow.UtcDateTime.Date, TimeSpan.Zero).AddDays(-daysBack).AddHours(4);
            var clock = new MutableClock(syncClock);
            var attempt = await CreateService(db, provider, configuration, clock).RunSyncCycleAsync();
            output.WriteLine($"sync at {syncClock:O}: days={attempt.DaysFetched} discovered={attempt.ReleasesDiscovered} " +
                             $"created={attempt.MarketGroupsCreated} skipped={attempt.Skipped} failed={attempt.Failed}");
            Assert.Equal(0, attempt.Failed);
            if (attempt.MarketGroupsCreated > 0)
            {
                sync = attempt;
                break;
            }

            // A completed epoch is not repeated, so the next candidate day needs a fresh sync marker.
            await ResetSyncStateAsync(db);
        }

        Assert.NotNull(sync);
        Assert.True(sync.DaysFetched >= 1, "the live scrapper must answer at least one calendar day");

        db.ChangeTracker.Clear();
        var releases = await db.EconomicReleases.AsNoTracking().Where(x => x.PredictionEventId != null).ToListAsync();
        Assert.NotEmpty(releases);
        foreach (var release in releases)
        {
            output.WriteLine($"release {release.ExternalId} {release.Country} {release.EventName} " +
                             $"publish={release.PublishTime:O} forecast={release.ForecastValueRaw} previous={release.PreviousValueRaw}");
            Assert.Equal("forexfactory", release.Provider);
            Assert.NotNull(release.ForecastValueNum);
            Assert.NotNull(release.PreviousValueNum);
            Assert.Equal(EconomicReleaseStatus.MarketsCreated, release.Status);
        }

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        Assert.Equal(releases.Count * 3, markets.Count);
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketTemplate.EconomicRelease, market.Template);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(["yes", "no"], market.Outcomes.OrderBy(outcome => outcome.SortOrder).Select(outcome => outcome.Slug));
        });
        Assert.Equal(releases.Count * 3, await db.EconomicReleaseMarkets.CountAsync());

        // Now let the clock reach the present. Every selected release published days ago, so its actual value exists.
        var monitorClock = new MutableClock(DateTimeOffset.UtcNow);
        var monitor = await CreateService(db, provider, configuration, monitorClock).RunMonitorCycleAsync();
        output.WriteLine($"monitor: closed={monitor.MarketsClosed} actuals={monitor.ActualsObserved} " +
                         $"resolved={monitor.ReleasesResolved} stalled={monitor.ReleasesStalled} retried={monitor.Retried} failed={monitor.Failed}");

        Assert.Equal(0, monitor.Failed);
        Assert.Equal(releases.Count * 3, monitor.MarketsClosed);
        Assert.True(monitor.ReleasesResolved > 0, "at least one past release must resolve from its published actual value");

        db.ChangeTracker.Clear();
        var resolved = await db.EconomicReleases.AsNoTracking()
            .Where(x => x.Status == EconomicReleaseStatus.Resolved).ToListAsync();
        Assert.NotEmpty(resolved);
        var links = await db.EconomicReleaseMarkets.AsNoTracking().ToListAsync();
        var outcomes = await db.Outcomes.AsNoTracking().ToListAsync();
        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).ToListAsync();

        foreach (var release in resolved)
        {
            var releaseLinks = links.Where(link => link.ReleaseId == release.Id).ToArray();
            var releaseResolutions = resolutions
                .Where(resolution => releaseLinks.Any(link => link.MarketId == resolution.MarketId)).ToArray();
            Assert.Equal(3, releaseLinks.Length);
            Assert.Equal(3, releaseResolutions.Length);

            var winners = releaseResolutions
                .Where(resolution => outcomes.Single(outcome => outcome.Id == resolution.WinningOutcomeId).Slug == "yes")
                .Select(resolution => releaseLinks.Single(link => link.MarketId == resolution.MarketId).Variant)
                .ToArray();

            output.WriteLine($"resolved {release.ExternalId} {release.Country} {release.EventName}: " +
                             $"previous={release.PreviousValueRaw} actual={release.ActualValueRaw} " +
                             $"direction={release.Result} winner={winners.Single()}");

            Assert.NotNull(release.ActualValueNum);
            Assert.NotNull(release.Result);
            Assert.Equal(EconomicReleaseResolver.WinningVariant(release.Result.Value), winners.Single());
            Assert.All(releaseResolutions, resolution =>
            {
                Assert.Equal(ResolutionStatus.Confirmed, resolution.Status);
                Assert.Equal(ResolutionMethod.EconomicRelease, resolution.Method);
                Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Sum(payout => payout.PayoutAtoms));
                // PostgreSQL stores evidence as jsonb and normalises its text form, so the document is parsed.
                using var evidence = JsonDocument.Parse(resolution.EvidenceJson);
                Assert.False(evidence.RootElement.GetProperty("ForecastUsedInResolution").GetBoolean());
                Assert.Equal(release.Result.ToString(), evidence.RootElement.GetProperty("Direction").GetString());
                Assert.Equal(release.PreviousValueRaw, evidence.RootElement.GetProperty("FrozenPreviousRaw").GetString());
                Assert.Equal(release.ActualValueRaw, evidence.RootElement.GetProperty("ActualRaw").GetString());
                Assert.Equal(2, evidence.RootElement.GetProperty("Confirmations").GetInt32());
            });
            Assert.All(releaseLinks.Select(link => markets.Single(market => market.Id == link.MarketId).Id),
                marketId => Assert.Equal(MarketStatus.Resolving,
                    db.Markets.AsNoTracking().Single(market => market.Id == marketId).Status));
        }
    }

    private static ForexFactoryCalendarProvider CreateProvider(string baseUrl)
    {
        var uri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        return new ForexFactoryCalendarProvider(
            new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) },
            new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) });
    }

    private static EfEconomicCalendarAutomationService CreateService(
        PredictionMarketDbContext db, IEconomicCalendarProvider provider, IConfiguration configuration, TimeProvider clock) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            provider, configuration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance);

    private static async Task ResetSyncStateAsync(PredictionMarketDbContext db)
    {
        db.ChangeTracker.Clear();
        var states = await db.EconomicCalendarSyncStates.ToListAsync();
        db.EconomicCalendarSyncStates.RemoveRange(states);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db, DateTimeOffset now)
    {
        var admin = User.RegisterExternal("admin@premarex.test", "Admin", now);
        admin.PromoteToAdmin(now);
        db.Users.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", now));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", now));
        if (!await db.PlatformSafetyStates.AnyAsync()) db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(now));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class LiveDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<LiveDatabase> CreateAsync(string configured)
        {
            var databaseName = $"prediction_market_live_calendar_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
            return new LiveDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_live_calendar_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }

            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
