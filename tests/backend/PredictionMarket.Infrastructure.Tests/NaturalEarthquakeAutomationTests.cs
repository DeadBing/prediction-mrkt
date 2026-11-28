using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Resolution;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class NaturalEarthquakeAutomationTests
{
    private static readonly DateTimeOffset PeriodStart = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset JustAfterMonthStart = PeriodStart.AddMinutes(3);
    private static readonly DateTimeOffset ResolutionBoundary = PeriodEnd.AddHours(12);

    /// <summary>
    /// Past the next month's creation grace, so a cycle that closes or resolves April does not also open May. The
    /// dedicated fallback test covers the month that legitimately does open at a month boundary.
    /// </summary>
    private static readonly DateTimeOffset AfterMonthEnd = PeriodEnd.AddHours(7);

    /// <summary>An inland point the embedded boundary dataset attributes to Japan.</summary>
    private const decimal JapanLatitude = 35.6895m;
    private const decimal JapanLongitude = 139.69171m;

    // ---------------------------------------------------------------- ingestion

    [Fact]
    public async Task Ingestion_stores_only_the_quakes_that_fall_inside_a_supported_country()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        var catalogue = new StubCatalogue
        {
            Readings =
            [
                Quake("us-japan", 5.4m, PeriodStart.AddMonths(-1).AddDays(2), JapanLatitude, JapanLongitude),
                // Offshore Tohoku: the catalogue calls it Japan, the boundary set does not.
                Quake("us-offshore", 7.1m, PeriodStart.AddMonths(-1).AddDays(3), 38m, 143m),
                // Berlin is not a supported country.
                Quake("us-berlin", 4.2m, PeriodStart.AddMonths(-1).AddDays(4), 52.52m, 13.405m)
            ]
        };

        var result = await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();

        Assert.True(result.Enabled);
        Assert.True(result.LockAcquired);
        Assert.Equal(0, result.Failed);
        var observations = await db.NaturalEarthquakeObservations.AsNoTracking().ToListAsync();
        Assert.All(observations, observation =>
        {
            Assert.Equal("JP", observation.CountryCode);
            Assert.Equal("us-japan", observation.ExternalId);
            Assert.Equal(NaturalCountryLocator.Shared.GeoVersion, observation.GeoVersion);
        });
    }

    /// <summary>
    /// The month being traded is re-read on a refresh cadence, and a revision then updates the stored quake instead of
    /// counting it twice. Networks revise magnitude for days, so the newest reading has to win.
    /// </summary>
    [Fact]
    public async Task Re_reading_the_open_month_applies_a_revision_without_counting_the_quake_twice()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(PeriodStart.AddDays(2));
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"),
            ("NaturalEarthquake:OpenWindowRefreshSeconds", "3600"));
        var catalogue = new StubCatalogue
        {
            Readings = [Quake("us-japan", 5.4m, PeriodStart.AddDays(1), JapanLatitude, JapanLongitude)]
        };
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();
        Assert.Equal(5.4m, (await db.NaturalEarthquakeObservations.AsNoTracking().SingleAsync()).Magnitude);

        catalogue.Readings = [Quake("us-japan", 6.2m, PeriodStart.AddDays(1), JapanLatitude, JapanLongitude)];
        clock.Advance(TimeSpan.FromHours(2));
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();

        var observation = await db.NaturalEarthquakeObservations.AsNoTracking()
            .SingleAsync(x => x.ExternalId == "us-japan");
        Assert.Equal(6.2m, observation.Magnitude);
        Assert.Equal(1, await db.NaturalEarthquakeObservations.CountAsync());
    }

    [Fact]
    public async Task Complete_refresh_withdraws_a_missing_quake_and_a_new_reading_reactivates_it()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(PeriodStart.AddDays(2));
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        var reading = Quake("revised", 5.004m, PeriodStart.AddDays(1), JapanLatitude, JapanLongitude);
        var catalogue = new StubCatalogue { Readings = [reading] };
        var service = CreateService(db, catalogue, clock, settings);
        await service.RunIngestionCycleAsync();
        catalogue.Readings = [];
        clock.Advance(TimeSpan.FromHours(12));
        await service.RunIngestionCycleAsync();
        var withdrawn = await db.NaturalEarthquakeObservations.AsNoTracking().SingleAsync();
        Assert.Equal(clock.GetUtcNow(), withdrawn.WithdrawnAt);
        Assert.Equal(5.004m, withdrawn.Magnitude);
        catalogue.Readings = [reading];
        clock.Advance(TimeSpan.FromHours(12));
        await service.RunIngestionCycleAsync();
        Assert.Null((await db.NaturalEarthquakeObservations.AsNoTracking().SingleAsync()).WithdrawnAt);
    }

    [Fact]
    public async Task Final_history_requires_a_read_started_after_month_end()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(PeriodEnd.AddSeconds(-1));
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        var catalogue = new StubCatalogue { OnRead = start => { if (start == PeriodStart) clock.Set(PeriodEnd); } };
        var service = CreateService(db, catalogue, clock, settings);
        await service.RunIngestionCycleAsync();
        Assert.Null((await db.NaturalEarthquakeIngestions.AsNoTracking().SingleAsync(x => x.WindowStart == PeriodStart)).CompletedAt);
        await service.RunIngestionCycleAsync();
        Assert.NotNull((await db.NaturalEarthquakeIngestions.AsNoTracking().SingleAsync(x => x.WindowStart == PeriodStart)).CompletedAt);
    }

    /// <summary>A history window that has already ended is final: it is not re-read on every cycle.</summary>
    [Fact]
    public async Task A_completed_history_window_is_not_read_again()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        var catalogue = new StubCatalogue
        {
            Readings = [Quake("us-japan", 5.4m, PeriodStart.AddDays(-20), JapanLatitude, JapanLongitude)]
        };
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();
        var firstPassFetches = catalogue.WindowFetches;

        clock.Advance(TimeSpan.FromHours(2));
        var result = await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();

        // Only the still-open traded month is read again.
        Assert.Equal(1, result.WindowsFetched);
        Assert.Equal(firstPassFetches + 1, catalogue.WindowFetches);
    }

    [Fact]
    public async Task A_window_that_has_ended_completes_while_the_traded_month_stays_open()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));

        await CreateService(db, new StubCatalogue(), clock, settings).RunIngestionCycleAsync();

        var ledger = await db.NaturalEarthquakeIngestions.AsNoTracking().ToListAsync();
        // Twenty-four history months plus the month being traded.
        Assert.Equal(25, ledger.Count);
        Assert.Equal(24, ledger.Count(row => row.IsComplete));
        var open = ledger.Single(row => !row.IsComplete);
        Assert.Equal(PeriodStart, open.WindowStart);
        Assert.NotNull(open.LastSuccessAt);
    }

    [Fact]
    public async Task An_unavailable_window_schedules_a_retry_and_never_completes()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue { WindowError = "catalogue timed out" };

        var result = await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40")))
            .RunIngestionCycleAsync();

        Assert.Equal(25, result.Failed);
        Assert.Equal(0, result.WindowsCompleted);
        var ledger = await db.NaturalEarthquakeIngestions.AsNoTracking().ToListAsync();
        Assert.All(ledger, row =>
        {
            Assert.False(row.IsComplete);
            Assert.Equal(1, row.Attempts);
            Assert.Equal("catalogue timed out", row.LastError);
            Assert.NotNull(row.NextAttemptAt);
        });
    }

    /// <summary>
    /// A readable quake that the domain then rejects must not complete the window. Completing it would let a later
    /// median or count be computed as if that event had never existed.
    /// </summary>
    [Fact]
    public async Task A_partially_applied_window_stays_incomplete()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var rejectedMonth = PeriodStart.AddMonths(-1);
        var catalogue = new StubCatalogue
        {
            Readings =
            [
                .. HistoryFor("JP", 6.4m, 8),
                Quake("us-kept", 5.4m, rejectedMonth.AddDays(10), JapanLatitude, JapanLongitude),
                Quake("us bad id", 5.4m, rejectedMonth.AddDays(11), JapanLatitude, JapanLongitude)
            ]
        };

        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40")))
            .RunIngestionCycleAsync();

        var row = await db.NaturalEarthquakeIngestions.AsNoTracking()
            .SingleAsync(x => x.WindowStart == rejectedMonth);
        Assert.False(row.IsComplete);
        Assert.Contains("partial apply", row.LastError, StringComparison.Ordinal);
        Assert.True(await db.NaturalEarthquakeObservations.AnyAsync(x => x.ExternalId == "us-kept"));
        Assert.False(await db.NaturalEarthquakeObservations.AnyAsync(x => x.ExternalId == "us bad id"));
    }

    /// <summary>
    /// A month the catalogue refuses for exceeding its result limit is halved until it fits, so history can still
    /// become complete.
    /// </summary>
    [Fact]
    public async Task A_window_over_the_provider_result_limit_is_split_until_it_is_readable()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue
        {
            // Anything longer than eight days is reported as truncated.
            TruncateWindowsLongerThan = TimeSpan.FromDays(8),
            Readings = [Quake("us-japan", 5.4m, PeriodStart.AddDays(-20), JapanLatitude, JapanLongitude)]
        };

        var result = await CreateService(db, catalogue, clock,
            Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();

        Assert.Equal(0, result.Failed);
        Assert.Equal(24, result.WindowsCompleted);
        Assert.True(catalogue.WindowFetches > 25, "a truncated month must be re-read as narrower windows");
        Assert.Equal(1, await db.NaturalEarthquakeObservations.CountAsync());
    }

    [Fact]
    public async Task Ingestion_does_nothing_while_the_family_is_disabled()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var settings = Settings(("NaturalEarthquake:Enabled", "false"));

        var result = await CreateService(db, new StubCatalogue(), new MutableClock(JustAfterMonthStart), settings)
            .RunIngestionCycleAsync();

        Assert.False(result.Enabled);
        Assert.Empty(await db.NaturalEarthquakeIngestions.AsNoTracking().ToListAsync());
    }

    // ---------------------------------------------------------------- provisioning

    [Fact]
    public async Task A_month_opens_one_event_with_two_independent_markets_per_country()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue { Readings = HistoryFor("JP", magnitude: 6.4m, perMonth: 8) };
        var service = CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40")));
        await service.RunIngestionCycleAsync();

        var result = await CreateService(db, catalogue, clock,
            Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesCreated);
        Assert.Equal(0, result.Failed);
        var predictionEvent = await db.Events.AsNoTracking().SingleAsync();
        Assert.Equal(MarketGrouping.Independent, predictionEvent.Grouping);
        Assert.Equal("natural-earthquake:usgs:JP", predictionEvent.SeriesKey);
        Assert.Equal("natural-eq-usgs-jp-202604", predictionEvent.Slug);
        Assert.Contains("в Японии", predictionEvent.Title, StringComparison.Ordinal);

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        Assert.Equal(2, markets.Count);
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketTemplate.NaturalEarthquake, market.Template);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal("usgs", market.SourceProvider);
            Assert.Equal("jp-202604", market.SourceSymbol);
            Assert.Equal("month", market.SourceInterval);
            // Trading runs for the whole month and resolution waits for the confirmed re-read.
            Assert.Null(market.TradingClosesAt);
            Assert.Equal(PeriodEnd, market.ClosesAt);
            Assert.Equal(ResolutionBoundary, market.ExpectedResolutionAt);
            Assert.Null(market.StrikePrice);
            Assert.Equal(["yes", "no"], market.Outcomes.OrderBy(outcome => outcome.SortOrder).Select(outcome => outcome.Slug));
            Assert.Equal(MarketConstants.ProbabilityBasisPoints, market.Outcomes.Sum(outcome => outcome.InitialProbabilityBps));
        });

        var links = await db.NaturalEarthquakeMarkets.AsNoTracking().ToListAsync();
        Assert.Equal([NaturalEarthquakeMarketKind.MaximumMagnitude, NaturalEarthquakeMarketKind.EarthquakeCount],
            links.Select(link => link.Kind).OrderBy(kind => kind));
        Assert.Equal(2, await db.MarketCollaterals.CountAsync());

        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalThresholdSource.History, occurrence.MagnitudeThresholdSource);
        Assert.Equal(6, occurrence.CalculatedMagnitude);
        Assert.Equal(8, occurrence.CalculatedCount);
        Assert.Equal(24, JsonSerializer.Deserialize<decimal[]>(occurrence.MonthlyMaximumMagnitudesJson)!.Length);
        Assert.Equal(24, JsonSerializer.Deserialize<int[]>(occurrence.MonthlyCountsJson)!.Length);
    }

    [Fact]
    public async Task A_second_pass_in_the_same_month_creates_nothing_new()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue { Readings = HistoryFor("JP", 6.4m, 8) };
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();
        await CreateService(db, catalogue, clock, settings).RunMarketCycleAsync();

        clock.Advance(TimeSpan.FromMinutes(30));
        var result = await CreateService(db, catalogue, clock, settings).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(0, result.Failed);
        Assert.Equal(2, await db.Markets.CountAsync());
    }

    /// <summary>
    /// A month whose first hours already passed unobserved must not open: quakes that already happened would otherwise
    /// be traded as if unknown.
    /// </summary>
    [Fact]
    public async Task A_month_past_its_creation_grace_never_opens()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var catalogue = new StubCatalogue { Readings = HistoryFor("JP", 6.4m, 8) };
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"), ("NaturalEarthquake:CreationGraceMinutes", "360"));
        var ingestClock = new MutableClock(JustAfterMonthStart);
        await CreateService(db, catalogue, ingestClock, settings).RunIngestionCycleAsync();

        var lateClock = new MutableClock(PeriodStart.AddHours(6));
        var result = await CreateService(db, catalogue, lateClock, settings).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task An_inactive_country_opens_no_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db, japanActive: false);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue { Readings = HistoryFor("JP", 6.4m, 8) };
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();

        var result = await CreateService(db, catalogue, clock, settings).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// A country whose recent history holds no qualifying quake in most months has no meaningful question, so it is
    /// skipped rather than published as "magnitude 0 or higher".
    /// </summary>
    [Fact]
    public async Task A_country_without_a_meaningful_history_is_skipped_rather_than_published()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        await CreateService(db, new StubCatalogue(), clock, settings).RunIngestionCycleAsync();

        var result = await CreateService(db, new StubCatalogue(), clock, settings).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await db.NaturalEarthquakeOccurrences.AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// With an unavailable catalogue and no previous calculation, the requirement's declared fallback applies, and the
    /// published market records that its threshold is not a historical one.
    /// </summary>
    [Fact]
    public async Task An_unavailable_catalogue_publishes_the_declared_fallback_and_records_its_source()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = new StubCatalogue { WindowError = "catalogue unavailable" };
        var settings = Settings(("NaturalEarthquake:FallbackMagnitude", "5"), ("NaturalEarthquake:FallbackCount", "5"));

        var result = await CreateService(db, catalogue, clock, settings).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesCreated);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalThresholdSource.Default, occurrence.MagnitudeThresholdSource);
        Assert.Equal(NaturalThresholdSource.Default, occurrence.CountThresholdSource);
        Assert.Equal(5, occurrence.CalculatedMagnitude);
        Assert.Equal(5, occurrence.CalculatedCount);
        Assert.Equal(5_000, occurrence.MagnitudeBaseProbabilityBps);
        var rules = await db.Markets.AsNoTracking().Select(market => market.Rules).FirstAsync();
        Assert.Contains("резервное значение", rules, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_changed_magnitude_filter_cannot_reuse_an_earlier_historical_threshold()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        await CreateOccurrenceAsync(db, clock);
        clock.Set(PeriodEnd.AddMinutes(3));
        await CreateService(db, new StubCatalogue { WindowError = "missing" }, clock,
            Settings(("NaturalEarthquake:MinimumMagnitude", "3.005"))).RunMarketCycleAsync();
        var next = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodEnd);
        Assert.Equal(NaturalThresholdSource.Default, next.MagnitudeThresholdSource);
        Assert.Equal(3.005m, next.MinimumMagnitude);
        var rules = await db.Markets.Where(x => x.ClosesAt == PeriodEnd.AddMonths(1)).Select(x => x.Rules).FirstAsync();
        Assert.Contains("3.005", rules);
    }

    /// <summary>A fallback reuses the last successful calculation and never overwrites it.</summary>
    [Fact]
    public async Task An_unavailable_catalogue_reuses_the_last_successful_calculation()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var healthyCatalogue = new StubCatalogue { Readings = HistoryFor("JP", 6.4m, 8) };
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        var clock = new MutableClock(JustAfterMonthStart);
        await CreateService(db, healthyCatalogue, clock, settings).RunIngestionCycleAsync();
        await CreateService(db, healthyCatalogue, clock, settings).RunMarketCycleAsync();
        var firstMonth = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);

        // The next month opens while the catalogue is unavailable, so no history window can complete.
        var nextMonthClock = new MutableClock(PeriodEnd.AddMinutes(3));
        var brokenCatalogue = new StubCatalogue { WindowError = "catalogue unavailable" };
        await CreateService(db, brokenCatalogue, nextMonthClock, settings).RunMarketCycleAsync();

        var secondMonth = await db.NaturalEarthquakeOccurrences.AsNoTracking()
            .SingleAsync(x => x.PeriodStart == PeriodEnd);
        Assert.Equal(NaturalThresholdSource.LastKnownGood, secondMonth.MagnitudeThresholdSource);
        Assert.Equal(firstMonth.CalculatedMagnitude, secondMonth.CalculatedMagnitude);
        Assert.Equal(firstMonth.CalculatedCount, secondMonth.CalculatedCount);
        Assert.Equal(firstMonth.MagnitudeBaseProbabilityBps, secondMonth.MagnitudeBaseProbabilityBps);
        // The successful calculation the fallback copied is untouched.
        var reloaded = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.Id == firstMonth.Id);
        Assert.Equal(NaturalThresholdSource.History, reloaded.MagnitudeThresholdSource);
    }

    [Fact]
    public async Task Fallback_thresholds_can_be_switched_off()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var settings = Settings(("NaturalEarthquake:AllowFallbackThresholds", "false"));

        var result = await CreateService(db, new StubCatalogue { WindowError = "down" },
            new MutableClock(JustAfterMonthStart), settings).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Provisioning_is_blocked_while_the_platform_is_safe_stopped()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var state = await db.PlatformSafetyStates.SingleAsync();
        state.StopForReconciliationDrift(Guid.NewGuid(), ["injected drift"], JustAfterMonthStart);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await CreateService(db, new StubCatalogue { WindowError = "down" },
            new MutableClock(JustAfterMonthStart)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.True(result.Failed > 0);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Both_markets_can_mint_a_complete_set_from_two_opposing_participant_buys()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        await CreateOccurrenceAsync(db, clock);
        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var buyer = await CreateFundedUserAsync(db, "buyer@premarex.test");
        var counterparty = await CreateFundedUserAsync(db, "counterparty@premarex.test");

        foreach (var market in await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync())
        {
            var yes = market.Outcomes.Single(outcome => outcome.Slug == "yes");
            var no = market.Outcomes.Single(outcome => outcome.Slug == "no");
            await orders.PlaceAsync(new PlaceOrderCommand(buyer, market.Id, yes.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 4, Guid.NewGuid()));
            var taker = await orders.PlaceAsync(new PlaceOrderCommand(counterparty, market.Id, no.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 4, Guid.NewGuid()));

            Assert.Equal(4, taker.FilledQuantity);
        }

        Assert.Equal(2, await db.MarketCollaterals.CountAsync(x => x.OutstandingSets == 4));
        Assert.All(await db.Fills.AsNoTracking().ToListAsync(), fill => Assert.Equal(FillKind.CompleteSetMint, fill.Kind));
    }

    // ---------------------------------------------------------------- met conditions

    /// <summary>
    /// A determined Yes answer is published as soon as the catalogue shows it, but nothing settles: the market keeps
    /// trading and the complete period is still re-read at the resolution boundary.
    /// </summary>
    [Fact]
    public async Task A_met_condition_is_recorded_without_closing_or_resolving_the_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        // A magnitude 7.4 quake inside the traded month satisfies the magnitude 6 threshold.
        catalogue.Readings = [.. catalogue.Readings, Quake("us-trigger", 7.4m, PeriodStart.AddDays(4), JapanLatitude, JapanLongitude)];
        clock.Set(PeriodStart.AddDays(5));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.True(result.ConditionsMet > 0);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(PeriodStart.AddDays(4), occurrence.MagnitudeConditionMetAt);
        Assert.Equal("us-trigger", occurrence.MagnitudeTriggerEventId);
        Assert.NotEqual(NaturalOccurrenceStatus.Resolved, occurrence.Status);
        // The market is still tradeable and nothing was resolved.
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Open, market.Status));
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task The_recorded_trigger_instant_is_the_first_qualifying_quake()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        catalogue.Readings =
        [
            .. catalogue.Readings,
            Quake("us-second", 7.9m, PeriodStart.AddDays(9), JapanLatitude, JapanLongitude),
            Quake("us-first", 6.2m, PeriodStart.AddDays(2), JapanLatitude, JapanLongitude)
        ];
        clock.Set(PeriodStart.AddDays(10));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(PeriodStart.AddDays(2), occurrence.MagnitudeConditionMetAt);
        Assert.Equal("us-first", occurrence.MagnitudeTriggerEventId);
    }

    /// <summary>
    /// First-write-wins is a published fact: a later catalogue revision that inserts an earlier qualifying quake must
    /// not rewrite when the Yes answer was first determined. Resolution still re-reads the complete period.
    /// </summary>
    [Fact]
    public async Task A_later_catalogue_revision_does_not_rewrite_the_recorded_trigger()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        catalogue.Readings = [.. catalogue.Readings, Quake("us-first", 6.2m, PeriodStart.AddDays(2), JapanLatitude, JapanLongitude)];
        clock.Set(PeriodStart.AddDays(3));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        catalogue.Readings = [.. catalogue.Readings, Quake("us-earlier", 7.1m, PeriodStart.AddDays(1), JapanLatitude, JapanLongitude)];
        clock.Set(PeriodStart.AddDays(4));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.ConditionsMet);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(PeriodStart.AddDays(2), occurrence.MagnitudeConditionMetAt);
        Assert.Equal("us-first", occurrence.MagnitudeTriggerEventId);
    }

    [Fact]
    public async Task The_count_condition_is_met_at_the_nth_qualifying_quake()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        catalogue.Readings =
        [
            .. catalogue.Readings,
            .. Enumerable.Range(0, 8).Select(index => Quake($"us-count{index}", 3.5m,
                PeriodStart.AddDays(index + 1), JapanLatitude, JapanLongitude))
        ];
        clock.Set(PeriodStart.AddDays(10));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(PeriodStart.AddDays(8), occurrence.CountConditionMetAt);
        Assert.Null(occurrence.MagnitudeConditionMetAt);
        Assert.Null(occurrence.MagnitudeTriggerEventId);
        Assert.NotEqual(NaturalOccurrenceStatus.Resolved, occurrence.Status);
    }

    // ---------------------------------------------------------------- lifecycle and resolution

    [Fact]
    public async Task A_due_market_closes_through_the_staged_path_and_releases_resting_orders()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var trader = await CreateFundedUserAsync(db, "trader@premarex.test");
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).FirstAsync();
        await orders.PlaceAsync(new PlaceOrderCommand(trader, market.Id,
            market.Outcomes.Single(outcome => outcome.Slug == "yes").Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 3_000, 2, Guid.NewGuid()));

        clock.Set(AfterMonthEnd);
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(2, result.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().Where(market => market.ClosesAt == PeriodEnd).ToListAsync(), closed =>
        {
            Assert.Equal(MarketStatus.Closed, closed.Status);
            Assert.NotNull(closed.TradingEndedAt);
        });
        Assert.All(await db.Orders.AsNoTracking().ToListAsync(), order => Assert.Equal(OrderStatus.Expired, order.Status));
    }

    [Fact]
    public async Task An_occurrence_resolves_both_questions_in_one_pass_from_the_confirmed_period()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        // Nine quakes in the traded month, the strongest at 7.4: both thresholds (6 and 8) are satisfied.
        catalogue.Readings =
        [
            .. catalogue.Readings,
            .. Enumerable.Range(0, 8).Select(index => Quake($"us-live{index}", 4m,
                PeriodStart.AddDays(index + 1), JapanLatitude, JapanLongitude)),
            Quake("us-strong", 7.4m, PeriodStart.AddDays(12), JapanLatitude, JapanLongitude)
        ];
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        clock.Set(ResolutionBoundary.AddMinutes(1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesResolved);
        Assert.Equal(0, result.Failed);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalOccurrenceStatus.Resolved, occurrence.Status);
        Assert.Equal(7.4m, occurrence.ObservedMaximumMagnitude);
        Assert.Equal(9, occurrence.ObservedCount);
        Assert.True(occurrence.MagnitudeResult);
        Assert.True(occurrence.CountResult);

        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).ToListAsync();
        Assert.Equal(2, resolutions.Count);
        Assert.Equal(2, await db.Markets.CountAsync(market => market.ClosesAt == PeriodEnd));
        Assert.All(resolutions, resolution =>
        {
            Assert.Equal(ResolutionStatus.Confirmed, resolution.Status);
            Assert.Equal(ResolutionMethod.UsgsEarthquake, resolution.Method);
            Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Sum(payout => payout.PayoutAtoms));
        });
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
        Assert.All(await db.NaturalEarthquakeMarkets.AsNoTracking().ToListAsync(), link =>
        {
            Assert.NotNull(link.ResolutionId);
            Assert.True(link.Result);
        });
    }

    [Fact]
    public async Task Busy_month_preserves_every_event_and_confirms_both_markets_with_compact_evidence()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        catalogue.Readings = Enumerable.Range(0, 600).Select(i =>
            Quake($"active-{i:D4}", 6.001m, PeriodStart.AddHours(i), JapanLatitude, JapanLongitude)).ToArray();
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();
        clock.Set(ResolutionBoundary);
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();
        Assert.Equal(1, result.OccurrencesResolved);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(600, occurrence.ObservedCount);
        using var full = JsonDocument.Parse(occurrence.EvidenceJson!);
        var events = full.RootElement.GetProperty("Events");
        Assert.Equal(600, events.GetArrayLength());
        Assert.True(events.GetRawText().Length > NaturalMarketLimits.MaximumEvidenceLength);
        var canonical = string.Concat(events.EnumerateArray().Select(row => FormattableString.Invariant(
            $"{row.GetProperty("ExternalId").GetString()}|{row.GetProperty("OccurredAt").GetDateTimeOffset().UtcDateTime:O}|{row.GetProperty("Magnitude").GetDecimal():G29}|{row.GetProperty("Latitude").GetDecimal():G29}|{row.GetProperty("Longitude").GetDecimal():G29}\n")));
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
        var resolutions = await db.MarketResolutions.AsNoTracking().ToListAsync();
        Assert.Equal(2, resolutions.Count);
        foreach (var resolution in resolutions)
        {
            Assert.True(resolution.EvidenceJson.Length < NaturalMarketLimits.MaximumEvidenceLength);
            using var compact = JsonDocument.Parse(resolution.EvidenceJson);
            Assert.Equal(occurrence.Id, compact.RootElement.GetProperty("OccurrenceId").GetGuid());
            Assert.Equal(digest, compact.RootElement.GetProperty("EventsSha256").GetString());
        }
    }

    /// <summary>
    /// A count is an aggregate. A feature that both confirmations return but the parser cannot read may be a quake of the
    /// traded month, so it makes the period retryable rather than resolving the count question with a lower number.
    /// </summary>
    [Fact]
    public async Task An_unreadable_row_in_the_confirmed_period_is_retried_instead_of_resolving_a_lower_count()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        catalogue.ConfirmedUnreadableRows = 1;
        clock.Set(ResolutionBoundary.AddMinutes(1));
        var attempt = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, attempt.OccurrencesResolved);
        Assert.Equal(1, attempt.Retried);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalOccurrenceStatus.AwaitingObservation, occurrence.Status);
        Assert.Contains("could not be read", occurrence.LastError);
        Assert.Null(occurrence.CountResult);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_month_without_a_qualifying_quake_resolves_both_questions_to_no()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        clock.Set(ResolutionBoundary.AddMinutes(1));
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(0m, occurrence.ObservedMaximumMagnitude);
        Assert.Equal(0, occurrence.ObservedCount);
        Assert.False(occurrence.MagnitudeResult);
        Assert.False(occurrence.CountResult);
        var winners = await (from resolution in db.MarketResolutions.AsNoTracking()
                            join outcome in db.Outcomes.AsNoTracking() on resolution.WinningOutcomeId equals outcome.Id
                            select outcome.Slug).ToListAsync();
        Assert.Equal(["no", "no"], winners);
    }

    /// <summary>
    /// Resolution must not happen before the published boundary. `TradingClosesAt` and the month end are not resolution
    /// boundaries: the complete period is re-read only after `ExpectedResolutionAt`.
    /// </summary>
    [Fact]
    public async Task A_closed_occurrence_is_not_resolved_before_its_published_boundary()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        clock.Set(ResolutionBoundary.AddSeconds(-1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesResolved);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Equal(0, catalogue.ConfirmedFetches);
    }

    /// <summary>
    /// One cycle closes a market that is already past its boundary and then resolves it, so a worker that missed the
    /// month end catches up without leaving the occurrence stuck.
    /// </summary>
    [Fact]
    public async Task A_single_cycle_closes_an_overdue_market_and_then_resolves_it()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        clock.Set(ResolutionBoundary.AddMinutes(1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(2, result.MarketsClosed);
        Assert.Equal(1, result.OccurrencesResolved);
        Assert.All(await db.Markets.AsNoTracking().Where(market => market.ClosesAt == PeriodEnd).ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
    }

    /// <summary>
    /// A provider failure is retryable and never becomes a winner or a void, no matter how long it lasts. After the
    /// stall boundary the occurrence is reported for review and still never resolves itself.
    /// </summary>
    [Fact]
    public async Task An_unavailable_confirmation_retries_and_eventually_stalls_without_choosing_a_winner()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        catalogue.ConfirmedError = "confirmations disagree";
        clock.Set(ResolutionBoundary.AddMinutes(1));
        var firstAttempt = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, firstAttempt.OccurrencesResolved);
        Assert.Equal(1, firstAttempt.Retried);
        var afterRetry = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalOccurrenceStatus.AwaitingObservation, afterRetry.Status);
        Assert.Equal("confirmations disagree", afterRetry.LastError);

        // Two days past the boundary the occurrence is reported as stalled and still has no result.
        clock.Set(ResolutionBoundary.AddDays(3));
        var stalledPass = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(1, stalledPass.OccurrencesStalled);
        var stalled = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalOccurrenceStatus.Stalled, stalled.Status);
        Assert.Null(stalled.MagnitudeResult);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// A catalogue revision that contradicts a published determination is never applied silently: the occurrence stalls
    /// for an administrator instead of flipping a Yes into a No.
    /// </summary>
    [Fact]
    public async Task A_catalogue_that_contradicts_a_published_determination_stalls_instead_of_flipping()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        var history = catalogue.Readings;
        var trigger = Quake("us-trigger", 7.4m, PeriodStart.AddDays(4), JapanLatitude, JapanLongitude);
        catalogue.Readings = [.. history, trigger];
        clock.Set(PeriodStart.AddDays(5));
        await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"))).RunIngestionCycleAsync();
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();
        Assert.NotNull((await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart)).MagnitudeConditionMetAt);

        // The catalogue later withdraws the trigger entirely.
        catalogue.Readings = history;
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();
        clock.Set(ResolutionBoundary.AddMinutes(1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesResolved);
        Assert.Equal(1, result.OccurrencesStalled);
        var occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Equal(NaturalOccurrenceStatus.Stalled, occurrence.Status);
        Assert.Null(occurrence.MagnitudeResult);
        Assert.Contains("contradicts a published determination", occurrence.LastError, StringComparison.Ordinal);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        var retryDelay = occurrence.NextAttemptAt!.Value - clock.GetUtcNow();
        clock.Set(occurrence.NextAttemptAt.Value);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();
        occurrence = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.Id == occurrence.Id);
        Assert.Equal(clock.GetUtcNow() + retryDelay * 2, occurrence.NextAttemptAt);
        Assert.Equal(0, (await CreateService(db, catalogue, clock).RunMarketCycleAsync()).OccurrencesStalled);
        var proposer = await db.AdminAccounts.Select(a => a.Id).SingleAsync();
        var confirmer = TestAdmins.Platform("second@premarex.test", "Reviewer", clock.GetUtcNow());
        db.Add(confirmer);
        await db.SaveChangesAsync();
        var marketId = await db.NaturalEarthquakeMarkets.Where(l => l.OccurrenceId == occurrence.Id).Select(l => l.MarketId).FirstAsync();
        var reviews = new EfGroupResolutionReviewService(db, CreateService(db, catalogue, clock), clock);
        Assert.True((await reviews.GetAsync(marketId, default))!.CanPropose);
        var request = new GroupReviewRequest("Withdrawn trigger verified against the complete catalogue");
        var id = await reviews.ProposeAsync(marketId, request, proposer, default);
        Assert.Equal(id, await reviews.ProposeAsync(marketId, request, proposer, default));
        Assert.Equal("second_admin_required", (await Assert.ThrowsAsync<DomainException>(() =>
            reviews.ConfirmAsync(marketId, id, proposer, default))).Message);
        catalogue.Readings = [.. history, Quake("updated", 4m, PeriodStart.AddDays(8), JapanLatitude, JapanLongitude)];
        Assert.Equal("group_review_changed", (await Assert.ThrowsAsync<DomainException>(() =>
            reviews.ConfirmAsync(marketId, id, confirmer.Id, default))).Message);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        var replacement = await reviews.ProposeAsync(marketId, request, proposer, default);
        Assert.NotEqual(id, replacement);
        await reviews.ConfirmAsync(marketId, replacement, confirmer.Id, default);
        catalogue.ConfirmedError = "offline";
        await reviews.ConfirmAsync(marketId, replacement, confirmer.Id, default);
        var resolved = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(o => o.Id == occurrence.Id);
        Assert.Equal(NaturalOccurrenceStatus.Resolved, resolved.Status);
        Assert.Equal(occurrence.MagnitudeConditionMetAt, resolved.MagnitudeConditionMetAt);
        Assert.False(resolved.MagnitudeResult);
        Assert.Contains("updated", resolved.EvidenceJson);
        Assert.Equal(2, await db.MarketResolutions.CountAsync(r => r.Method == ResolutionMethod.Manual));

    }

    /// <summary>
    /// A published market names the boundary dataset that decides which quakes belong to its country. A binary shipping
    /// a different one cannot answer the published question.
    /// </summary>
    [Fact]
    public async Task An_occurrence_published_against_another_boundary_dataset_is_not_resolved()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        var occurrence = await db.NaturalEarthquakeOccurrences.SingleAsync(x => x.PeriodStart == PeriodStart);
        db.Entry(occurrence).Property(nameof(NaturalEarthquakeOccurrence.GeoVersion)).CurrentValue = "natural-earth-50m-v0";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        clock.Set(ResolutionBoundary.AddMinutes(1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesResolved);
        var reloaded = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart);
        Assert.Contains("boundary dataset", reloaded.LastError, StringComparison.Ordinal);
        Assert.Equal(NaturalOccurrenceStatus.AwaitingObservation, reloaded.Status);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());

        clock.Set(ResolutionBoundary.AddDays(3));
        var stalledPass = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(1, stalledPass.OccurrencesStalled);
        Assert.Equal(NaturalOccurrenceStatus.Stalled,
            (await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.PeriodStart == PeriodStart)).Status);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    /// <summary>Mock evidence must never settle a market that was published against the live catalogue.</summary>
    [Fact]
    public void Provider_identity_must_match_the_market_source()
    {
        Assert.Equal(ResolutionMethod.UsgsEarthquake,
            EfNaturalEarthquakeAutomationService.ValidateResolutionProviderIdentity("usgs", "usgs"));
        Assert.Equal(ResolutionMethod.MockUsgsEarthquake,
            EfNaturalEarthquakeAutomationService.ValidateResolutionProviderIdentity("mock", "mock"));
        Assert.Throws<DomainException>(() =>
            EfNaturalEarthquakeAutomationService.ValidateResolutionProviderIdentity("usgs", "mock"));
        Assert.Throws<DomainException>(() =>
            EfNaturalEarthquakeAutomationService.ValidateResolutionProviderIdentity("mock", "usgs"));
        Assert.Throws<DomainException>(() =>
            EfNaturalEarthquakeAutomationService.ValidateResolutionProviderIdentity(null, "usgs"));
    }

    /// <summary>
    /// Disabling the family stops discovery and resolution, but the close pass keeps running so existing exposure is
    /// never stranded in Open or Closing.
    /// </summary>
    [Fact]
    public async Task A_disabled_family_still_closes_a_due_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);

        clock.Set(AfterMonthEnd);
        var result = await CreateService(db, catalogue, clock, Settings(("NaturalEarthquake:Enabled", "false")))
            .RunMarketCycleAsync();

        Assert.False(result.Enabled);
        Assert.Equal(2, result.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
        Assert.Equal(2, await db.Markets.CountAsync());
    }

    [Fact]
    public async Task Resolution_needs_an_active_administrator()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(JustAfterMonthStart);
        var catalogue = await CreateOccurrenceAsync(db, clock);
        clock.Set(AfterMonthEnd);
        await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        var admin = await db.AdminAccounts.SingleAsync();
        admin.Disable(clock.GetUtcNow());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        clock.Set(ResolutionBoundary.AddMinutes(1));
        var result = await CreateService(db, catalogue, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesResolved);
        Assert.True(result.Failed > 0);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Equal(0, catalogue.ConfirmedFetches);
    }

    // ---------------------------------------------------------------- fixtures

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"natural-earthquake-{Guid.NewGuid():N}")
            .Options);

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db, bool japanActive = true)
    {
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", JustAfterMonthStart);
        db.AdminAccounts.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", JustAfterMonthStart));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", JustAfterMonthStart));
        db.NaturalEarthquakeCountries.Add(NaturalEarthquakeCountry.Create("JP", "Japan", "Япония", "в Японии", japanActive,
            1, JustAfterMonthStart));
        if (!await db.PlatformSafetyStates.AnyAsync())
            db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(JustAfterMonthStart));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Guid> CreateFundedUserAsync(PredictionMarketDbContext db, string email)
    {
        var user = User.Register(email, email.Split('@')[0], JustAfterMonthStart);
        var wallet = WalletAccount.CreateUser(user.Id, JustAfterMonthStart);
        wallet.Credit(1_000_000, JustAfterMonthStart);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return wallet.Id;
    }

    /// <summary>Ingests a usable history and opens the April 2026 Japan occurrence with thresholds 6 and 8.</summary>
    private static async Task<StubCatalogue> CreateOccurrenceAsync(PredictionMarketDbContext db, MutableClock clock)
    {
        var catalogue = new StubCatalogue { Readings = HistoryFor("JP", 6.4m, 8) };
        var settings = Settings(("NaturalEarthquake:MaxWindowsPerCycle", "40"));
        await CreateService(db, catalogue, clock, settings).RunIngestionCycleAsync();
        var created = await CreateService(db, catalogue, clock, settings).RunMarketCycleAsync();
        Assert.Equal(1, created.OccurrencesCreated);
        return catalogue;
    }

    /// <summary>
    /// A history that yields exactly one magnitude and count median: every one of the twenty-four preceding months
    /// carries <paramref name="perMonth"/> quakes whose strongest reaches <paramref name="magnitude"/>.
    /// </summary>
    private static IReadOnlyList<NaturalEarthquakeReading> HistoryFor(string country, decimal magnitude, int perMonth)
    {
        Assert.Equal("JP", country);
        var readings = new List<NaturalEarthquakeReading>();
        for (var monthOffset = -24; monthOffset < 0; monthOffset++)
        {
            var monthStart = PeriodStart.AddMonths(monthOffset);
            for (var index = 0; index < perMonth; index++)
                readings.Add(Quake(
                    $"us-{monthStart:yyyyMM}-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                    index == 0 ? magnitude : 3.5m, monthStart.AddDays(index + 1), JapanLatitude, JapanLongitude));
        }

        return readings;
    }

    private static NaturalEarthquakeReading Quake(string externalId, decimal magnitude, DateTimeOffset occurredAt,
        decimal latitude, decimal longitude) =>
        new(externalId, occurredAt, magnitude, latitude, longitude, 10m, "test", occurredAt.AddHours(1));

    private static IConfiguration Settings(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["NaturalEarthquake:Enabled"] = "true",
            ["NaturalEarthquake:MinimumMagnitude"] = "3.0",
            ["NaturalEarthquake:CreationGraceMinutes"] = "360",
            ["NaturalEarthquake:FinalSettlementDelayMinutes"] = "720",
            ["NaturalEarthquake:RetrySeconds"] = "300",
            ["NaturalEarthquake:StallAfterMinutes"] = "2880"
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EfNaturalEarthquakeAutomationService CreateService(
        PredictionMarketDbContext db,
        INaturalEarthquakeProvider catalogue,
        TimeProvider clock,
        IConfiguration? configuration = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            catalogue, NaturalCountryLocator.Shared, configuration ?? Settings(), clock,
            NullLogger<EfNaturalEarthquakeAutomationService>.Instance);

    private sealed class StubCatalogue : INaturalEarthquakeProvider
    {
        public string Name => "usgs";
        public IReadOnlyList<NaturalEarthquakeReading> Readings { get; set; } = [];
        public Action<DateTimeOffset>? OnRead { get; set; }
        public string? WindowError { get; set; }
        public string? ConfirmedError { get; set; }
        /// <summary>Simulates confirmed reads that both contain features the parser could not read.</summary>
        public int ConfirmedUnreadableRows { get; set; }

        /// <summary>Simulates the provider refusing a window that would exceed its result limit.</summary>
        public TimeSpan? TruncateWindowsLongerThan { get; set; }
        public int WindowFetches { get; private set; }
        public int ConfirmedFetches { get; private set; }

        public Task<NaturalEarthquakeFetchResult> FetchWindowAsync(DateTimeOffset startInclusive,
            DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default)
        {
            WindowFetches++;
            OnRead?.Invoke(startInclusive);
            if (WindowError is not null) return Task.FromResult(NaturalEarthquakeFetchResult.Retryable(WindowError));
            if (TruncateWindowsLongerThan is { } limit && endExclusive - startInclusive > limit)
                return Task.FromResult(NaturalEarthquakeFetchResult.Retryable(
                    "catalogue returned the maximum number of events, so the window is truncated and must be split."));
            return Task.FromResult(Slice(startInclusive, endExclusive, minimumMagnitude, "mock://primary", null));
        }

        public Task<NaturalEarthquakeFetchResult> FetchConfirmedWindowAsync(DateTimeOffset startInclusive,
            DateTimeOffset endExclusive, decimal minimumMagnitude, CancellationToken cancellationToken = default)
        {
            ConfirmedFetches++;
            if (ConfirmedError is not null) return Task.FromResult(NaturalEarthquakeFetchResult.Retryable(ConfirmedError));
            var slice = Slice(startInclusive, endExclusive, minimumMagnitude, "mock://primary", "mock://verification");
            return Task.FromResult(ConfirmedUnreadableRows == 0 ? slice : slice with { UnreadableRows = ConfirmedUnreadableRows });
        }

        private NaturalEarthquakeFetchResult Slice(DateTimeOffset startInclusive, DateTimeOffset endExclusive,
            decimal minimumMagnitude, string? sourceUrl, string? verificationUrl) =>
            NaturalEarthquakeFetchResult.Available(
                Readings.Where(reading => reading.OccurredAt >= startInclusive && reading.OccurredAt < endExclusive &&
                                          reading.Magnitude >= minimumMagnitude)
                    .OrderBy(reading => reading.OccurredAt).ToArray(), sourceUrl, verificationUrl);
    }
}
