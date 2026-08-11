using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Api;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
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

        var candidates = await AdminReadEndpoints.LoadResolutionCandidatesAsync(db, 10, CancellationToken.None);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(candidates)));
        var root = json.RootElement;

        Assert.Equal("Immutable authored rules", root.GetProperty("Rules").GetString());
        var serializedOutcomes = root.GetProperty("Outcomes").EnumerateArray().ToArray();
        Assert.Equal(3, serializedOutcomes.Length);
        Assert.Equal(outcomes[2].Id, serializedOutcomes[2].GetProperty("Id").GetGuid());
        Assert.Equal(2, serializedOutcomes[2].GetProperty("SortOrder").GetInt32());
        Assert.Equal(outcomes[2].Id, root.GetProperty("ProposedWinningOutcomeId").GetGuid());
        Assert.Equal("ORBIT", root.GetProperty("ProposedOutcome").GetString());
        Assert.Equal(3, root.GetProperty("ProposedPayouts").GetArrayLength());
    }

    [Fact]
    public async Task Market_monitor_exposes_a_distinct_book_for_every_outcome()
    {
        await using var db = CreateDb();
        var (_, market, outcomes) = AddThreeOutcomeMarket(db, closed: false);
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
        var books = json.RootElement.GetProperty("Books").EnumerateArray().ToArray();

        Assert.Equal(3, books.Length);
        Assert.Equal(outcomes.Select(x => x.Id), books.Select(x => x.GetProperty("OutcomeId").GetGuid()));
        Assert.All(books, book => Assert.Single(book.GetProperty("Bids").EnumerateArray()));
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

    private static readonly DateTimeOffset Now = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
}
