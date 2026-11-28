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

namespace PredictionMarket.Infrastructure.Tests;

public sealed class NaturalWeatherAutomationTests
{
    private static readonly TimeSpan Tokyo = TimeSpan.FromHours(9);
    private static readonly DateOnly TargetDate = new(2026, 8, 5);

    /// <summary>4 August 2026, 12:00 Asia/Tokyo — the configured creation instant for the 5 August market.</summary>
    private static readonly DateTimeOffset CreationInstant = new DateTimeOffset(2026, 8, 4, 12, 0, 0, Tokyo).ToUniversalTime();
    private static readonly DateTimeOffset BettingCloses = new DateTimeOffset(2026, 8, 4, 23, 55, 0, Tokyo).ToUniversalTime();
    private static readonly DateTimeOffset LocalDayStart = new DateTimeOffset(2026, 8, 5, 0, 0, 0, Tokyo).ToUniversalTime();
    private static readonly DateTimeOffset LocalDayEnd = new DateTimeOffset(2026, 8, 6, 0, 0, 0, Tokyo).ToUniversalTime();
    private static readonly DateTimeOffset SettlementDue = new DateTimeOffset(2026, 8, 6, 6, 0, 0, Tokyo).ToUniversalTime();

    // ---------------------------------------------------------------- provisioning

