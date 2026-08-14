using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Every automated occurrence owns its own event, and only a genuinely grouped event is browsable as one.
/// </summary>
public sealed class EventGroupingProvisioningTests
{
    private static readonly DateTimeOffset HourStart = new(2026, 8, 13, 14, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WithinGrace = HourStart.AddSeconds(30);
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 18, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Two_hourly_symbols_of_one_window_no_longer_share_a_container_event()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        var service = CreateHourlyService(db, new FixedPeriodStart(new Dictionary<string, decimal>
        {
            ["BTC-USDT"] = 118_500m,
            ["ETH-USDT"] = 3_500m
        }), WithinGrace);

        var created = await service.EnsureCurrentMarketsAsync(
            new HourlyAutomationSettings(true, ["BTC-USDT", "ETH-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            CancellationToken.None);

        Assert.Equal(2, created);
        var events = await db.Events.AsNoTracking().ToListAsync();
        var markets = await db.Markets.AsNoTracking().ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal(2, markets.Count);
        Assert.Equal(2, markets.Select(market => market.EventId).Distinct().Count());
        Assert.Equal(
            [
                HourlyWindowPlanner.LiveEventSlug("BTC-USDT", HourStart),
                HourlyWindowPlanner.LiveEventSlug("ETH-USDT", HourStart)
            ],
            events.Select(x => x.Slug).OrderBy(slug => slug, StringComparer.Ordinal));
        Assert.All(events, predictionEvent =>
        {
            // A single question, so the container carries no grouping and the market is surfaced on its own.
            Assert.Equal(MarketGrouping.None, predictionEvent.Grouping);
            Assert.NotNull(predictionEvent.SeriesKey);
            Assert.StartsWith("crypto-hourly:", predictionEvent.SeriesKey, StringComparison.Ordinal);
            Assert.Equal(HourStart, predictionEvent.StartsAt);
        });
        Assert.DoesNotContain(HourlyWindowPlanner.DailyEventSlug(HourStart), events.Select(x => x.Slug));
    }

    [Fact]
    public async Task Rerunning_hourly_provisioning_adopts_the_existing_event_instead_of_duplicating_it()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        var settings = new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        var provider = new FixedPeriodStart(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m });

        await CreateHourlyService(db, provider, WithinGrace).EnsureCurrentMarketsAsync(settings, CancellationToken.None);
        var second = await CreateHourlyService(db, provider, WithinGrace).EnsureCurrentMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(0, second);
        Assert.Single(await db.Events.AsNoTracking().ToListAsync());
        Assert.Single(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task An_economic_release_declares_a_mutually_exclusive_group_with_a_series()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Publish.AddHours(-3));
        var calendar = new StubCalendar([
            new EconomicCalendarEntry("151505", "CPI y/y", "USD", "high", Publish, "2.6%", "2.4%", null)
        ]);

        var result = await CreateCalendarService(db, calendar, clock).RunSyncCycleAsync();

        Assert.Equal(1, result.MarketGroupsCreated);
        var predictionEvent = await db.Events.AsNoTracking().SingleAsync();
        Assert.Equal(MarketGrouping.MutuallyExclusive, predictionEvent.Grouping);
        Assert.Equal("econ:mock:US:cpi-y-y", predictionEvent.SeriesKey);
        Assert.Equal(3, await db.Markets.CountAsync(x => x.EventId == predictionEvent.Id));
    }

    [Fact]
    public async Task The_event_read_model_returns_every_market_of_a_grouped_release()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Publish.AddHours(-3));
        var calendar = new StubCalendar([
            new EconomicCalendarEntry("151505", "CPI y/y", "USD", "high", Publish, "2.6%", "2.4%", null)
        ]);
        await CreateCalendarService(db, calendar, clock).RunSyncCycleAsync();
        var eventId = (await db.Events.AsNoTracking().SingleAsync()).Id;

        var predictionEvent = await new EfMarketQueryService(db).GetEventAsync(eventId);

