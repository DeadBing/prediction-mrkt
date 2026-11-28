using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class EconomicCalendarAutomationTests
{
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BeforePublish = Publish.AddHours(-3);

    [Fact]
    public async Task Sync_creates_one_event_with_three_binary_variant_markets()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);

        var result = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(result.SyncRan);
        Assert.Equal(1, result.ReleasesDiscovered);
        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal(0, result.Failed);

        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseStatus.MarketsCreated, release.Status);
        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.Equal(0.2m, release.ForecastValueNum);

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        Assert.Equal(3, markets.Count);
        Assert.Single(await db.Events.AsNoTracking().ToListAsync());
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketTemplate.EconomicRelease, market.Template);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(Publish.AddMinutes(-5), market.ClosesAt);
            Assert.Equal(Publish, market.ExpectedResolutionAt);
            Assert.Equal(["yes", "no"], market.Outcomes.OrderBy(outcome => outcome.SortOrder).Select(outcome => outcome.Slug));
            Assert.Equal(MarketConstants.ProbabilityBasisPoints, market.Outcomes.Sum(outcome => outcome.InitialProbabilityBps));
        });

        var links = await db.EconomicReleaseMarkets.AsNoTracking().ToListAsync();
        Assert.Equal(3, links.Count);
        Assert.Equal(EconomicReleasePlanner.Variants.OrderBy(variant => variant),
            links.Select(link => link.Variant).OrderBy(variant => variant));

        // Each variant's YES probability is the documented table value and the three sum to one.
        var yesByVariant = links.ToDictionary(link => link.Variant,
            link => markets.Single(market => market.Id == link.MarketId).Outcomes.Single(outcome => outcome.Slug == "yes").InitialProbabilityBps);
        Assert.Equal(6_000, yesByVariant[EconomicReleaseVariant.Increase]);
        Assert.Equal(2_000, yesByVariant[EconomicReleaseVariant.Decrease]);
        Assert.Equal(2_000, yesByVariant[EconomicReleaseVariant.Unchanged]);
        Assert.Equal(MarketConstants.ProbabilityBasisPoints, yesByVariant.Values.Sum());

        Assert.Equal(3, await db.MarketCollaterals.CountAsync());
    }

    [Fact]
    public async Task Every_variant_market_can_mint_a_complete_set_from_two_opposing_participant_buys()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var buyer = await CreateFundedUserAsync(db, "buyer@premarex.test");
        var seller = await CreateFundedUserAsync(db, "counterparty@premarex.test");

        foreach (var market in await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync())
        {
            var yes = market.Outcomes.Single(outcome => outcome.Slug == "yes");
            var no = market.Outcomes.Single(outcome => outcome.Slug == "no");
            await orders.PlaceAsync(new PlaceOrderCommand(buyer, market.Id, yes.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
            var taker = await orders.PlaceAsync(new PlaceOrderCommand(seller, market.Id, no.Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 5, Guid.NewGuid()));

            Assert.Equal(5, taker.FilledQuantity);
        }

        Assert.Equal(3, await db.MarketCollaterals.CountAsync(x => x.OutstandingSets == 5));
        Assert.All(await db.Fills.AsNoTracking().ToListAsync(), fill => Assert.Equal(FillKind.CompleteSetMint, fill.Kind));
    }

    [Fact]
    public async Task A_release_without_usable_forecast_or_previous_is_stored_without_markets()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([
            HighImpact("1", "PPI m/m", "USD", "n/a", "-0.4%"),
            HighImpact("2", "CPI y/y", "EUR", "2.6%", "n/a"),
            HighImpact("3", "Trade Balance", "GBP", "about 2", "1")
        ]);

        var result = await CreateService(db, provider, new MutableClock(BeforePublish)).RunSyncCycleAsync();

        Assert.Equal(3, result.ReleasesDiscovered);
        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.Equal(3, result.Skipped);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
        var releases = await db.EconomicReleases.AsNoTracking().ToListAsync();
        Assert.All(releases, release =>
        {
            Assert.Equal(EconomicReleaseStatus.Discovered, release.Status);
            Assert.NotNull(release.SkipReason);
        });
    }

    [Fact]
    public async Task Low_impact_disallowed_country_and_non_english_entries_are_never_stored()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([
            new EconomicCalendarEntry("10", "PPI m/m", "USD", "low", Publish, "0.2%", "-0.4%", null),
            new EconomicCalendarEntry("11", "PPI m/m", "USD", "medium", Publish, "0.2%", "-0.4%", null),
            new EconomicCalendarEntry("12", "Official Cash Rate", "NZD", "high", Publish, "3.0%", "3.0%", null),
            new EconomicCalendarEntry("13", "Индекс цен", "USD", "high", Publish, "0.2%", "-0.4%", null)
        ]);

        var result = await CreateService(db, provider, new MutableClock(BeforePublish)).RunSyncCycleAsync();

        Assert.Equal(0, result.ReleasesDiscovered);
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_release_publishing_inside_the_minimum_lead_gets_no_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);

        // Betting would close at 12:25; with a fifteen-minute minimum lead, 12:11 is already too late.
        var result = await CreateService(db, provider, new MutableClock(Publish.AddMinutes(-14))).RunSyncCycleAsync();

        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.Equal(1, result.Skipped);
        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseStatus.Discovered, release.Status);
        Assert.Contains("too soon", release.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Re_running_the_sync_never_duplicates_a_release_event_or_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);

        var first = await CreateService(db, provider, clock).RunSyncCycleAsync();
        // A completed weekly epoch is not repeated, and the following epoch still finds nothing to duplicate.
        var sameEpoch = await CreateService(db, provider, clock).RunSyncCycleAsync();
        clock.Advance(TimeSpan.FromDays(7));
        var nextEpoch = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(first.SyncRan);
        Assert.False(sameEpoch.SyncRan);
        Assert.True(nextEpoch.SyncRan);
        Assert.Equal(0, nextEpoch.MarketGroupsCreated);
        Assert.Single(await db.EconomicReleases.AsNoTracking().ToListAsync());
        Assert.Single(await db.Events.AsNoTracking().ToListAsync());
        Assert.Equal(3, await db.Markets.CountAsync());
        Assert.Equal(3, await db.EconomicReleaseMarkets.CountAsync());
    }

    [Fact]
    public async Task New_and_legacy_baselines_link_to_the_public_archive_and_preserve_the_recorded_transport()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        const string transport = "http://economic-calendar:5000/api/forex/daily?day=13&month=8&year=2026";
        const string expected = "https://www.forexfactory.com/calendar?day=aug13.2026#detail=148387";
        var entry = HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%");
        var provider = new StubCalendarProvider([entry]) { Name = "forexfactory", ConfirmationUrl = transport };
        var worker = CreateService(db, provider, clock);
        await worker.RunSyncCycleAsync();
        provider.Entries = [entry with { ActualRaw = "0.1%" }];
        clock.Set(Publish);
        Assert.Equal(1, (await worker.RunMonitorCycleAsync()).ReleasesResolved);
        var resolution = await db.MarketResolutions.FirstAsync();
        Assert.Equal(expected, resolution.SourceUrl);
        using var evidence = JsonDocument.Parse(resolution.EvidenceJson);
        Assert.Equal(transport, evidence.RootElement.GetProperty("PrimarySourceUrl").GetString());
        // Simulate a baseline stored before this public mapping was deployed.
        db.Entry(resolution).Property(x => x.SourceUrl).CurrentValue = transport;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var detail = await new EfMarketQueryService(db, clock).GetMarketAsync(resolution.MarketId);
        Assert.Equal(expected, detail!.Resolution!.SourceUrl);
        Assert.Equal(transport, (await db.MarketResolutions.AsNoTracking().SingleAsync(r => r.Id == resolution.Id)).SourceUrl);
    }

    [Fact]
    public async Task A_cycle_deadline_preserves_completed_days_and_restarts_on_the_next_page()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var first = EconomicCalendarClock.ToProviderDate(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("111", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        var settings = Configuration(true, new Dictionary<string, string?> { ["EconomicCalendar:SyncHorizonDays"] = "28" });
        EfEconomicCalendarAutomationService Worker() => new(db, RealOrders(db, clock), provider, settings, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance);
        using var cutoff = new CancellationTokenSource();
        provider.BeforeDay = day => { if (day == first.AddDays(22)) cutoff.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker().RunSyncCycleAsync(cutoff.Token));
        var progress = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.Null(progress.CompletedEpoch);
        Assert.Equal(22, progress.ScannedDates!.Length);
        Assert.Equal(3, await db.Markets.CountAsync());

        db.ChangeTracker.Clear();
        provider.BeforeDay = null;
        clock.Advance(TimeSpan.FromDays(1));
        var resumed = await Worker().RunSyncCycleAsync();
        Assert.Equal(6, resumed.DaysFetched);
        Assert.Equal(0, resumed.Failed);
        Assert.Equal(0, resumed.MarketGroupsCreated);
        progress = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.NotNull(progress.CompletedEpoch);
        Assert.Null(progress.ScannedDates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_release_moved_to_another_provider_day_resolves_on_its_frozen_basis(bool rediscovered)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var initial = HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%");
        var moved = Publish.AddDays(1);
        var provider = new StubCalendarProvider([initial]);
        var service = CreateService(db, provider, clock);
        await service.RunSyncCycleAsync();
        // Some calendars keep a placeholder on the original day after moving the occurrence.
        provider.Entries = [initial, initial with { PublishTime = moved, PreviousRaw = "0.5%", ActualRaw = "0.1%" }];
        if (rediscovered)
        {
            await ClearSyncStateAsync(db);
            clock.Set(moved.AddHours(-3));
            await service.RunSyncCycleAsync();
        }
        clock.Set(moved.AddMinutes(-1));
        await service.RunMonitorCycleAsync();
        Assert.Empty(await db.MarketResolutions.ToListAsync());
        clock.Set(moved.AddMinutes(2));
        var monitor = await service.RunMonitorCycleAsync();
        Assert.Equal(1, monitor.ReleasesResolved);
        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(Publish, release.PublishTime);
        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.Equal(0.5m, release.ObservedPreviousValueNum);
        Assert.Equal(EconomicReleaseDirection.Up, release.Result);
        Assert.All(await db.Markets.ToListAsync(), m => Assert.Equal(Publish, m.ExpectedResolutionAt));
    }

    [Fact]
    public async Task A_later_sync_records_provider_drift_without_moving_the_traded_basis()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        // The provider now reports a revised previous value and a later publish time for the same release.
        provider.Entries =
        [
            new EconomicCalendarEntry("148387", "PPI m/m", "USD", "high", Publish.AddMinutes(60), "0.2%", "-0.1%", null)
        ];
        // The weekly epoch marker is cleared so the same horizon is refreshed while the release is still ahead.
        await ClearSyncStateAsync(db);
        clock.Advance(TimeSpan.FromMinutes(1));
        var resync = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(resync.SyncRan);
        Assert.Equal(0, resync.MarketGroupsCreated);
        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(Publish, release.PublishTime);
        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.NotNull(release.ProviderDriftNote);
        Assert.Contains("publish time moved", release.ProviderDriftNote, StringComparison.Ordinal);
        Assert.Contains("previous value revised", release.ProviderDriftNote, StringComparison.Ordinal);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market =>
        {
            Assert.Equal(Publish.AddMinutes(-5), market.ClosesAt);
            Assert.Equal(Publish, market.ExpectedResolutionAt);
        });
    }

    [Fact]
    public async Task One_entry_the_domain_refuses_does_not_cost_the_sync_its_other_releases()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([
            HighImpact(new string('9', 40), "CPI y/y", "USD", "2.6%", "2.4%"),
            HighImpact("151505", "PPI m/m", "USD", "0.2%", "-0.4%")
        ]);

        var result = await CreateService(db, provider, new MutableClock(BeforePublish)).RunSyncCycleAsync();

        Assert.Equal(1, result.ReleasesDiscovered);
        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Equal("151505", (await db.EconomicReleases.AsNoTracking().SingleAsync()).ExternalId);
    }

    [Fact]
    public async Task An_unusable_reading_does_not_cost_the_sync_its_other_releases()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([
            // A forecast string longer than the stored raw value: the domain refuses it after the release is created.
            HighImpact("151100", "CPI y/y", "USD", new string('9', 80), "2.4%"),
            HighImpact("151505", "PPI m/m", "USD", "0.2%", "-0.4%")
        ]);

        var result = await CreateService(db, provider, new MutableClock(BeforePublish)).RunSyncCycleAsync();

        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.MarketGroupsCreated);
        Assert.Equal("151505", (await db.EconomicReleases.AsNoTracking().SingleAsync()).ExternalId);
    }

    [Fact]
    public async Task An_all_empty_horizon_is_a_retryable_sync_failure_and_never_completes_the_epoch()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([]);
        var service = CreateService(db, provider, clock);

        var result = await service.RunSyncCycleAsync();
        var immediateRetry = await service.RunSyncCycleAsync();

        Assert.True(result.SyncRan);
        Assert.Equal(1, result.DaysFetched);
        Assert.Equal(1, result.Failed);
        Assert.False(immediateRetry.SyncRan);
        Assert.Equal(1, provider.DayFetches);
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());
        var sync = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.Null(sync.CompletedEpoch);
        Assert.Equal(1, sync.Attempts);
        Assert.Contains("zero readable rows", sync.LastError, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromSeconds(60));
        var retryAfterBackoff = await service.RunSyncCycleAsync();

        Assert.True(retryAfterBackoff.SyncRan);
        Assert.Equal(1, retryAfterBackoff.Failed);
        Assert.Equal(2, provider.DayFetches);
        sync = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.Null(sync.CompletedEpoch);
        Assert.Equal(2, sync.Attempts);
    }

    [Fact]
    public async Task A_readable_horizon_filtered_out_by_product_rules_still_completes_the_epoch()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([
            new EconomicCalendarEntry("10", "PPI m/m", "USD", "low", Publish, "0.2%", "-0.4%", null),
            new EconomicCalendarEntry("11", "PPI m/m", "NZD", "high", Publish, "0.2%", "-0.4%", null),
            new EconomicCalendarEntry("12", "Индекс цен", "USD", "high", Publish, "0.2%", "-0.4%", null)
        ]);

        var result = await CreateService(db, provider, clock).RunSyncCycleAsync();

        Assert.True(result.SyncRan);
        Assert.Equal(1, result.DaysFetched);
        Assert.Equal(0, result.ReleasesDiscovered);
        Assert.Equal(0, result.Failed);
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());
        var sync = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicCalendarSyncSchedule.CurrentEpoch(BeforePublish), sync.CompletedEpoch);
        Assert.Equal(0, sync.Attempts);
        Assert.Null(sync.LastError);
    }

    [Fact]
    public async Task An_unattached_event_slug_keeps_the_weekly_epoch_open()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        var category = Category.Create("economy", "Экономика");
        db.Categories.Add(category);
        db.Events.Add(PredictionEvent.Create(category.Id,
            EconomicReleasePlanner.EventSlug("mock", "148387"), "Squatting event", null, BeforePublish));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await CreateService(db, provider, clock).RunSyncCycleAsync();

        // The release needs an operator, so the epoch must stay open and retry rather than silently completing.
        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.Equal(1, result.Failed);
        Assert.Contains("already uses the slug",
            (await db.EconomicReleases.AsNoTracking().SingleAsync()).SkipReason, StringComparison.Ordinal);
        var sync = await db.EconomicCalendarSyncStates.AsNoTracking().SingleAsync();
        Assert.Null(sync.CompletedEpoch);
        Assert.Equal(1, sync.Attempts);
    }

    [Fact]
    public async Task Platform_safe_stop_blocks_new_market_creation()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var safety = await db.PlatformSafetyStates.SingleAsync();
        safety.StopForReconciliationDrift(Guid.NewGuid(), ["collateral drift"], BeforePublish);
        await db.SaveChangesAsync();
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);

        var result = await CreateService(db, provider, new MutableClock(BeforePublish)).RunSyncCycleAsync();

        Assert.Equal(0, result.MarketGroupsCreated);
        Assert.Equal(1, result.Failed);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
        Assert.Equal(EconomicReleaseStatus.Discovered, (await db.EconomicReleases.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task A_disabled_automation_does_nothing_at_all()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        var service = CreateService(db, provider, new MutableClock(BeforePublish), enabled: false);

        var sync = await service.RunSyncCycleAsync();
        var monitor = await service.RunMonitorCycleAsync();

        Assert.False(sync.Enabled);
        Assert.False(monitor.Enabled);
        Assert.Equal(0, provider.DayFetches);
        Assert.Empty(await db.EconomicReleases.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData(-1, MarketStatus.Open)]
    [InlineData(0, MarketStatus.Closed)]
    [InlineData(1, MarketStatus.Closed)]
    public async Task Betting_closes_exactly_at_the_cutoff_boundary(int secondsFromBoundary, MarketStatus expected)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        clock.Set(Publish.AddMinutes(-5).AddSeconds(secondsFromBoundary));
        await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(expected, market.Status));
    }

    [Fact]
    public async Task Closing_expires_resting_orders_and_releases_their_holds()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var trader = await CreateFundedUserAsync(db, "resting@premarex.test");
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).FirstAsync();
        var yes = market.Outcomes.Single(outcome => outcome.Slug == "yes");
        await orders.PlaceAsync(new PlaceOrderCommand(trader, market.Id, yes.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 3_000, 4, Guid.NewGuid()));
        var reservedBefore = (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == trader)).ReservedAtoms;

        clock.Set(Publish.AddMinutes(-5));
        var monitor = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(3, monitor.MarketsClosed);
        Assert.True(reservedBefore > 0);
        Assert.Equal(0, (await db.WalletAccounts.AsNoTracking().SingleAsync(x => x.Id == trader)).ReservedAtoms);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Flag_off_group_close_failure_leaves_every_variant_closing_and_retry_closes_all_together(int failedOrder)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        var realOrders = RealOrders(db, clock);
        var trader = await CreateFundedUserAsync(db, "partial-close@premarex.test");
        var markets = await db.Markets.AsNoTracking().Include(market => market.Outcomes)
            .OrderBy(market => market.Id).Take(2).ToListAsync();
        foreach (var market in markets)
        {
            await realOrders.PlaceAsync(new PlaceOrderCommand(trader, market.Id,
                market.Outcomes.Single(outcome => outcome.Slug == "yes").Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 3_000, 4, Guid.NewGuid()));
        }

        clock.Set(Publish.AddMinutes(-5));
        var generic = new EfMarketLifecycleAutomationService(db, realOrders, clock,
            NullLogger<EfMarketLifecycleAutomationService>.Instance);
        Assert.Equal(0, (await generic.RunCycleAsync(10)).Scanned);

        var interruptedExpirations = new FailOnceExpirationOrderService(realOrders, failureAt: failedOrder);
        var disabledConfiguration = Configuration(false, new Dictionary<string, string?>
        {
            // Provider-facing settings are irrelevant while disabled and cannot be allowed to strand close risk.
            ["EconomicCalendar:Epsilon"] = "invalid-disabled-value"
        });
        var failed = await new EfEconomicCalendarAutomationService(db, interruptedExpirations, provider,
            disabledConfiguration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance)
            .RunMonitorCycleAsync();

        Assert.False(failed.Enabled);
        Assert.True(failed.LockAcquired);
        Assert.Equal(0, failed.MarketsClosed);
        Assert.Equal(1, failed.Failed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Closing, market.Status));
        var afterFailure = await db.Orders.AsNoTracking().OrderBy(order => order.Id).ToListAsync();
        Assert.Single(afterFailure, order => order.Status == OrderStatus.Expired);
        Assert.Single(afterFailure, order => order.Status == OrderStatus.Open);

        var retried = await new EfEconomicCalendarAutomationService(db, realOrders, provider,
            disabledConfiguration, clock, NullLogger<EfEconomicCalendarAutomationService>.Instance)
            .RunMonitorCycleAsync();

        Assert.False(retried.Enabled);
        Assert.Equal(3, retried.MarketsClosed);
        Assert.Equal(0, retried.Failed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
        Assert.All(await db.Orders.AsNoTracking().ToListAsync(),
            order => Assert.Equal(OrderStatus.Expired, order.Status));
        Assert.Equal(0, provider.ConfirmedFetches);
    }

    [Theory]
    [InlineData("0.0%", EconomicReleaseDirection.Up, EconomicReleaseVariant.Increase)]
    [InlineData("-0.5%", EconomicReleaseDirection.Down, EconomicReleaseVariant.Decrease)]
    [InlineData("-0.4%", EconomicReleaseDirection.Unchanged, EconomicReleaseVariant.Unchanged)]
    public async Task Resolution_compares_the_actual_with_the_previous_value_and_exactly_one_variant_wins(
        string actualRaw, EconomicReleaseDirection direction, EconomicReleaseVariant winningVariant)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", actualRaw)];
        clock.Set(Publish.AddMinutes(1));
        var monitor = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(3, monitor.MarketsClosed);
        Assert.Equal(1, monitor.ActualsObserved);
        Assert.Equal(1, monitor.ReleasesResolved);

        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseStatus.Resolved, release.Status);
        Assert.Equal(direction, release.Result);

        var links = await db.EconomicReleaseMarkets.AsNoTracking().ToListAsync();
        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).ToListAsync();
        Assert.Equal(3, resolutions.Count);
        var outcomes = await db.Outcomes.AsNoTracking().ToListAsync();
        var winners = new List<EconomicReleaseVariant>();
        foreach (var resolution in resolutions)
        {
            Assert.Equal(ResolutionStatus.Confirmed, resolution.Status);
            Assert.Equal(ResolutionMethod.MockEconomicRelease, resolution.Method);
            Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Sum(payout => payout.PayoutAtoms));
            var winner = outcomes.Single(outcome => outcome.Id == resolution.WinningOutcomeId);
            var variant = links.Single(link => link.MarketId == resolution.MarketId).Variant;
            if (winner.Slug == "yes") winners.Add(variant);
            Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Single(payout => payout.OutcomeId == winner.Id).PayoutAtoms);
        }

        Assert.Equal([winningVariant], winners);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Resolving, market.Status));
        Assert.Equal(3, await db.EconomicReleaseMarkets.CountAsync(x => x.ResolutionId != null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Accepted_dispute_revises_all_three_siblings_with_two_signatures_and_preserves_the_baseline(bool postgres)
    {
        await using var database = postgres ? await PostgresEconomicCalendarSchemaTests.EconomicCalendarDatabase.TryCreateAsync() : null;
        if (postgres && database is null) return;
        await using var db = database?.CreateDbContext() ?? CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();
        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "0.5%")];
        clock.Set(Publish.AddMinutes(1));
        await CreateService(db, provider, clock).RunMonitorCycleAsync();
        var original = await db.EconomicReleases.AsNoTracking().SingleAsync();
        var baselines = await db.MarketResolutions.AsNoTracking().ToListAsync();
        var proposer = await db.AdminAccounts.Select(a => a.Id).SingleAsync();
        var confirmer = TestAdmins.Platform("verifier@premarex.test", "Verifier", clock.GetUtcNow());
        confirmer.SetPasswordHash("test-password-hash", BeforePublish);
        var user = User.RegisterExternal("disputant@premarex.test", "Disputant", BeforePublish);
        var wallet = WalletAccount.CreateUser(user.Id, BeforePublish);
        var dispute = MarketDispute.Submit(original.PredictionEventId!.Value, baselines[0].MarketId, baselines[0].Id,
            user.Id, wallet.Id, Guid.NewGuid(), "The official release has been revised", 10, 20_000, "{}", clock.GetUtcNow(),
            clock.GetUtcNow().AddMinutes(5));
        dispute.Accept(proposer, "Corrected official actual", clock.GetUtcNow());
        var incident = ResolutionIncident.OpenForAcceptedDispute(baselines[0].MarketId, baselines[0].Id,
            dispute.Id, proposer, "Corrected official actual", clock.GetUtcNow());
        db.AddRange(confirmer, user, wallet, dispute, incident);
        await db.SaveChangesAsync();
        var reviews = new EfGroupResolutionReviewService(db, null!, clock);
        var request = new GroupReviewRequest("Revised official publication", "-0.8", "https://official.example/release", incident.Id);
        var id = await reviews.ProposeAsync(baselines[1].MarketId, request, proposer, default);
        Assert.Equal(id, await reviews.ProposeAsync(baselines[2].MarketId, request, proposer, default));
        Assert.Equal("second_admin_required", (await Assert.ThrowsAsync<DomainException>(() =>
            reviews.ConfirmAsync(baselines[0].MarketId, id, proposer, default))).Message);
        var secondUser = User.RegisterExternal("another-disputant@premarex.test", "Second participant", BeforePublish);
        var secondWallet = WalletAccount.CreateUser(secondUser.Id, BeforePublish);
        var later = MarketDispute.Submit(original.PredictionEventId.Value, baselines[1].MarketId, baselines[1].Id,
            secondUser.Id, secondWallet.Id, Guid.NewGuid(), "New related dispute submitted after the first signature",
            10, 20_000, "{}", clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(5));
        later.DeferBond();
        db.AddRange(secondUser, secondWallet, later);
        await db.SaveChangesAsync();
        Assert.Equal("group_review_changed", (await Assert.ThrowsAsync<DomainException>(() =>
            reviews.ConfirmAsync(baselines[2].MarketId, id, confirmer.Id, default))).Message);
        Assert.Empty(await db.Set<ResolutionCorrection>().AsNoTracking().ToListAsync());
        var supersededId = id;
        id = await reviews.ProposeAsync(baselines[1].MarketId, request, proposer, default);
        Assert.NotEqual(supersededId, id);
        await reviews.ConfirmAsync(baselines[2].MarketId, id, confirmer.Id, default);
        await reviews.ConfirmAsync(baselines[0].MarketId, id, confirmer.Id, default);
        var corrections = await db.Set<ResolutionCorrection>().Include(r => r.Payouts).ToListAsync();
        Assert.Equal(3, corrections.Count);
        var yes = await db.Outcomes.Where(o => o.Slug == "yes").Select(o => o.Id).ToListAsync();
        var paying = Assert.Single(corrections, c => yes.Contains(c.WinningOutcomeId!.Value));
        Assert.Equal(EconomicReleaseVariant.Decrease, (await db.EconomicReleaseMarkets.SingleAsync(l => l.MarketId == paying.MarketId)).Variant);
        Assert.All(corrections, c => {
            Assert.Equal(ResolutionCorrectionStatus.Confirmed, c.Status);
            Assert.Equal(MarketConstants.PayoutAtoms, c.Payouts.Sum(p => p.PayoutAtoms));
        });
        var publicMarket = await new PredictionMarket.Infrastructure.Markets.EfMarketQueryService(db, clock).GetMarketAsync(paying.MarketId);
        Assert.Equal(EconomicReleaseDirection.Down, publicMarket!.EconomicRelease!.Result);
        Assert.Equal("-0.8%", publicMarket.EconomicRelease.ActualValueRaw);
        Assert.Equal(original.EvidenceJson, (await db.EconomicReleases.AsNoTracking().SingleAsync()).EvidenceJson);
        Assert.False(await db.Set<ResolutionIncident>().AnyAsync(i => i.Status == ResolutionIncidentStatus.Open));
        var closedDisputes = await db.Set<MarketDispute>().AsNoTracking().ToListAsync();
        Assert.Equal(2, closedDisputes.Count);
        Assert.All(closedDisputes, d => {
            Assert.Equal(MarketDisputeStatus.Resolved, d.Status);
            Assert.Equal(DisputeBondStatus.Released, d.BondStatus);
        });
    }

    [Fact]
    public async Task Resolution_uses_the_frozen_previous_value_even_after_the_provider_revises_it()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        // The observed release publishes 0.0% and revises previous upward to -0.1%. Against the revised value the
        // move would still be up, but the frozen -0.4% is what participants traded on and must decide the payout.
        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.1%", "-0.2%")];
        clock.Set(Publish.AddMinutes(1));
        await CreateService(db, provider, clock).RunMonitorCycleAsync();

        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.Equal(-0.1m, release.ObservedPreviousValueNum);
        Assert.Equal(EconomicReleaseDirection.Up, release.Result);

        // Evidence is asserted as a document because PostgreSQL stores it as jsonb and normalises the text form.
        using var evidence = JsonDocument.Parse(
            await db.MarketResolutions.AsNoTracking().Select(x => x.EvidenceJson).FirstAsync());
        Assert.True(evidence.RootElement.GetProperty("PreviousRevisedAfterCreation").GetBoolean());
        Assert.False(evidence.RootElement.GetProperty("ForecastUsedInResolution").GetBoolean());
        Assert.Equal("-0.4%", evidence.RootElement.GetProperty("FrozenPreviousRaw").GetString());
        Assert.Equal("-0.1%", evidence.RootElement.GetProperty("ObservedPreviousRaw").GetString());
        Assert.Equal(-0.4m, evidence.RootElement.GetProperty("FrozenPreviousNum").GetDecimal());
    }

    [Fact]
    public async Task Resolution_uses_the_tolerance_frozen_at_creation_not_the_current_configuration()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("55", "CPI y/y", "USD", "2.6%", "2.4%")]);
        var atCreation = Configuration(true, new Dictionary<string, string?>
        {
            ["EconomicCalendar:EpsilonOverrides:InflationCpiYoY"] = "0.001"
        });
        await new EfEconomicCalendarAutomationService(db, RealOrders(db, clock), provider, atCreation, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance).RunSyncCycleAsync();

        Assert.Equal(0.001m, (await db.EconomicReleases.AsNoTracking().SingleAsync()).EpsilonUsed);

        // The operator widens the tolerance after the market is trading. The published rules quote 0.001, so 2.43%
        // against 2.4% must still resolve Up rather than Unchanged.
        var afterRestart = Configuration(true, new Dictionary<string, string?>
        {
            ["EconomicCalendar:EpsilonOverrides:InflationCpiYoY"] = "0.1"
        });
        provider.Entries = [HighImpact("55", "CPI y/y", "USD", "2.6%", "2.4%", "2.43%")];
        clock.Set(Publish.AddMinutes(1));
        await new EfEconomicCalendarAutomationService(db, RealOrders(db, clock), provider, afterRestart, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance).RunMonitorCycleAsync();

        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseDirection.Up, release.Result);
        Assert.Equal(0.001m, release.EpsilonUsed);
    }

    [Fact]
    public async Task Nothing_resolves_before_the_publication_boundary()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        // The provider already exposes an actual value, but the boundary has not been reached.
        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "0.0%")];
        clock.Set(Publish.AddSeconds(-1));
        var monitor = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(0, monitor.ActualsObserved);
        Assert.Equal(0, monitor.ReleasesResolved);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Null((await db.EconomicReleases.AsNoTracking().SingleAsync()).ActualValueNum);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("+")]
    [InlineData("+-1")]
    public async Task An_unreadable_actual_value_stalls_the_release_and_never_voids_it(string? actual)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", actual)]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        clock.Set(Publish.AddMinutes(11));
        var stalledCycle = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(1, stalledCycle.ReleasesStalled);
        Assert.Equal(0, stalledCycle.ReleasesResolved);
        var stalled = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseStatus.Stalled, stalled.Status);
        Assert.NotNull(stalled.LastError);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Closed, market.Status));

        // A late arrival still resolves the release; the stall is a waiting state, not a terminal one.
        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "0.1%")];
        clock.Set(Publish.AddMinutes(30));
        var recovered = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(1, recovered.ReleasesResolved);
        Assert.Equal(EconomicReleaseStatus.Resolved, (await db.EconomicReleases.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task A_provider_failure_is_retryable_and_never_selects_a_direction()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        provider.ConfirmedError = "provider timed out";
        clock.Set(Publish.AddMinutes(1));
        var monitor = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(0, monitor.ActualsObserved);
        Assert.Equal(1, monitor.Retried);
        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Null(release.Result);
        Assert.Equal(1, release.Attempts);
        Assert.Contains("provider timed out", release.LastError, StringComparison.Ordinal);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Observation_backlog_prioritizes_new_work_over_one_hundred_older_due_retries()
    {
        await using var db = CreateDb();
        var now = Publish.AddMinutes(1);
        for (var index = 0; index < 100; index++)
        {
            db.EconomicReleases.Add(BacklogRelease(
                $"obs-old-{index:D3}", Publish.AddHours(-2).AddSeconds(index), now,
                hasActual: false, lastAttemptAt: now.AddMinutes(-3).AddSeconds(index)));
        }

        db.EconomicReleases.Add(BacklogRelease(
            "obs-fresh", Publish, now, hasActual: false, lastAttemptAt: null));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var provider = new StubCalendarProvider([
            HighImpact("obs-fresh", "PPI m/m", "USD", "0.2%", "-0.4%", "0.1%")
        ]);
        var clock = new MutableClock(now);

        await CreateService(db, provider, clock).RunMonitorCycleAsync();

        var fresh = await db.EconomicReleases.AsNoTracking().SingleAsync(release => release.ExternalId == "obs-fresh");
        Assert.Equal(0.1m, fresh.ActualValueNum);
        // With no admin actor, the resolution pass schedules exactly one retry for the newly observed release.
        Assert.Equal(1, fresh.Attempts);
        var oldAttempts = await db.EconomicReleases.AsNoTracking()
            .Where(release => release.ExternalId.StartsWith("obs-old-"))
            .Select(release => release.Attempts)
            .ToListAsync();
        Assert.Equal(99, oldAttempts.Count(attempts => attempts == 2));
        Assert.Single(oldAttempts, attempts => attempts == 1);

        var retryAt = fresh.LastAttemptAt;
        var second = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(1, second.Retried);
        fresh = await db.EconomicReleases.AsNoTracking().SingleAsync(release => release.ExternalId == "obs-fresh");
        Assert.Equal(1, fresh.Attempts);
        Assert.Equal(retryAt, fresh.LastAttemptAt);
    }

    [Fact]
    public async Task Resolution_backlog_prioritizes_new_work_over_one_hundred_older_due_retries()
    {
        await using var db = CreateDb();
        var now = Publish.AddMinutes(1);
        for (var index = 0; index < 100; index++)
        {
            db.EconomicReleases.Add(BacklogRelease(
                $"resolve-old-{index:D3}", Publish.AddHours(-2).AddSeconds(index), now,
                hasActual: true, lastAttemptAt: now.AddMinutes(-3).AddSeconds(index)));
        }

        db.EconomicReleases.Add(BacklogRelease(
            "resolve-fresh", Publish, now, hasActual: true, lastAttemptAt: null));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var provider = new StubCalendarProvider([]);
        var clock = new MutableClock(now);

        var first = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(100, first.Retried);
        var fresh = await db.EconomicReleases.AsNoTracking()
            .SingleAsync(release => release.ExternalId == "resolve-fresh");
        Assert.Equal(1, fresh.Attempts);
        var oldAttempts = await db.EconomicReleases.AsNoTracking()
            .Where(release => release.ExternalId.StartsWith("resolve-old-"))
            .Select(release => release.Attempts)
            .ToListAsync();
        Assert.Equal(99, oldAttempts.Count(attempts => attempts == 2));
        Assert.Single(oldAttempts, attempts => attempts == 1);

        var retryAt = fresh.LastAttemptAt;
        var second = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(1, second.Retried);
        fresh = await db.EconomicReleases.AsNoTracking()
            .SingleAsync(release => release.ExternalId == "resolve-fresh");
        Assert.Equal(1, fresh.Attempts);
        Assert.Equal(retryAt, fresh.LastAttemptAt);
    }

    [Fact]
    public async Task A_non_numeric_actual_value_does_not_resolve_anything()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "pending")];
        clock.Set(Publish.AddMinutes(1));
        var monitor = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(0, monitor.ActualsObserved);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Contains("not numeric", (await db.EconomicReleases.AsNoTracking().SingleAsync()).LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolution_is_idempotent_across_repeated_monitor_cycles()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        provider.Entries = [HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "0.0%")];
        clock.Set(Publish.AddMinutes(1));
        await CreateService(db, provider, clock).RunMonitorCycleAsync();
        clock.Set(Publish.AddMinutes(2));
        var second = await CreateService(db, provider, clock).RunMonitorCycleAsync();

        Assert.Equal(0, second.ReleasesResolved);
        Assert.Equal(3, await db.MarketResolutions.CountAsync());
        Assert.Equal(EconomicReleaseDirection.Up, (await db.EconomicReleases.AsNoTracking().SingleAsync()).Result);
    }

    [Fact]
    public async Task Resolution_waits_when_a_variant_market_has_not_closed_yet()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("148387", "PPI m/m", "USD", "0.2%", "-0.4%", "0.0%")]);
        await CreateService(db, provider, clock).RunSyncCycleAsync();

        clock.Set(Publish.AddMinutes(1));
        var release = await db.EconomicReleases.SingleAsync();
        release.MarkAwaitingActual(clock.GetUtcNow());
        release.RecordActual("0.0%", 0m, "-0.4%", -0.4m, null, null, clock.GetUtcNow());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var outcome = await CreateService(db, provider, clock)
            .PersistResolutionAsync(release.Id, (await db.AdminAccounts.AsNoTracking().FirstAsync()).Id,
                EconomicCalendarSettings.Read(Configuration(true)), CancellationToken.None);

        Assert.Equal(EfEconomicCalendarAutomationService.ResolutionOutcome.Retry, outcome);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Contains("must be closed", (await db.EconomicReleases.AsNoTracking().SingleAsync()).LastError, StringComparison.Ordinal);

        var deferred = await CreateService(db, provider, clock)
            .PersistResolutionAsync(release.Id, (await db.AdminAccounts.AsNoTracking().FirstAsync()).Id,
                EconomicCalendarSettings.Read(Configuration(true)), CancellationToken.None);

        Assert.Equal(EfEconomicCalendarAutomationService.ResolutionOutcome.AlreadyDone, deferred);
        Assert.Equal(1, (await db.EconomicReleases.AsNoTracking().SingleAsync()).Attempts);
    }

    [Fact]
    public async Task Epsilon_can_make_a_small_move_count_as_unchanged()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(BeforePublish);
        var provider = new StubCalendarProvider([HighImpact("55", "CPI y/y", "USD", "2.6%", "2.4%")]);
        var configuration = Configuration(true, new Dictionary<string, string?>
        {
            ["EconomicCalendar:EpsilonOverrides:InflationCpiYoY"] = "0.05"
        });
        await new EfEconomicCalendarAutomationService(db, RejectingOrders(db, clock), provider, configuration, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance).RunSyncCycleAsync();

        provider.Entries = [HighImpact("55", "CPI y/y", "USD", "2.6%", "2.4%", "2.43%")];
        clock.Set(Publish.AddMinutes(1));
        await new EfEconomicCalendarAutomationService(db, RealOrders(db, clock), provider, configuration, clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance).RunMonitorCycleAsync();

        var release = await db.EconomicReleases.AsNoTracking().SingleAsync();
        Assert.Equal(EconomicReleaseDirection.Unchanged, release.Result);
        Assert.Equal(0.05m, release.EpsilonUsed);
    }

    // ---------------------------------------------------------------- fixtures

    private static EconomicCalendarEntry HighImpact(string externalId, string name, string currency,
        string forecast, string previous, string? actual = null) =>
        new(externalId, name, currency, "high", Publish, forecast, previous, actual);

    private static EconomicRelease BacklogRelease(
        string externalId,
        DateTimeOffset publishTime,
        DateTimeOffset now,
        bool hasActual,
        DateTimeOffset? lastAttemptAt)
    {
        var createdAt = publishTime.AddHours(-6);
        var release = EconomicRelease.Create("mock", externalId, "PPI m/m", EconomicReleaseCountry.US, "USD",
            EconomicReleaseEventType.Other, publishTime, createdAt);
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, publishTime,
            "0.2%", 0.2m, "-0.4%", -0.4m, createdAt);
        release.AttachMarketGroup(Guid.NewGuid(), 0.000000001m, createdAt);
        release.MarkAwaitingActual(createdAt);
        if (hasActual)
            release.RecordActual("0.1%", 0.1m, "-0.4%", -0.4m,
                "mock://primary", "mock://verification", now.AddSeconds(-1));
        if (lastAttemptAt is { } attemptedAt)
            release.ScheduleRetry("Existing due retry.", attemptedAt.AddMinutes(1), attemptedAt);
        return release;
    }

    private static IConfiguration Configuration(bool enabled, IDictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["EconomicCalendar:Enabled"] = enabled ? "true" : "false",
            ["EconomicCalendar:Mode"] = "Mock",
            ["EconomicCalendar:SyncHorizonDays"] = "1"
        };
        if (extra is not null)
            foreach (var pair in extra) values[pair.Key] = pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EfEconomicCalendarAutomationService CreateService(
        PredictionMarketDbContext db, IEconomicCalendarProvider provider, TimeProvider clock, bool enabled = true) =>
        new(db, RealOrders(db, clock), provider, Configuration(enabled), clock,
            NullLogger<EfEconomicCalendarAutomationService>.Instance);

    private static IOrderCommandService RealOrders(PredictionMarketDbContext db, TimeProvider clock) =>
        new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());

    private static IOrderCommandService RejectingOrders(PredictionMarketDbContext db, TimeProvider clock) =>
        RealOrders(db, clock);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"economic-calendar-{Guid.NewGuid():N}")
            .Options);

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db)
    {
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", BeforePublish);
        admin.SetPasswordHash("test-password-hash", BeforePublish);
        db.AdminAccounts.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", BeforePublish));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", BeforePublish));
        if (!await db.PlatformSafetyStates.AnyAsync()) db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(BeforePublish));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task ClearSyncStateAsync(PredictionMarketDbContext db)
    {
        db.ChangeTracker.Clear();
        db.EconomicCalendarSyncStates.RemoveRange(await db.EconomicCalendarSyncStates.ToListAsync());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Guid> CreateFundedUserAsync(PredictionMarketDbContext db, string email)
    {
        var user = User.Register(email, email.Split('@')[0], BeforePublish);
        var wallet = WalletAccount.CreateUser(user.Id, BeforePublish);
        wallet.Credit(1_000_000, BeforePublish);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return wallet.Id;
    }

    private sealed class StubCalendarProvider(IReadOnlyList<EconomicCalendarEntry> entries) : IEconomicCalendarProvider
    {
        public string Name { get; init; } = "mock";
        public string ConfirmationUrl { get; init; } = "mock://primary";
        public IReadOnlyList<EconomicCalendarEntry> Entries { get; set; } = entries;
        public string? DayError { get; set; }
        public string? ConfirmedError { get; set; }
        public int DayFetches { get; private set; }
        public int ConfirmedFetches { get; private set; }
        public Action<DateOnly>? BeforeDay { get; set; }

        public Task<EconomicCalendarFetchResult> FetchDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default)
        {
            DayFetches++;
            BeforeDay?.Invoke(calendarDate);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(DayError is null
                ? EconomicCalendarFetchResult.Available(ForDate(calendarDate), "mock://primary", "mock://verification")
                : EconomicCalendarFetchResult.Retryable(DayError));
        }

        public Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default)
        {
            ConfirmedFetches++;
            return Task.FromResult(ConfirmedError is null
                ? EconomicCalendarFetchResult.Available(ForDate(calendarDate), ConfirmationUrl, "mock://verification")
                : EconomicCalendarFetchResult.Retryable(ConfirmedError));
        }

        private IReadOnlyList<EconomicCalendarEntry> ForDate(DateOnly calendarDate) =>
            Entries.Where(entry => EconomicCalendarClock.ToProviderDate(entry.PublishTime) == calendarDate).ToArray();
    }

    private sealed class FailOnceExpirationOrderService(IOrderCommandService inner, int failureAt) : IOrderCommandService
    {
        private int _expirationCalls;

        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            inner.PlaceAsync(command, cancellationToken);

        public Task<CancelOrderResult?> CancelAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default) => inner.CancelAsync(accountId, orderId, cancellationToken);

        public Task<CancelOrderResult?> ExpireAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _expirationCalls) == failureAt)
                throw new InvalidOperationException("Injected group expiration failure.");
            return inner.ExpireAsync(accountId, orderId, cancellationToken);
        }
    }
}