    [Fact]
    public async Task Per_cycle_limit_applies_after_excluding_cities_outside_their_publication_window()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        db.NaturalWeatherCities.Add(NaturalWeatherCity.Create("london", "London", "Лондон", "в Лондоне", "UK", "Великобритания",
            "GB", 2643743L, 51.5072m, -0.1276m, 10m, "Europe/London", true, 0, CreationInstant));
        await db.SaveChangesAsync();
        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(CreationInstant),
            Settings(("NaturalWeather:MaxCitiesPerCycle", "1"))).RunMarketCycleAsync();
        Assert.Equal(1, result.OccurrencesCreated);
        Assert.Equal("tokyo", (await db.NaturalWeatherOccurrences.SingleAsync()).CityCode);
    }

    [Fact]
    public async Task A_city_opens_one_event_with_two_independent_markets_for_the_next_local_day()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider { MaximumCelsius = 33.6m, MinimumCelsius = 24.4m };

        var result = await CreateService(db, provider, clock).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesCreated);
        Assert.Equal(0, result.Failed);
        var predictionEvent = await db.Events.AsNoTracking().SingleAsync();
        Assert.Equal(MarketGrouping.Independent, predictionEvent.Grouping);
        Assert.Equal("natural-weather:openmeteo:tokyo", predictionEvent.SeriesKey);
        Assert.Equal("natural-wx-openmeteo-tokyo-20260805", predictionEvent.Slug);
        Assert.Equal("Температура в Токио — 5 августа 2026", predictionEvent.Title);
        // The specification's English event title is preserved verbatim for audit.
        Assert.Contains("Tokyo Temperature — August 5, 2026", predictionEvent.Description, StringComparison.Ordinal);

        var markets = await db.Markets.AsNoTracking().Include(x => x.Outcomes).ToListAsync();
        Assert.Equal(2, markets.Count);
        Assert.All(markets, market =>
        {
            Assert.Equal(MarketTemplate.NaturalWeather, market.Template);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal("openmeteo", market.SourceProvider);
            Assert.Equal("tokyo-20260805", market.SourceSymbol);
            Assert.Equal("day", market.SourceInterval);
            Assert.Equal(CreationInstant, market.OpensAt);
            // Betting stops five minutes before the local day, observation runs through it, settlement waits six hours.
            Assert.Equal(BettingCloses, market.TradingClosesAt);
            Assert.Equal(LocalDayEnd, market.ClosesAt);
            Assert.Equal(SettlementDue, market.ExpectedResolutionAt);
            Assert.Equal(MarketConstants.ProbabilityBasisPoints, market.Outcomes.Sum(outcome => outcome.InitialProbabilityBps));
        });

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(TargetDate, occurrence.TargetDate);
        Assert.Equal("Asia/Tokyo", occurrence.TimeZoneId);
        Assert.Equal(LocalDayStart, occurrence.LocalDayStart);
        Assert.Equal(LocalDayEnd, occurrence.LocalDayEnd);
        // 33.6 rounds up to 34 and 24.4 rounds down to 24.
        Assert.Equal(34, occurrence.MaximumThresholdCelsius);
        Assert.Equal(24, occurrence.MinimumThresholdCelsius);
        Assert.Equal(NaturalProbabilitySource.Ensemble, occurrence.ProbabilitySource);
        Assert.Equal(NaturalFallbackReason.None, occurrence.FallbackReason);
        Assert.Equal("celsius", occurrence.TemperatureUnit);
        Assert.Equal("land", occurrence.CellSelection);
        Assert.Equal(2, await db.MarketCollaterals.CountAsync());
    }

    /// <summary>
    /// Creation and settlement must read the identical grid cell, so every provider call carries the city's stored
    /// observation point rather than anything re-resolved later.
    /// </summary>
    [Fact]
    public async Task A_city_deactivated_while_the_forecast_is_in_flight_does_not_publish()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubWeatherProvider { BeforeForecast = () =>
        {
            var city = db.NaturalWeatherCities.Single(c => c.Code == "tokyo");
            city.SetActive(false, CreationInstant);
            db.SaveChanges();
        } };
        await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();
        Assert.NotEmpty(provider.RequestedLocations);
        Assert.Empty(await db.NaturalWeatherOccurrences.ToListAsync());
        Assert.Empty(await db.Markets.ToListAsync());
    }

    [Fact]
    public async Task Every_provider_call_uses_the_city_observation_point_stored_once()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubWeatherProvider();

        await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.NotEmpty(provider.RequestedLocations);
        Assert.All(provider.RequestedLocations, location =>
        {
            Assert.Equal(35.6895m, location.Latitude);
            Assert.Equal(139.69171m, location.Longitude);
            Assert.Equal(44m, location.Elevation);
            Assert.Equal("Asia/Tokyo", location.TimeZoneId);
            Assert.Equal("land", location.CellSelection);
        });
    }

    [Fact]
    public async Task A_city_before_its_local_creation_time_opens_nothing()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var beforeNoon = new DateTimeOffset(2026, 8, 4, 11, 59, 0, Tokyo).ToUniversalTime();

        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(beforeNoon)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(1, result.Skipped);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_second_pass_on_the_same_local_day_creates_nothing_new()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        clock.Advance(TimeSpan.FromHours(2));
        var result = await CreateService(db, provider, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(2, await db.Markets.CountAsync());
    }

    [Fact]
    public async Task An_inactive_city_opens_nothing()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db, tokyoActive: false);

        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// A missing, stale or malformed forecast must never become an invented threshold. The market simply is not created
    /// and the next cycle retries.
    /// </summary>
    [Fact]
    public async Task An_unusable_forecast_creates_no_market_and_invents_no_threshold()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubWeatherProvider { ForecastError = "provider returned no data for the target date" };

        var result = await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(1, result.Retried);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
        Assert.Empty(await db.NaturalWeatherOccurrences.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_forecast_that_becomes_available_on_a_later_cycle_creates_the_market_then()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider { ForecastError = "temporarily unavailable" };
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.ForecastError = null;
        clock.Advance(TimeSpan.FromMinutes(10));
        var result = await CreateService(db, provider, clock).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesCreated);
        Assert.Equal(2, await db.Markets.CountAsync());
    }

    /// <summary>
    /// The requirement's fallback is an even split recorded as a fallback. It is never presented as an ensemble reading,
    /// and the published rules say so.
    /// </summary>
    [Fact]
    public async Task An_ensemble_below_the_minimum_member_count_publishes_the_declared_fallback()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubWeatherProvider { ValidEnsembleMembers = 4 };

        var result = await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.Equal(1, result.OccurrencesCreated);
        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalProbabilitySource.Fallback, occurrence.ProbabilitySource);
        Assert.Equal(NaturalFallbackReason.EnsembleInsufficientMembers, occurrence.FallbackReason);
        Assert.Contains("below the required 10", occurrence.FallbackDetail, StringComparison.Ordinal);
        Assert.Equal(0, occurrence.EnsembleMembers);
        Assert.Equal(5_000, occurrence.MaximumBaseProbabilityBps);
        Assert.Equal(5_000, occurrence.MinimumBaseProbabilityBps);
        // The ensemble is retried once before the fallback is accepted.
        Assert.Equal(2, provider.EnsembleFetches);
        var rules = await db.Markets.AsNoTracking().Select(market => market.Rules).FirstAsync();
        Assert.Contains("Это не ансамблевая оценка", rules, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unavailable_ensemble_publishes_the_declared_fallback_with_its_own_reason()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var provider = new StubWeatherProvider { EnsembleError = "ensemble endpoint is unreachable" };

        await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalFallbackReason.EnsembleUnavailable, occurrence.FallbackReason);
        Assert.Contains("unreachable", occurrence.FallbackDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ensemble_probabilities_are_published_from_the_member_shares()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        // Twenty members: twelve reach the 34 °C threshold and five fall to the 24 °C threshold.
        var provider = new StubWeatherProvider
        {
            MaximumCelsius = 33.6m,
            MinimumCelsius = 24.4m,
            ValidEnsembleMembers = 20,
            MembersAtOrAboveMaximum = 12,
            MembersAtOrBelowMinimum = 5
        };

        await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalProbabilitySource.Ensemble, occurrence.ProbabilitySource);
        Assert.Equal(20, occurrence.EnsembleMembers);
        Assert.Equal(6_000, occurrence.MaximumBaseProbabilityBps);
        Assert.Equal(2_500, occurrence.MinimumBaseProbabilityBps);

        var yesByKind = await (from link in db.NaturalWeatherMarkets.AsNoTracking()
                              join outcome in db.Outcomes.AsNoTracking() on link.MarketId equals outcome.MarketId
                              where outcome.Slug == "yes"
                              select new { link.Kind, outcome.InitialProbabilityBps })
            .ToDictionaryAsync(row => row.Kind, row => row.InitialProbabilityBps);
        Assert.Equal(6_000, yesByKind[NaturalWeatherMarketKind.MaximumTemperature]);
        Assert.Equal(2_500, yesByKind[NaturalWeatherMarketKind.MinimumTemperature]);
    }

    [Fact]
    public async Task A_negative_forecast_produces_a_negative_threshold()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        // A winter forecast: half rounds toward zero, so -3.5 becomes -3.
        var provider = new StubWeatherProvider { MaximumCelsius = 1.4m, MinimumCelsius = -3.5m };

        await CreateService(db, provider, new MutableClock(CreationInstant)).RunMarketCycleAsync();

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(1, occurrence.MaximumThresholdCelsius);
        Assert.Equal(-3, occurrence.MinimumThresholdCelsius);
        Assert.Contains("-3 °C", await db.Markets.AsNoTracking()
            .Where(market => market.Slug.EndsWith("-min")).Select(market => market.Title).SingleAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provisioning_is_blocked_while_the_platform_is_safe_stopped()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var state = await db.PlatformSafetyStates.SingleAsync();
        state.StopForReconciliationDrift(Guid.NewGuid(), ["injected drift"], CreationInstant);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.True(result.Failed > 0);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_disabled_family_creates_nothing()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);

        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(CreationInstant),
            Settings(("NaturalWeather:Enabled", "false"))).RunMarketCycleAsync();

        Assert.False(result.Enabled);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_city_whose_time_zone_this_host_cannot_resolve_creates_nothing()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var city = await db.NaturalWeatherCities.SingleAsync();
        db.Entry(city).Property(nameof(NaturalWeatherCity.TimeZoneId)).CurrentValue = "Mars/Olympus_Mons";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await CreateService(db, new StubWeatherProvider(), new MutableClock(CreationInstant)).RunMarketCycleAsync();

        Assert.Equal(0, result.OccurrencesCreated);
        Assert.Equal(1, result.Skipped);
        Assert.Empty(await db.Markets.AsNoTracking().ToListAsync());
    }

    // ---------------------------------------------------------------- lifecycle

    /// <summary>
    /// Betting stops a day before observation ends, so resting orders are released at the betting boundary instead of
    /// holding participant reservations through the whole observed day.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resting_orders_are_released_at_the_betting_boundary_while_observation_continues(bool resuming)
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        var orders = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build());
        var trader = await CreateFundedUserAsync(db, "trader@premarex.test");
        var market = await db.Markets.AsNoTracking().Include(x => x.Outcomes).FirstAsync();
        await orders.PlaceAsync(new PlaceOrderCommand(trader, market.Id,
            market.Outcomes.Single(outcome => outcome.Slug == "yes").Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 3_000, 2, Guid.NewGuid()));

        clock.Set(BettingCloses);
        if (resuming)
        {
            var interrupted = await db.Markets.SingleAsync(x => x.Id == market.Id);
            interrupted.EndBetting(clock.GetUtcNow());
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        var result = await CreateService(db, provider, clock).RunMarketCycleAsync();

        Assert.Equal(0, result.MarketsClosed);
        Assert.All(await db.Orders.AsNoTracking().ToListAsync(), order => Assert.Equal(OrderStatus.Expired, order.Status));
        var reloaded = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == market.Id);
        // The market is still Open and observing, but it no longer accepts orders.
        Assert.Equal(MarketStatus.Open, reloaded.Status);
        Assert.NotNull(reloaded.TradingEndedAt);
        Assert.False(reloaded.AcceptsOrdersAt(clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_market_closes_only_once_the_observed_local_day_has_ended()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        clock.Set(LocalDayEnd.AddSeconds(-1));
        Assert.Equal(0, (await CreateService(db, provider, clock).RunMarketCycleAsync()).MarketsClosed);

        clock.Set(LocalDayEnd);
        var result = await CreateService(db, provider, clock).RunMarketCycleAsync();

        Assert.Equal(2, result.MarketsClosed);
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Closed, market.Status));
    }

    [Fact]
    public async Task A_disabled_family_still_closes_a_due_market()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        clock.Set(LocalDayEnd.AddMinutes(1));
        var result = await CreateService(db, provider, clock, Settings(("NaturalWeather:Enabled", "false")))
            .RunMarketCycleAsync();

        Assert.False(result.Enabled);
        Assert.Equal(2, result.MarketsClosed);
    }

    // ---------------------------------------------------------------- settlement

    [Fact]
    public async Task Settlement_resolves_both_questions_from_the_confirmed_reading()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider { MaximumCelsius = 33.6m, MinimumCelsius = 24.4m };
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        // The day was hotter than forecast: 34.2 reaches the 34 threshold and 23.8 falls to the 24 threshold.
        provider.SettlementMaximumCelsius = 34.2m;
        provider.SettlementMinimumCelsius = 23.8m;
        clock.Set(SettlementDue.AddMinutes(1));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(1, result.Resolved);
        Assert.Equal(0, result.Failed);
        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalOccurrenceStatus.Resolved, occurrence.Status);
        Assert.Equal(34.2m, occurrence.ActualMaximumCelsius);
        Assert.Equal(23.8m, occurrence.ActualMinimumCelsius);
        Assert.True(occurrence.MaximumResult);
        Assert.True(occurrence.MinimumResult);

        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).ToListAsync();
        Assert.Equal(2, resolutions.Count);
        Assert.All(resolutions, resolution =>
        {
            Assert.Equal(ResolutionStatus.Confirmed, resolution.Status);
            Assert.Equal(ResolutionMethod.OpenMeteoTemperature, resolution.Method);
            Assert.Equal(MarketConstants.PayoutAtoms, resolution.Payouts.Sum(payout => payout.PayoutAtoms));
        });
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(),
            market => Assert.Equal(MarketStatus.Resolving, market.Status));
    }

    /// <summary>
    /// The critical settlement rule: the actual reading is compared unrounded, so 33.9 °C does not reach a 34 °C
    /// threshold even though it would round to it.
    /// </summary>
    [Fact]
    public async Task An_actual_reading_just_below_the_threshold_is_a_no_and_is_never_rounded_up()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider { MaximumCelsius = 33.6m, MinimumCelsius = 24.4m };
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.SettlementMaximumCelsius = 33.9m;
        provider.SettlementMinimumCelsius = 24.1m;
        clock.Set(SettlementDue.AddMinutes(1));
        await CreateService(db, provider, clock).RunSettlementCycleAsync();

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(33.9m, occurrence.ActualMaximumCelsius);
        Assert.False(occurrence.MaximumResult);
        Assert.False(occurrence.MinimumResult);
        var winners = await (from link in db.NaturalWeatherMarkets.AsNoTracking()
                            join resolution in db.MarketResolutions.AsNoTracking() on link.MarketId equals resolution.MarketId
                            join outcome in db.Outcomes.AsNoTracking() on resolution.WinningOutcomeId equals outcome.Id
                            select outcome.Slug).ToListAsync();
        Assert.Equal(["no", "no"], winners);
    }

    [Fact]
    public async Task An_exact_threshold_reading_is_a_yes_on_both_questions()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider { MaximumCelsius = 34.0m, MinimumCelsius = 24.0m };
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.SettlementMaximumCelsius = 34.0m;
        provider.SettlementMinimumCelsius = 24.0m;
        clock.Set(SettlementDue.AddMinutes(1));
        await CreateService(db, provider, clock).RunSettlementCycleAsync();

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.True(occurrence.MaximumResult);
        Assert.True(occurrence.MinimumResult);
    }

    /// <summary>Settlement never runs before the published boundary, even when the observed day is already over.</summary>
    [Fact]
    public async Task Settlement_waits_for_the_published_boundary()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        clock.Set(SettlementDue.AddSeconds(-1));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Resolved);
        Assert.Equal(0, provider.SettlementFetches);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task An_unclosed_market_is_not_settled()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        // The boundary passes without the lifecycle pass ever closing the markets.
        clock.Set(SettlementDue.AddMinutes(1));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Resolved);
        Assert.Equal(0, provider.SettlementFetches);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// A provider failure is retryable and never becomes a winner or a void. Once the retry budget is exhausted the
    /// occurrence is reported for manual review and still has no result.
    /// </summary>
    [Fact]
    public async Task An_unavailable_settlement_reading_retries_and_then_stalls_for_review()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.SettlementError = "historical reading is not published yet";
        var settings = Settings(("NaturalWeather:SettlementMaxRetries", "3"), ("NaturalWeather:SettlementRetryMinutes", "60"));
        clock.Set(SettlementDue.AddMinutes(1));

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var pass = await CreateService(db, provider, clock, settings).RunSettlementCycleAsync();
            Assert.Equal(1, pass.Retried);
            Assert.Equal(attempt == 3 ? 1 : 0, pass.Stalled);
            clock.Advance(TimeSpan.FromHours(1));
        }

        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Equal(NaturalOccurrenceStatus.Stalled, occurrence.Status);
        Assert.Equal(3, occurrence.Attempts);
        Assert.Null(occurrence.MaximumResult);
        Assert.Null(occurrence.ActualMaximumCelsius);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_retry_that_is_not_due_yet_does_not_call_the_provider_again()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.SettlementError = "not published yet";
        clock.Set(SettlementDue.AddMinutes(1));
        await CreateService(db, provider, clock).RunSettlementCycleAsync();
        var fetchesAfterFirstAttempt = provider.SettlementFetches;

        clock.Advance(TimeSpan.FromMinutes(10));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Retried);
        Assert.Equal(fetchesAfterFirstAttempt, provider.SettlementFetches);
    }

    [Fact]
    public async Task A_resolved_occurrence_is_never_settled_twice()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(SettlementDue.AddMinutes(1));
        await CreateService(db, provider, clock).RunSettlementCycleAsync();

        clock.Advance(TimeSpan.FromHours(2));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Resolved);
        Assert.Equal(2, await db.MarketResolutions.CountAsync());
    }

    [Fact]
    public async Task Settlement_needs_an_active_administrator()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        var admin = await db.AdminAccounts.SingleAsync();
        admin.Disable(clock.GetUtcNow());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        clock.Set(SettlementDue.AddMinutes(1));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Resolved);
        Assert.True(result.Failed > 0);
        Assert.Equal(0, provider.SettlementFetches);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_disabled_family_does_not_settle()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        clock.Set(SettlementDue.AddMinutes(1));
        var result = await CreateService(db, provider, clock, Settings(("NaturalWeather:Enabled", "false")))
            .RunSettlementCycleAsync();

        Assert.False(result.Enabled);
        Assert.Equal(0, provider.SettlementFetches);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    /// <summary>A settlement reading for another calendar day cannot decide this market.</summary>
    [Fact]
    public async Task A_settlement_reading_for_another_day_is_refused()
    {
        await using var db = CreateDb();
        await SeedPlatformAsync(db);
        var clock = new MutableClock(CreationInstant);
        var provider = new StubWeatherProvider();
        await CreateService(db, provider, clock).RunMarketCycleAsync();
        clock.Set(LocalDayEnd.AddMinutes(1));
        await CreateService(db, provider, clock).RunMarketCycleAsync();

        provider.SettlementDateOverride = TargetDate.AddDays(1);
        clock.Set(SettlementDue.AddMinutes(1));
        var result = await CreateService(db, provider, clock).RunSettlementCycleAsync();

        Assert.Equal(0, result.Resolved);
        Assert.Equal(1, result.Retried);
        var occurrence = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync();
        Assert.Contains("target date", occurrence.LastError, StringComparison.Ordinal);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    /// <summary>Mock evidence must never settle a market that was published against the live provider.</summary>
    [Fact]
    public void Provider_identity_must_match_the_market_source()
    {
        Assert.Equal(ResolutionMethod.OpenMeteoTemperature,
            EfNaturalWeatherAutomationService.ValidateResolutionProviderIdentity("openmeteo", "openmeteo"));
        Assert.Equal(ResolutionMethod.MockOpenMeteoTemperature,
            EfNaturalWeatherAutomationService.ValidateResolutionProviderIdentity("mock", "mock"));
        Assert.Throws<DomainException>(() =>
            EfNaturalWeatherAutomationService.ValidateResolutionProviderIdentity("openmeteo", "mock"));
        Assert.Throws<DomainException>(() =>
            EfNaturalWeatherAutomationService.ValidateResolutionProviderIdentity("mock", "openmeteo"));
        Assert.Throws<DomainException>(() =>
            EfNaturalWeatherAutomationService.ValidateResolutionProviderIdentity(null, "openmeteo"));
    }

    // ---------------------------------------------------------------- fixtures

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"natural-weather-{Guid.NewGuid():N}")
            .Options);

    private static async Task SeedPlatformAsync(PredictionMarketDbContext db, bool tokyoActive = true)
    {
        var admin = TestAdmins.Platform("admin@premarex.test", "Admin", CreationInstant);
        db.AdminAccounts.Add(admin);
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", CreationInstant));
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", CreationInstant));
        db.NaturalWeatherCities.Add(NaturalWeatherCity.Create("tokyo", "Tokyo", "Токио", "в Токио", "Japan", "Япония", "JP",
            1850147L, 35.6895m, 139.69171m, 44m, "Asia/Tokyo", tokyoActive, 1, CreationInstant));
        if (!await db.PlatformSafetyStates.AnyAsync())
            db.PlatformSafetyStates.Add(PlatformSafetyState.CreateOperational(CreationInstant));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Guid> CreateFundedUserAsync(PredictionMarketDbContext db, string email)
    {
        var user = User.Register(email, email.Split('@')[0], CreationInstant);
        var wallet = WalletAccount.CreateUser(user.Id, CreationInstant);
        wallet.Credit(1_000_000, CreationInstant);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return wallet.Id;
    }

    private static IConfiguration Settings(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["NaturalWeather:Enabled"] = "true",
            ["NaturalWeather:MarketCreationTimeLocal"] = "12:00",
            ["NaturalWeather:BettingCloseBufferMinutes"] = "5",
            ["NaturalWeather:SettlementDelayMinutes"] = "360",
            ["NaturalWeather:SettlementRetryMinutes"] = "60",
            ["NaturalWeather:SettlementMaxRetries"] = "24",
            ["NaturalWeather:MinimumLeadMinutes"] = "15",
            ["NaturalWeather:MinimumEnsembleMembers"] = "10",
            ["NaturalWeather:EnsembleModel"] = "gfs_seamless",
            ["NaturalWeather:CellSelection"] = "land"
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static EfNaturalWeatherAutomationService CreateService(
        PredictionMarketDbContext db,
        INaturalWeatherProvider provider,
        TimeProvider clock,
        IConfiguration? configuration = null) =>
        new(db, new EfOrderCommandService(db, new OrderMatchingEngine(), clock, new ConfigurationBuilder().Build()),
            provider, configuration ?? Settings(), clock, NullLogger<EfNaturalWeatherAutomationService>.Instance);

    private sealed class StubWeatherProvider : INaturalWeatherProvider
    {
        public string Name => "openmeteo";
        public decimal MaximumCelsius { get; set; } = 33.6m;
        public decimal MinimumCelsius { get; set; } = 24.4m;
        public decimal? SettlementMaximumCelsius { get; set; }
        public decimal? SettlementMinimumCelsius { get; set; }
        public DateOnly? SettlementDateOverride { get; set; }
        public string? ForecastError { get; set; }
        public string? EnsembleError { get; set; }
        public string? SettlementError { get; set; }
        public int ValidEnsembleMembers { get; set; } = 31;

        /// <summary>How many members reach the maximum threshold. Defaults to all of them.</summary>
        public int? MembersAtOrAboveMaximum { get; set; }
        public int? MembersAtOrBelowMinimum { get; set; }
        public int EnsembleFetches { get; private set; }
        public int SettlementFetches { get; private set; }
        public List<NaturalWeatherLocation> RequestedLocations { get; } = [];
        public Action? BeforeForecast { get; init; }

        public Task<NaturalTemperatureFetchResult> FetchForecastAsync(NaturalWeatherLocation location, DateOnly targetDate,
            CancellationToken cancellationToken = default)
        {
            BeforeForecast?.Invoke();
            RequestedLocations.Add(location);
            return Task.FromResult(ForecastError is not null
                ? NaturalTemperatureFetchResult.Retryable(ForecastError)
                : NaturalTemperatureFetchResult.Available(
                    new NaturalTemperatureForecast(targetDate, MaximumCelsius, MinimumCelsius, location.Latitude,
                        location.Longitude, location.Elevation), "mock://forecast"));
        }

        public Task<NaturalEnsembleFetchResult> FetchEnsembleAsync(NaturalWeatherLocation location, DateOnly targetDate,
            string ensembleModel, CancellationToken cancellationToken = default)
        {
            EnsembleFetches++;
            RequestedLocations.Add(location);
            if (EnsembleError is not null) return Task.FromResult(NaturalEnsembleFetchResult.Retryable(EnsembleError));

            // Members are shifted around the forecast so a known number of them satisfies each threshold.
            var aboveMaximum = MembersAtOrAboveMaximum ?? ValidEnsembleMembers;
            var belowMinimum = MembersAtOrBelowMinimum ?? ValidEnsembleMembers;
            var members = Enumerable.Range(0, ValidEnsembleMembers)
                .Select(index =>
                {
                    var maximum = index < aboveMaximum ? MaximumCelsius + 1m : MaximumCelsius - 5m;
                    var minimum = index < belowMinimum ? MinimumCelsius - 1m : MinimumCelsius + 1m;
                    return new NaturalEnsembleMember(
                        $"member{index.ToString("00", System.Globalization.CultureInfo.InvariantCulture)}",
                        maximum, minimum);
                })
                .ToArray();
            return Task.FromResult(NaturalEnsembleFetchResult.Available(members, "mock://ensemble"));
        }

        public Task<NaturalTemperatureFetchResult> FetchSettlementAsync(NaturalWeatherLocation location,
            DateOnly targetDate, CancellationToken cancellationToken = default)
        {
            SettlementFetches++;
            RequestedLocations.Add(location);
            return Task.FromResult(SettlementError is not null
                ? NaturalTemperatureFetchResult.Retryable(SettlementError)
                : NaturalTemperatureFetchResult.Available(
                    new NaturalTemperatureForecast(SettlementDateOverride ?? targetDate,
                        SettlementMaximumCelsius ?? MaximumCelsius, SettlementMinimumCelsius ?? MinimumCelsius,
                        location.Latitude, location.Longitude, location.Elevation),
                    "mock://settlement", "mock://settlement#verification"));
        }
    }
}
