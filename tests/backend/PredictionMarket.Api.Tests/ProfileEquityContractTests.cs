using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class ProfileEquityContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    public ProfileEquityContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Equity_series_is_the_cumulative_public_score_and_omits_private_balances()
    {
        var databaseName = $"profile-equity-{Guid.NewGuid():N}";
        using var factory = CreateFactory(databaseName);
        var joined = new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.Zero);
        var earlierJoin = new DateTimeOffset(2026, 8, 20, 0, 0, 0, TimeSpan.Zero);
        var august11 = new DateTimeOffset(2026, 8, 11, 15, 0, 0, TimeSpan.Zero);
        var august12 = new DateTimeOffset(2026, 8, 12, 15, 0, 0, TimeSpan.Zero);
        var august13 = new DateTimeOffset(2026, 8, 13, 15, 0, 0, TimeSpan.Zero);
        var august14 = new DateTimeOffset(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);
        var beforeJoin = new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var category = Category.Create("equity", "Equity");
            var occurrence = PredictionEvent.Create(category.Id, "equity-series", "Equity series", null, joined);
            var pilot = Register("pilot", "Pilot", joined);
            var rival = Register("rival", "Rival", joined);
            var early = Register("early", "Early", earlierJoin);
            var hidden = Register("hidden", "Hidden", joined);
            hidden.Profile.Update(null, null, false, joined);
            var blocked = Register("blocked", "Blocked", joined);
            blocked.Block(joined);
            var pilotWallet = WalletAccount.CreateUser(pilot.Id, joined);
            var rivalWallet = WalletAccount.CreateUser(rival.Id, joined);
            var earlyWallet = WalletAccount.CreateUser(early.Id, earlierJoin);
            var hiddenWallet = WalletAccount.CreateUser(hidden.Id, joined);

            var loss = CreateBinary(occurrence.Id, "equity-loss", joined);
            var win = CreateBinary(occurrence.Id, "equity-win", joined);
            var cancelled = CreateBinary(occurrence.Id, "equity-void", joined);
            var open = CreateBinary(occurrence.Id, "equity-open", joined);
            var sameA = CreateBinary(occurrence.Id, "equity-same-a", joined);
            var sameB = CreateBinary(occurrence.Id, "equity-same-b", joined);
            var clamped = CreateBinary(occurrence.Id, "equity-clamped", beforeJoin.AddDays(-2));
            Settle(loss, august11);
            Settle(win, august12);
            Settle(cancelled, august13, cancel: true);
            open.Open(open.OpensAt.AddHours(1));
            Settle(sameA, august14);
            Settle(sameB, august14);
            Settle(clamped, beforeJoin);

            db.AddRange(category, occurrence, pilot, rival, early, hidden, blocked,
                pilotWallet, rivalWallet, earlyWallet, hiddenWallet,
                loss, win, cancelled, open, sameA, sameB, clamped);
            db.Positions.AddRange(
                Realize(pilotWallet.Id, loss.Outcomes[0].Id, 50_000, 0),
                Realize(pilotWallet.Id, win.Outcomes[0].Id, 0, 240_000),
                Realize(pilotWallet.Id, win.Outcomes[1].Id, 10_000, 0),
                Realize(pilotWallet.Id, cancelled.Outcomes[0].Id, 0, 20_000),
                Realize(pilotWallet.Id, open.Outcomes[0].Id, 0, 999_000),
                Realize(pilotWallet.Id, sameA.Outcomes[0].Id, 0, 1_000),
                Realize(pilotWallet.Id, sameB.Outcomes[0].Id, 0, 2_000),
                Realize(rivalWallet.Id, win.Outcomes[0].Id, 0, 1_000_000),
                Realize(earlyWallet.Id, clamped.Outcomes[0].Id, 0, 10_000),
                Realize(hiddenWallet.Id, win.Outcomes[1].Id, 0, 500_000));
            await db.SaveChangesAsync();

            var trailing = new[] { (Id: sameA.Id, Pnl: 1_000L), (Id: sameB.Id, Pnl: 2_000L) }.OrderBy(x => x.Id).ToArray();
            long score = 200_000;
            var expected = new List<(DateTimeOffset At, long Score)>
            {
                (joined, 0),
                (august11, -50_000),
                (august12, 180_000),
                (august13, 200_000),
            };
            foreach (var step in trailing)
            {
                score += step.Pnl;
                expected.Add((august14, score));
            }

            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/profiles/Pilot/equity");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("availableAtoms", body, StringComparison.Ordinal);
            Assert.DoesNotContain(pilot.Email, body, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            Assert.Equal(["handle", "points"], root.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
            Assert.Equal("pilot", root.GetProperty("handle").GetString());
            var points = root.GetProperty("points").EnumerateArray().Select(point =>
            {
                Assert.Equal(["at", "scoreAtoms"], point.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
                return (At: point.GetProperty("at").GetDateTimeOffset(), Score: point.GetProperty("scoreAtoms").GetInt64());
            }).ToArray();
            Assert.Equal(expected.Select(point => (point.At, point.Score)), points.Select(point => (point.At, point.Score)));
            Assert.DoesNotContain(points, point => point.Score is 999_000 or 1_000_000 or 500_000);

            var profile = await client.GetFromJsonAsync<JsonElement>("/api/profiles/pilot");
            Assert.Equal(score, profile.GetProperty("stats").GetProperty("scoreAtoms").GetInt64());
            Assert.Equal(points[^1].Score, profile.GetProperty("stats").GetProperty("scoreAtoms").GetInt64());

            var clampedResponse = await client.GetAsync("/api/profiles/early/equity");
            Assert.Equal(HttpStatusCode.OK, clampedResponse.StatusCode);
            using var clampedDocument = JsonDocument.Parse(await clampedResponse.Content.ReadAsStringAsync());
            var clampedPoints = clampedDocument.RootElement.GetProperty("points").EnumerateArray().ToArray();
            Assert.Equal(2, clampedPoints.Length);
            Assert.All(clampedPoints, point => Assert.Equal(earlierJoin, point.GetProperty("at").GetDateTimeOffset()));
            Assert.Equal(0, clampedPoints[0].GetProperty("scoreAtoms").GetInt64());
            Assert.Equal(10_000, clampedPoints[1].GetProperty("scoreAtoms").GetInt64());
        }
    }

    [Fact]
    public async Task Equity_is_not_found_for_missing_private_or_blocked_profiles()
    {
        var databaseName = $"profile-equity-hidden-{Guid.NewGuid():N}";
        using var factory = CreateFactory(databaseName);
        var joined = new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.Zero);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var hidden = Register("hidden", "Hidden", joined);
            hidden.Profile.Update("secret bio", null, false, joined);
            var blocked = Register("blocked", "Blocked", joined);
            blocked.Block(joined);
            db.AddRange(hidden, blocked, WalletAccount.CreateUser(hidden.Id, joined), WalletAccount.CreateUser(blocked.Id, joined));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        foreach (var handle in new[] { "missing", "hidden", "blocked", "Hidden" })
        {
            var response = await client.GetAsync($"/api/profiles/{handle}/equity");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("secret bio", body, StringComparison.Ordinal);
            Assert.DoesNotContain("scoreAtoms", body, StringComparison.Ordinal);
        }
    }

    private WebApplicationFactory<Program> CreateFactory(string databaseName) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<PredictionMarketDbContext>();
            services.RemoveAll<DbContextOptions<PredictionMarketDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<PredictionMarketDbContext>>();
            services.AddDbContext<PredictionMarketDbContext>(options => options
                .UseInMemoryDatabase(databaseName)
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        }));

    private static User Register(string handle, string displayName, DateTimeOffset joined)
    {
        var user = User.Register($"{handle}-{Guid.NewGuid():N}@example.test", handle, displayName, joined);
        user.SetPasswordHash("test-hash", joined);
        return user;
    }

    internal static Market CreateBinary(Guid eventId, string slug, DateTimeOffset opensAt)
    {
        var market = Market.Create(eventId, slug, slug, "Rules for the equity series.", MarketTemplate.ManualBinary,
            opensAt, opensAt.AddDays(30), opensAt.AddMinutes(-1));
        market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        return market;
    }

    internal static void Settle(Market market, DateTimeOffset settledAt, bool cancel = false)
    {
        var tradingAt = market.OpensAt.AddHours(1);
        market.Open(tradingAt);
        market.BeginClosing(tradingAt);
        market.CompleteClosing(tradingAt);
        market.BeginResolving(tradingAt);
        market.BeginSettlement(tradingAt);
        if (cancel) market.MarkCancelledAfterVoid(settledAt);
        else market.MarkSettled(settledAt);
    }

    internal static Position Realize(Guid accountId, Guid outcomeId, long costAtoms, long payoutAtoms)
    {
        var position = Position.Create(accountId, outcomeId);
        position.Acquire(1, costAtoms);
        position.Settle(payoutAtoms);
        return position;
    }
}
