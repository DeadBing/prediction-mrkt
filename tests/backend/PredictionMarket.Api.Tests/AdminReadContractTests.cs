using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Api;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class AdminReadContractTests
{
    [Fact]
    public async Task Resolution_candidate_preserves_rules_outcomes_and_exact_non_binary_winner()
    {
        await using var db = CreateDb();
        var (_, market, outcomes) = AddThreeOutcomeMarket(db, closed: true);
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, outcomes[2].Id, Guid.NewGuid(),
            "{\"source\":\"official\"}", "https://example.test/evidence", Now);
        resolution.AddPayout(outcomes[0].Id, 0);
        resolution.AddPayout(outcomes[1].Id, 0);
        resolution.AddPayout(outcomes[2].Id, MarketConstants.PayoutAtoms);
        db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var candidates = await AdminReadEndpoints.LoadResolutionCandidatesAsync(db, Now, 10, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(candidates)));
        var root = json.RootElement;

        Assert.Equal("Immutable authored rules", root.GetProperty("Rules").GetString());
        Assert.Equal("MutuallyExclusive", root.GetProperty("Template").GetString());
        var serializedOutcomes = root.GetProperty("Outcomes").EnumerateArray().ToArray();
        Assert.Equal(3, serializedOutcomes.Length);
        Assert.Equal(outcomes[2].Id, serializedOutcomes[2].GetProperty("Id").GetGuid());
        Assert.Equal(2, serializedOutcomes[2].GetProperty("SortOrder").GetInt32());
        Assert.Equal(outcomes[2].Id, root.GetProperty("ProposedWinningOutcomeId").GetGuid());
        Assert.Equal("ORBIT", root.GetProperty("ProposedOutcome").GetString());
        Assert.Equal(3, root.GetProperty("ProposedPayouts").GetArrayLength());
    }

    [Fact]
    public async Task Resolution_candidates_hide_hourly_market_until_expected_resolution_boundary()
    {
        await using var db = CreateDb();
        var category = Category.Create("crypto", "Crypto");
        var predictionEvent = PredictionEvent.Create(category.Id, $"event-{Guid.NewGuid():N}", "Hourly event", null, Now);
        var expectedResolutionAt = Now.AddMinutes(18);
        var opensAt = expectedResolutionAt.AddHours(-1);
        var market = Market.Create(predictionEvent.Id, $"market-{Guid.NewGuid():N}", "Hourly market",
            "Immutable hourly rules", MarketTemplate.PriceDirection, opensAt, expectedResolutionAt,
            opensAt.AddHours(-1), opensAt.AddMinutes(42));
        market.ConfigureBinance("BTC-USDT", "1h", expectedResolutionAt, 118_500m);
        market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(opensAt);
        market.BeginClosing(Now);
        market.CompleteClosing(Now);
        db.AddRange(category, predictionEvent, market);
        await db.SaveChangesAsync();

        Assert.Empty(await AdminReadEndpoints.LoadResolutionCandidatesAsync(
            db, expectedResolutionAt.AddTicks(-1), 10, CancellationToken.None));
        Assert.Single(await AdminReadEndpoints.LoadResolutionCandidatesAsync(
            db, expectedResolutionAt, 10, CancellationToken.None));
    }

    [Fact]
    public async Task Market_monitor_exposes_a_distinct_book_for_every_outcome()
    {
        await using var db = CreateDb();
        var (predictionEvent, market, outcomes) = AddThreeOutcomeMarket(db, closed: false);
        for (var index = 0; index < outcomes.Length; index++)
        {
            db.Orders.Add(Order.Create(Guid.NewGuid(), market.Id, outcomes[index].Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 2_000 + index * 100, 5 + index,
                Guid.NewGuid(), index + 1, Now));
        }
        await db.SaveChangesAsync();

        var result = await AdminReadEndpoints.GetMarketMonitorAsync(market.Id, db,
            new ConfigurationBuilder().Build(), CancellationToken.None);
        var payload = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = json.RootElement;
        var books = root.GetProperty("Books").EnumerateArray().ToArray();

        Assert.Equal(3, books.Length);
        Assert.Equal(outcomes.Select(x => x.Id), books.Select(x => x.GetProperty("OutcomeId").GetGuid()));
        Assert.All(books, book => Assert.Single(book.GetProperty("Bids").EnumerateArray()));
        Assert.Equal(predictionEvent.Id, root.GetProperty("Market").GetProperty("EventId").GetGuid());
        Assert.Equal(predictionEvent.Slug, root.GetProperty("Market").GetProperty("EventSlug").GetString());
        Assert.Equal("science", root.GetProperty("Market").GetProperty("CategorySlug").GetString());
        Assert.Equal("MutuallyExclusive", root.GetProperty("Market").GetProperty("Template").GetString());
    }

    [Fact]
    public async Task Market_monitor_exposes_individual_open_orders_and_human_fill_actors()
    {
        await using var db = CreateDb();
        var (_, market, outcomes) = AddThreeOutcomeMarket(db, closed: false);
        var (alice, aliceWallet) = AddUser(db, "alice@example.test", "alice_trader", "Alice Trader");
        var (bob, bobWallet) = AddUser(db, "bob@example.test", "bob_trader", "Bob Trader");
        var systemWallet = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System liquidity", Now);
        db.WalletAccounts.Add(systemWallet);

        var partial = Order.Create(aliceWallet.Id, market.Id, outcomes[0].Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_100, 10, Guid.NewGuid(), 10, Now);
        partial.ApplyFill(4, Now.AddMinutes(1));
        var secondAliceOrder = Order.Create(aliceWallet.Id, market.Id, outcomes[1].Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Quick, 3_200, 7, Guid.NewGuid(), 11, Now.AddMinutes(1));
        var systemOrder = Order.Create(systemWallet.Id, market.Id, outcomes[2].Id, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 2_900, 5, Guid.NewGuid(), 12, Now.AddMinutes(2));

        var maker = Order.Create(aliceWallet.Id, market.Id, outcomes[0].Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 13, Now.AddMinutes(3));
        var taker = Order.Create(bobWallet.Id, market.Id, outcomes[0].Id, OrderSide.Sell,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 4_000, 2, Guid.NewGuid(), 14, Now.AddMinutes(4));
        var fill = Fill.Create(maker, taker, 2, Now.AddMinutes(4));
        maker.ApplyFill(2, Now.AddMinutes(4));
        taker.ApplyFill(2, Now.AddMinutes(4));

        db.Orders.AddRange(partial, secondAliceOrder, systemOrder, maker, taker);
        db.Fills.Add(fill);
        await db.SaveChangesAsync();

        var result = await AdminReadEndpoints.GetMarketMonitorAsync(market.Id, db,
            new ConfigurationBuilder().Build(), CancellationToken.None);
        var payload = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = json.RootElement;
        var openOrders = root.GetProperty("OpenOrders").EnumerateArray().ToArray();

        Assert.Equal(3, openOrders.Length);
        Assert.Equal(1, root.GetProperty("OpenOrderHumanParticipantsTotal").GetInt32());
        Assert.Equal(2, openOrders.Count(row => row.GetProperty("User").ValueKind != JsonValueKind.Null &&
            row.GetProperty("User").GetProperty("Id").GetGuid() == alice.Id));
        var partialRow = Assert.Single(openOrders, row => row.GetProperty("Id").GetGuid() == partial.Id);
        Assert.Equal(10, partialRow.GetProperty("Quantity").GetInt64());
        Assert.Equal(4, partialRow.GetProperty("FilledQuantity").GetInt64());
        Assert.Equal(6, partialRow.GetProperty("RemainingQuantity").GetInt64());
        Assert.Equal("PartiallyFilled", partialRow.GetProperty("Status").GetString());
        Assert.Equal("Alice Trader", partialRow.GetProperty("User").GetProperty("DisplayName").GetString());
        Assert.Equal("alice_trader", partialRow.GetProperty("User").GetProperty("Handle").GetString());
        Assert.Equal("alice@example.test", partialRow.GetProperty("User").GetProperty("Email").GetString());

        var systemRow = Assert.Single(openOrders, row => row.GetProperty("Id").GetGuid() == systemOrder.Id);
        Assert.Equal("SystemMarketMaker", systemRow.GetProperty("AccountKind").GetString());
        Assert.Equal(JsonValueKind.Null, systemRow.GetProperty("User").ValueKind);

        var serializedFill = Assert.Single(root.GetProperty("Fills").EnumerateArray());
        Assert.Equal("Trade", serializedFill.GetProperty("Kind").GetString());
        Assert.Equal("Alice Trader", serializedFill.GetProperty("Maker").GetString());
        Assert.Equal("Bob Trader", serializedFill.GetProperty("Taker").GetString());
        Assert.Equal(alice.Id, serializedFill.GetProperty("MakerActor").GetProperty("User").GetProperty("Id").GetGuid());
        Assert.Equal(bob.Id, serializedFill.GetProperty("TakerActor").GetProperty("User").GetProperty("Id").GetGuid());

        var secondPageResult = await AdminReadEndpoints.GetMarketMonitorAsync(market.Id, 2, 2, db,
            new ConfigurationBuilder().Build(), CancellationToken.None);
        var secondPagePayload = Assert.IsAssignableFrom<IValueHttpResult>(secondPageResult).Value;
        using var secondPageJson = JsonDocument.Parse(JsonSerializer.Serialize(secondPagePayload));
        Assert.Equal(3, secondPageJson.RootElement.GetProperty("OpenOrdersTotal").GetInt32());
        Assert.Equal(2, secondPageJson.RootElement.GetProperty("OpenOrdersPage").GetInt32());
        Assert.Equal(2, secondPageJson.RootElement.GetProperty("OpenOrdersPageSize").GetInt32());
        Assert.False(secondPageJson.RootElement.GetProperty("OpenOrdersHasMore").GetBoolean());
        var secondPageOrders = secondPageJson.RootElement.GetProperty("OpenOrders").EnumerateArray().ToArray();
        Assert.Equal(partial.Id, Assert.Single(secondPageOrders).GetProperty("Id").GetGuid());
    }

    [Fact]
    public async Task Event_markets_prioritize_current_and_future_and_expose_human_activity_counts()
    {
        await using var db = CreateDb();
        var category = Category.Create("crypto", "Crypto");
        var predictionEvent = PredictionEvent.Create(category.Id, "crypto-hourly-20260810", "Hourly crypto", null, Now);
        db.Categories.Add(category);
        db.Events.Add(predictionEvent);

        var current = AddBinaryMarket(db, predictionEvent, "current", Now.AddHours(-1), Now.AddHours(1), MarketStatus.Open);
        var future = AddBinaryMarket(db, predictionEvent, "future", Now.AddHours(1), Now.AddHours(2), MarketStatus.Scheduled);
        var completedNew = AddBinaryMarket(db, predictionEvent, "completed-new", Now.AddHours(-3), Now.AddHours(-1), MarketStatus.Closed);
        var completedOld = AddBinaryMarket(db, predictionEvent, "completed-old", Now.AddHours(-4), Now.AddHours(-2), MarketStatus.Closed);
        var (alice, aliceWallet) = AddUser(db, "alice@example.test", "alice_trader", "Alice Trader");
        var (bob, bobWallet) = AddUser(db, "bob@example.test", "bob_trader", "Bob Trader");
        var systemWallet = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System liquidity", Now);
        db.WalletAccounts.Add(systemWallet);

        db.Orders.AddRange(
            Order.Create(aliceWallet.Id, current.Market.Id, current.Outcomes[0].Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 20, Now),
            Order.Create(aliceWallet.Id, current.Market.Id, current.Outcomes[1].Id, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 2, Guid.NewGuid(), 21, Now),
            Order.Create(systemWallet.Id, current.Market.Id, current.Outcomes[0].Id, OrderSide.Sell,
                OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 4_100, 2, Guid.NewGuid(), 22, Now));

        var maker = Order.Create(aliceWallet.Id, completedNew.Market.Id, completedNew.Outcomes[0].Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 23, Now.AddHours(-2));
        var taker = Order.Create(bobWallet.Id, completedNew.Market.Id, completedNew.Outcomes[0].Id, OrderSide.Sell,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 4_000, 2, Guid.NewGuid(), 24, Now.AddHours(-2));
        var fill = Fill.Create(maker, taker, 2, Now.AddHours(-2));
        maker.ApplyFill(2, Now.AddHours(-2));
        taker.ApplyFill(2, Now.AddHours(-2));
        db.Orders.AddRange(maker, taker);
        db.Fills.Add(fill);
        await db.SaveChangesAsync();

        var events = await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None, predictionEvent.Id);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(events)));
        var markets = json.RootElement.GetProperty("Markets").EnumerateArray().ToArray();

        Assert.Equal("crypto-hourly-20260810", json.RootElement.GetProperty("Slug").GetString());
        Assert.Equal("crypto", json.RootElement.GetProperty("CategorySlug").GetString());
        Assert.Equal(new[] { current.Market.Id, future.Market.Id, completedNew.Market.Id, completedOld.Market.Id },
            markets.Select(row => row.GetProperty("Id").GetGuid()));
        Assert.Equal(3, markets[0].GetProperty("OpenOrders").GetInt32());
        Assert.Equal(1, markets[0].GetProperty("UniqueParticipants").GetInt32());
        Assert.Equal(0, markets[0].GetProperty("TraderCount").GetInt32());
        Assert.Equal(1, markets[2].GetProperty("FillCount").GetInt32());
        Assert.Equal(2, markets[2].GetProperty("TraderCount").GetInt32());
        Assert.Equal(2, markets[2].GetProperty("UniqueParticipants").GetInt32());
        Assert.Equal(8_000, markets[2].GetProperty("VolumeAtoms").GetInt64());
        Assert.NotEqual(alice.Id, bob.Id);
    }

    [Fact]
    public async Task Event_with_closed_markets_is_finished_instead_of_scheduled()
    {
        await using var db = CreateDb();
        var category = Category.Create("science", "Science");
        var predictionEvent = PredictionEvent.Create(category.Id, "finished-event", "Finished event", null, Now);
        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        AddBinaryMarket(db, predictionEvent, "closed", Now.AddHours(-2), Now.AddHours(-1), MarketStatus.Closed);
        await db.SaveChangesAsync();

        var events = await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(events)));

        Assert.Equal("finished", json.RootElement.GetProperty("Status").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("SubcategoryId").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Subcategory").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("SubcategorySlug").ValueKind);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("all", true, null)]
    [InlineData("hourly", true, "Hourly")]
    [InlineData("Natural", true, "Natural")]
    [InlineData("football", true, "Football")]
    [InlineData("0", false, null)]
    [InlineData("priceDirection", false, null)]
    public void Event_type_tokens_are_the_named_catalog_families(string? type, bool accepted, string? expected)
    {
        Assert.Equal(accepted, AdminReadEndpoints.TryParseAdminEventType(type, out var parsed));
        Assert.Equal(expected, parsed?.ToString());
    }

    [Fact]
    public async Task Unknown_event_type_is_rejected()
    {
        await using var db = CreateDb();
        var result = await AdminReadEndpoints.GetEventsAsync("hourly-crypto", db, CancellationToken.None);
        var payload = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload));

        Assert.Equal(400, result is IStatusCodeHttpResult status ? status.StatusCode : 0);
        Assert.Equal("unknown_event_type", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Event_type_filter_selects_the_matching_automation_family()
    {
        await using var db = CreateDb();
        var hourly = AddTypedEvent(db, "crypto", "hourly-btc", MarketTemplate.PriceDirection, "1h");
        var forex = AddTypedEvent(db, "forex", "forex-eurusd-1d", MarketTemplate.PriceDirection, "1d");
        var economic = AddTypedEvent(db, "economy", "econ-cpi", MarketTemplate.EconomicRelease, "release");
        var natural = AddTypedEvent(db, "natural", "natural-eq-jp", MarketTemplate.NaturalEarthquake, "month");
        var football = AddTypedEvent(db, "sports", "fb-bundesliga", MarketTemplate.FootballMatch, "match");
        var manual = AddTypedEvent(db, "science", "manual-binary", MarketTemplate.ManualBinary, null);
        await db.SaveChangesAsync();

        Assert.Equal([hourly], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Hourly));
        Assert.Equal([forex], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Forex));
        Assert.Equal([economic], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Economic));
        Assert.Equal([natural], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Natural));
        Assert.Equal([football], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Football));
        Assert.Equal([manual], await LoadEventSlugsAsync(db, AdminReadEndpoints.AdminEventType.Manual));
        Assert.Equal(6, (await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Event_type_filter_is_applied_before_the_newest_200_cap()
    {
        await using var db = CreateDb();
        var natural = AddTypedEvent(db, "natural", "natural-eq-jp-old", MarketTemplate.NaturalEarthquake, "month",
            Now.AddDays(-30));
        for (var index = 0; index < 201; index++)
            AddTypedEvent(db, "crypto", $"hourly-{index:D3}", MarketTemplate.PriceDirection, "1h", Now.AddMinutes(index));
        await db.SaveChangesAsync();

        var unfiltered = await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None);
        var filtered = await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None,
            type: AdminReadEndpoints.AdminEventType.Natural);

        Assert.Equal(200, unfiltered.Count);
        Assert.DoesNotContain(unfiltered, row => EventSlug(row) == natural);
        Assert.Equal([natural], filtered.Select(EventSlug).ToArray());
    }

    private static async Task<string[]> LoadEventSlugsAsync(
        PredictionMarketDbContext db,
        AdminReadEndpoints.AdminEventType type) =>
        (await AdminReadEndpoints.LoadEventsAsync(db, CancellationToken.None, type: type))
        .Select(EventSlug)
        .ToArray();

    private static string EventSlug(object row)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(row));
        return json.RootElement.GetProperty("Slug").GetString()!;
    }

    private static string AddTypedEvent(
        PredictionMarketDbContext db,
        string categorySlug,
        string eventSlug,
        MarketTemplate template,
        string? sourceInterval,
        DateTimeOffset? createdAt = null)
    {
        var created = createdAt ?? Now;
        var category = db.Categories.Local.FirstOrDefault(row => row.Slug == categorySlug)
            ?? Category.Create(categorySlug, categorySlug);
        if (db.Entry(category).State == EntityState.Detached) db.Categories.Add(category);
        var predictionEvent = PredictionEvent.Create(category.Id, eventSlug, eventSlug, null, created);
        var opensAt = created;
        var closesAt = created.AddHours(1);
        var market = Market.Create(predictionEvent.Id, $"{eventSlug}-market", eventSlug, "Immutable rules", template,
            opensAt, closesAt, created, template == MarketTemplate.PriceDirection && sourceInterval == "1h"
                ? opensAt.AddMinutes(42)
                : null);
        if (template == MarketTemplate.PriceDirection && sourceInterval == "1h")
            market.ConfigureBinance("BTC-USDT", "1h", closesAt, 118_500m);
        else if (template == MarketTemplate.PriceDirection)
            market.ConfigureTwelveData("EUR-USD", sourceInterval ?? "1d", closesAt, 1.08m);
        else if (template == MarketTemplate.EconomicRelease)
            market.ConfigureEconomicRelease("forexfactory", "148387", closesAt);
        else if (template == MarketTemplate.NaturalEarthquake)
            market.ConfigureNaturalEarthquake("usgs", "jp-202604", closesAt);
        else if (template == MarketTemplate.NaturalWeather)
            market.ConfigureNaturalWeather("openmeteo", "tokyo-20260805", closesAt);
        else if (template == MarketTemplate.FootballMatch)
            market.ConfigureFootballMatch("oddsapi", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01", closesAt);
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(opensAt.AddMinutes(1));
        market.BeginClosing(closesAt);
        market.CompleteClosing(closesAt);
        db.Events.Add(predictionEvent);
        db.Markets.Add(market);
        return eventSlug;
    }

    private static PredictionMarketDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"admin-read-{Guid.NewGuid():N}").Options;
        return new PredictionMarketDbContext(options);
    }

    private static (PredictionEvent PredictionEvent, Market Market, Outcome[] Outcomes) AddThreeOutcomeMarket(
        PredictionMarketDbContext db, bool closed)
    {
        var category = Category.Create("science", "Science");
        var predictionEvent = PredictionEvent.Create(category.Id, $"event-{Guid.NewGuid():N}", "Three body event", null, Now);
        var market = Market.Create(predictionEvent.Id, $"market-{Guid.NewGuid():N}", "Which destination?",
            "Immutable authored rules", MarketTemplate.MutuallyExclusive, Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var outcomes = new[]
        {
            market.AddOutcome("earth", "Earth", 4_000, 0),
            market.AddOutcome("moon", "Moon", 3_500, 1),
            market.AddOutcome("orbit", "Orbit", 2_500, 2)
        };
        market.Open(Now);
        if (closed)
        {
            market.BeginClosing(Now);
            market.CompleteClosing(Now);
        }
        db.Categories.Add(category);
        db.Events.Add(predictionEvent);
        db.Markets.Add(market);
        return (predictionEvent, market, outcomes);
    }

    private static (User User, WalletAccount Wallet) AddUser(
        PredictionMarketDbContext db,
        string email,
        string handle,
        string displayName)
    {
        var user = User.Register(email, handle, displayName, Now);
        var wallet = WalletAccount.CreateUser(user.Id, Now);
        db.Users.Add(user);
        db.WalletAccounts.Add(wallet);
        return (user, wallet);
    }

    private static (Market Market, Outcome[] Outcomes) AddBinaryMarket(
        PredictionMarketDbContext db,
        PredictionEvent predictionEvent,
        string slug,
        DateTimeOffset opensAt,
        DateTimeOffset closesAt,
        MarketStatus status)
    {
        var market = Market.Create(predictionEvent.Id, slug, slug, "Immutable rules", MarketTemplate.ManualBinary,
            opensAt, closesAt, Now.AddDays(-1));
        var outcomes = new[]
        {
            market.AddOutcome("yes", "Yes", 5_000, 0),
            market.AddOutcome("no", "No", 5_000, 1)
        };
        if (status == MarketStatus.Scheduled)
        {
            market.Schedule(Now);
        }
        else
        {
            market.Open(opensAt.AddMinutes(1));
            if (status == MarketStatus.Closed)
            {
                market.BeginClosing(closesAt);
                market.CompleteClosing(closesAt);
            }
        }
        db.Markets.Add(market);
        return (market, outcomes);
    }

    private static readonly DateTimeOffset Now = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
}