        Assert.NotNull(predictionEvent);
        Assert.Equal(MarketGrouping.MutuallyExclusive, predictionEvent.Grouping);
        Assert.Equal("econ:mock:US:cpi-y-y", predictionEvent.SeriesKey);
        Assert.Equal(3, predictionEvent.Markets.Count);
        Assert.All(predictionEvent.Markets, market =>
        {
            Assert.Equal(MarketTemplate.EconomicRelease, market.Template);
            Assert.Equal(2, market.Outcomes.Count);
            Assert.NotNull(market.EconomicRelease);
        });
        // The three yes probabilities are the variant table, so they add up to one whole.
        Assert.Equal(MarketConstants.ProbabilityBasisPoints,
            predictionEvent.Markets.Sum(market => market.Outcomes.Single(outcome => outcome.Slug == "yes").InitialProbabilityBps));
        Assert.Equal(
            ["Decrease", "Increase", "Unchanged"],
            predictionEvent.Markets.Select(market => market.EconomicRelease!.Variant.ToString()).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_single_question_event_reports_one_market_so_a_client_collapses_it()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        await CreateHourlyService(db, new FixedPeriodStart(new Dictionary<string, decimal> { ["BTC-USDT"] = 118_500m }), WithinGrace)
            .EnsureCurrentMarketsAsync(new HourlyAutomationSettings(true, ["BTC-USDT"], 4, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
                CancellationToken.None);
        var eventId = (await db.Events.AsNoTracking().SingleAsync()).Id;

        var predictionEvent = await new EfMarketQueryService(db).GetEventAsync(eventId);

        Assert.NotNull(predictionEvent);
        Assert.Equal(MarketGrouping.None, predictionEvent.Grouping);
        Assert.Single(predictionEvent.Markets);
    }

    [Fact]
    public async Task An_event_whose_markets_are_all_draft_is_returned_with_no_markets()
    {
        await using var db = CreateDb();
        var category = Category.Create("economy", "Экономика");
        var predictionEvent = PredictionEvent.Create(category.Id, "draft-only", "Draft only", null, HourStart);
        predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive, null, HourStart);
        db.AddRange(category, predictionEvent, CreateBinaryMarket(predictionEvent.Id, "draft", open: false));
        await db.SaveChangesAsync();

        var loaded = await new EfMarketQueryService(db).GetEventAsync(predictionEvent.Id);

        // The event exists but has nothing public in it, so a client must treat this as not found rather than
        // dereference a first market.
        Assert.NotNull(loaded);
        Assert.Empty(loaded.Markets);
    }

