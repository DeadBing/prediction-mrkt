using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// End-to-end creation through the real <see cref="ForexFactoryCalendarProvider"/> against the in-repo
/// ForexFactoryScrapper-shaped fixture. This is not live Forex Factory coverage; it proves the Worker HTTP path
/// can turn scraper daily payloads into grouped events.
/// </summary>
public sealed class EconomicCalendarScraperFixtureTests
{
    private static readonly DateTimeOffset SyncClock = new(2026, 8, 17, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Fixture_daily_payloads_create_one_event_with_three_variant_markets_per_eligible_release()
    {
        var postgres = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        Assert.True(ScraperFixtureHost.TryStart(out var fixture),
            "python3 and tools/economic-calendar-scraper-fixture/server.py are required.");

        await using var host = fixture;
        await using var database = await FixtureDatabase.CreateAsync(postgres);
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync();
        await SeedPlatformAsync(db);

        var provider = CreateProvider(host.BaseUrl);
        var monday = await provider.FetchDayAsync(new DateOnly(2026, 8, 17));
        Assert.True(monday.IsAvailable);
        Assert.Contains(monday.Entries!, entry => entry.ExternalId == "2026081701" && entry.EventName == "CPI y/y");
        Assert.Contains(monday.Entries!, entry => entry.EventName == "Unemployment Rate");
        Assert.Contains(monday.Entries!, entry => entry.EventName == "Trade Balance" && entry.ForecastRaw is null);
        Assert.Equal(new DateTimeOffset(2026, 8, 17, 12, 30, 0, TimeSpan.Zero),
            monday.Entries!.Single(entry => entry.ExternalId == "2026081701").PublishTime);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = "true",
            ["EconomicCalendar:Mode"] = "ForexFactory",
            ["EconomicCalendar:SyncHorizonDays"] = "5",
            ["EconomicCalendar:RetrySeconds"] = "60"
        }).Build();
        var clock = new FixedClock(SyncClock);
        var service = new EfEconomicCalendarAutomationService(db,
            new EfOrderCommandService(db, new OrderMatchingEngine(), clock, configuration),
            provider, configuration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance);

        var sync = await service.RunSyncCycleAsync();
        Assert.Equal(0, sync.Failed);
        Assert.Equal(5, sync.DaysFetched);
        Assert.Equal(6, sync.MarketGroupsCreated);
        Assert.Equal(3, sync.Skipped);

        db.ChangeTracker.Clear();
        var releases = await db.EconomicReleases.AsNoTracking().OrderBy(x => x.ExternalId).ToListAsync();
        Assert.Equal(9, releases.Count);
        Assert.All(releases, release => Assert.Equal("forexfactory", release.Provider));
        Assert.Equal(6, releases.Count(release => release.Status == EconomicReleaseStatus.MarketsCreated));
        Assert.Equal(3, releases.Count(release => release.Status == EconomicReleaseStatus.Discovered));
        Assert.All(releases.Where(release => release.Status == EconomicReleaseStatus.Discovered),
            release => Assert.Equal("Forecast value is missing or not numeric.", release.SkipReason));