    [Fact]
    public async Task The_generic_lifecycle_cycle_leaves_economic_release_markets_to_their_own_automation()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Publish.AddHours(-3));
        var calendar = new StubCalendar([
            new EconomicCalendarEntry("151505", "CPI y/y", "USD", "high", Publish, "2.6%", "2.4%", null)
        ]);
        await CreateCalendarService(db, calendar, clock).RunSyncCycleAsync();

        // Past the betting cutoff both services see a closable market; only the owning automation may act.
        clock.Set(Publish);
        var lifecycle = await CreateLifecycleService(db, clock).RunCycleAsync(100, CancellationToken.None);

        Assert.Equal(0, lifecycle.MarketsClosed);
        Assert.Equal(0, lifecycle.OrdersCancelled);
        Assert.Equal(0, lifecycle.Failed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Open, market.Status));
        Assert.Empty(await db.OutboxMessages.AsNoTracking().Where(x => x.Type == "market.lifecycle-changed").ToListAsync());

        // The owning automation still closes them.
        var monitor = await CreateCalendarService(db, calendar, clock).RunMonitorCycleAsync();

        Assert.Equal(3, monitor.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Closed, market.Status));
    }

    [Fact]
    public async Task A_disabled_calendar_keeps_group_close_available_without_generic_per_market_ownership()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Publish.AddHours(-3));
        var calendar = new StubCalendar([
            new EconomicCalendarEntry("151505", "CPI y/y", "USD", "high", Publish, "2.6%", "2.4%", null)
        ]);
        await CreateCalendarService(db, calendar, clock).RunSyncCycleAsync();

        // The automation is switched off after its markets exist. Closing releases risk, so it must still happen.
        clock.Set(Publish);
        var lifecycle = await CreateLifecycleService(db, clock).RunCycleAsync(100, CancellationToken.None);

        Assert.Equal(0, lifecycle.Scanned);
        Assert.Equal(0, lifecycle.MarketsClosed);
        Assert.Equal(0, lifecycle.Failed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Open, market.Status));

        var monitor = await CreateCalendarService(db, calendar, clock, enabled: false).RunMonitorCycleAsync();

        Assert.False(monitor.Enabled);
        Assert.Equal(3, monitor.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(MarketStatus.Closed, market.Status));
    }

    [Fact]
    public async Task A_single_variant_market_cannot_be_corrected_on_its_own()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(Publish.AddHours(-3));
        var calendar = new StubCalendar([
            new EconomicCalendarEntry("151505", "CPI y/y", "USD", "high", Publish, "2.6%", "2.4%", null)
        ]);
        await CreateCalendarService(db, calendar, clock).RunSyncCycleAsync();
        var marketId = (await db.EconomicReleaseMarkets.AsNoTracking().FirstAsync()).MarketId;

        // Correcting one variant would leave two payout vectors from the original decision and one from the fix.
        var failure = await Assert.ThrowsAsync<DomainException>(() => new EfResolutionCorrectionService(db, clock)
            .ProposeAsync(new ProposeResolutionCorrectionCommand(marketId, null, Guid.NewGuid(), null, false,
                "Проверено оператором", "{}", null), CancellationToken.None));

        Assert.Contains("whole group", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_event_is_reported_as_missing_rather_than_as_an_empty_group()
    {
        await using var db = CreateDb();

        Assert.Null(await new EfMarketQueryService(db).GetEventAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Draft_markets_never_leak_into_the_event_read_model()
    {
        await using var db = CreateDb();
        var category = Category.Create("economy", "Экономика");
        var predictionEvent = PredictionEvent.Create(category.Id, "manual-group", "Manual group", null, HourStart);
        predictionEvent.ConfigureGrouping(MarketGrouping.Independent, null, HourStart);
        var published = CreateBinaryMarket(predictionEvent.Id, "published", open: true);
        var draft = CreateBinaryMarket(predictionEvent.Id, "draft", open: false);
        db.AddRange(category, predictionEvent, published, draft);
        await db.SaveChangesAsync();

        var loaded = await new EfMarketQueryService(db).GetEventAsync(predictionEvent.Id);

        Assert.NotNull(loaded);
        Assert.Single(loaded.Markets);
        Assert.Equal(published.Id, loaded.Markets[0].Id);
    }

    private static Market CreateBinaryMarket(Guid eventId, string slug, bool open)
    {
        var market = Market.Create(eventId, slug, $"Market {slug}", "Rules", MarketTemplate.ManualBinary,
            HourStart, HourStart.AddDays(1), HourStart);
        market.AddOutcome("yes", "Да", 5_000, 0);
        market.AddOutcome("no", "Нет", 5_000, 1);
        if (open) market.Open(HourStart);
        return market;
    }

    private static EfMarketLifecycleAutomationService CreateLifecycleService(
        PredictionMarketDbContext db, TimeProvider clock) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()), clock,
            NullLogger<EfMarketLifecycleAutomationService>.Instance);

    private static EfHourlyMarketAutomationService CreateHourlyService(
        PredictionMarketDbContext db, IReferencePriceProvider provider, DateTimeOffset now) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedClock(now), new ConfigurationBuilder().Build()),
            provider, new ConfigurationBuilder().Build(), new FixedClock(now),
            NullLogger<EfHourlyMarketAutomationService>.Instance);

    private static EfEconomicCalendarAutomationService CreateCalendarService(
        PredictionMarketDbContext db, IEconomicCalendarProvider calendar, TimeProvider clock, bool enabled = true) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            calendar,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EconomicCalendar:Enabled"] = enabled ? "true" : "false",
                ["EconomicCalendar:Mode"] = "Mock",
                ["EconomicCalendar:SyncHorizonDays"] = "1"
            }).Build(),
            clock, NullLogger<EfEconomicCalendarAutomationService>.Instance);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"event-grouping-{Guid.NewGuid():N}").Options);

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db)
    {
        var admin = User.RegisterExternal("admin@premarex.test", "Admin", WithinGrace);
        admin.PromoteToAdmin(WithinGrace);
        db.Users.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        if (!await db.PlatformSafetyStates.AnyAsync()) db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(WithinGrace));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class FixedPeriodStart(IReadOnlyDictionary<string, decimal> opens) : IReferencePriceProvider
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Provisioning never resolves a market.");

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            Task.FromResult(opens.TryGetValue(productId, out var open)
                ? ReferencePriceFetchResult.Available(new ReferenceCandleData("binance", productId, windowStart, windowEnd,
                    open - 100m, open + 100m, open, open, 10m, "https://primary.test/kline", "https://verification.test/kline"))
                : ReferencePriceFetchResult.Retryable($"No period-start price for {productId}."));
    }

    private sealed class StubCalendar(IReadOnlyList<EconomicCalendarEntry> entries) : IEconomicCalendarProvider
    {
        public string Name => "mock";

        public Task<EconomicCalendarFetchResult> FetchDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(EconomicCalendarFetchResult.Available(ForDate(calendarDate), "mock://primary", "mock://verification"));

        public Task<EconomicCalendarFetchResult> FetchConfirmedDayAsync(DateOnly calendarDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(EconomicCalendarFetchResult.Available(ForDate(calendarDate), "mock://primary", "mock://verification"));

        private IReadOnlyList<EconomicCalendarEntry> ForDate(DateOnly calendarDate) =>
            entries.Where(entry => EconomicCalendarClock.ToProviderDate(entry.PublishTime) == calendarDate).ToArray();
    }
}