        var events = await db.Events.AsNoTracking().Where(x => x.Slug.StartsWith("econ-forexfactory-")).ToListAsync();
        Assert.Equal(6, events.Count);
        Assert.All(events, predictionEvent =>
        {
            Assert.Equal(MarketGrouping.MutuallyExclusive, predictionEvent.Grouping);
            Assert.StartsWith("econ:", predictionEvent.SeriesKey);
        });

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes)
            .Where(x => x.Template == MarketTemplate.EconomicRelease).ToListAsync();
        Assert.Equal(18, markets.Count);
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal("forexfactory", market.SourceProvider);
            Assert.Equal("release", market.SourceInterval);
            Assert.Equal(["yes", "no"], market.Outcomes.OrderBy(outcome => outcome.SortOrder).Select(outcome => outcome.Slug));
        });
        Assert.Equal(18, await db.EconomicReleaseMarkets.CountAsync());

        var cpi = events.Single(predictionEvent => predictionEvent.Title.Contains("CPI y/y", StringComparison.Ordinal)
            && predictionEvent.Slug.Contains("2026081701", StringComparison.Ordinal));
        var cpiMarkets = markets.Where(market => market.EventId == cpi.Id).ToArray();
        Assert.Equal(3, cpiMarkets.Length);
        Assert.Equal(
            ["econ-forexfactory-2026081701-decrease", "econ-forexfactory-2026081701-increase", "econ-forexfactory-2026081701-unchanged"],
            cpiMarkets.Select(market => market.Slug).OrderBy(slug => slug, StringComparer.Ordinal));

        var second = await service.RunSyncCycleAsync();
        Assert.False(second.SyncRan);
        Assert.Equal(0, second.MarketGroupsCreated);
        Assert.Equal(6, await db.Events.CountAsync(x => x.Slug.StartsWith("econ-forexfactory-")));
    }

    private static ForexFactoryCalendarProvider CreateProvider(string baseUrl)
    {
        var uri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        return new ForexFactoryCalendarProvider(
            new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(15) },
            new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(15) });
    }

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db)
    {
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", SyncClock));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", SyncClock));
        if (!await db.PlatformSafetyStates.AnyAsync()) db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(SyncClock));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ScraperFixtureHost : IAsyncDisposable
    {
        private readonly Process _process;

        private ScraperFixtureHost(Process process, string baseUrl)
        {
            _process = process;
            BaseUrl = baseUrl;
        }

        public string BaseUrl { get; }

        public static bool TryStart(out ScraperFixtureHost host)
        {
            host = null!;
            var root = FindRepositoryRoot();
            if (root is null) return false;
            var script = Path.Combine(root, "tools", "economic-calendar-scraper-fixture", "server.py");
            if (!File.Exists(script)) return false;
            var python = FindPython();
            if (python is null) return false;

            var start = new ProcessStartInfo(python, [script])
            {
                WorkingDirectory = Path.GetDirectoryName(script)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.Environment["PORT"] = "0";
            start.Environment["BIND"] = "127.0.0.1";
            start.Environment["PYTHONUNBUFFERED"] = "1";

            var process = Process.Start(start);
            if (process is null) return false;
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < deadline && !process.HasExited)
                {
                    var line = process.StandardOutput.ReadLine();
                    if (line is null) continue;
                    const string prefix = "ECONOMIC_CALENDAR_FIXTURE_URL=";
                    if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var baseUrl = line[prefix.Length..].Trim();
                    if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out _)) break;
                    host = new ScraperFixtureHost(process, baseUrl);
                    return true;
                }

                process.Kill(entireProcessTree: true);
                process.Dispose();
                return false;
            }
            catch
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            await _process.WaitForExitAsync();
            _process.Dispose();
        }

        private static string? FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "compose.yaml")) &&
                    File.Exists(Path.Combine(directory.FullName, "tools", "economic-calendar-scraper-fixture", "server.py")))
                    return directory.FullName;
                directory = directory.Parent;
            }

            return null;
        }

        private static string? FindPython()
        {
            foreach (var candidate in new[] { "python3", "python" })
            {
                try
                {
                    using var probe = Process.Start(new ProcessStartInfo(candidate, ["--version"])
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                    });
                    if (probe is null) continue;
                    probe.WaitForExit(2000);
                    if (probe.ExitCode == 0) return candidate;
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or FileNotFoundException)
                {
                }
            }

            return null;
        }
    }

    private sealed class FixtureDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<FixtureDatabase> CreateAsync(string configured)
        {
            var databaseName = $"prediction_market_scraper_fixture_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
            return new FixtureDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_scraper_fixture_", StringComparison.Ordinal)) return;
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
