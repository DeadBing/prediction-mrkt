using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class ForexMarketAutomationTests
{
    private static readonly string[] Symbols =
        ["EUR-USD", "GBP-USD", "USD-JPY", "AUD-USD", "XAU-USD", "XAG-USD", "WTI-USD", "XBR-USD"];
    private static readonly DateTimeOffset YearStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WithinGrace = YearStart.AddMinutes(1);

    [Fact]
    public async Task New_year_boundary_creates_exactly_eight_current_markets_for_each_supported_period()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        var prices = new ForexRouter();
        var service = CreateService(db, prices, new FixedTimeProvider(WithinGrace));
        var settings = Settings();

        var created = await service.EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);
        var duplicatePass = await service.EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(32, created);
        Assert.Equal(0, duplicatePass);
        var markets = await db.Markets.AsNoTracking().OrderBy(x => x.SourceInterval).ThenBy(x => x.SourceSymbol).ToListAsync();
        Assert.Equal(32, markets.Count);
        Assert.Equal(Symbols.Order(), markets.Select(x => x.SourceSymbol!).Distinct().Order());
        foreach (var interval in new[] { "1h", "1d", "1mo", "1y" })
            Assert.Equal(8, markets.Count(x => x.SourceInterval == interval));
        Assert.All(markets, market =>
        {
            Assert.Equal("twelvedata", market.SourceProvider);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(YearStart, market.OpensAt);
            Assert.Equal(HourlyWindowPlanner.TradingClosesAt(market.OpensAt, market.ClosesAt), market.TradingClosesAt);
            Assert.Equal(market.ClosesAt, market.ExpectedResolutionAt);
            Assert.True(market.StrikePrice > 0);
        });
        Assert.Equal(8, markets.Count(x => x.ClosesAt == YearStart.AddHours(1)));
        Assert.Equal(8, markets.Count(x => x.ClosesAt == YearStart.AddDays(1)));
        Assert.Equal(8, markets.Count(x => x.ClosesAt == YearStart.AddMonths(1)));
        Assert.Equal(8, markets.Count(x => x.ClosesAt == YearStart.AddYears(1)));
        Assert.DoesNotContain(markets, market => market.OpensAt > WithinGrace);

        var jobs = await db.HourlyMarketJobs.AsNoTracking().ToListAsync();
        Assert.Equal(32, jobs.Count);
        Assert.All(jobs, job => Assert.StartsWith("automatic:live-v1:", job.AutomationKey, StringComparison.Ordinal));
        Assert.Equal(32, jobs.Select(x => x.AutomationKey).Distinct(StringComparer.Ordinal).Count());
        var outcomeSlugs = await db.Outcomes.AsNoTracking().Select(x => x.Slug).Distinct().Order().ToListAsync();
        Assert.Equal(["no", "yes"], outcomeSlugs);
    }

    [Fact]
    public async Task Failed_websocket_subscription_uses_one_exact_minute_rest_batch_and_creates_on_time()
    {
        var now = YearStart.AddMinutes(2);
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", now));
        await db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["TwelveData:ApiKey"] = "testkey12345678" }).Build();
        var options = TwelveDataRestOptions.Read(configuration, apiKeyRequired: true);
        var handler = new CountingHandler("""
            {"meta":{"symbol":"GBP/USD","interval":"1min","timezone":"UTC"},"values":[
              {"datetime":"2026-01-01 00:00:00","open":"1.25","high":"1.26","low":"1.24","close":"1.255"}
            ],"status":"ok"}
            """);
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(["GBP-USD"]);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("error", [],
            [new TwelveDataSubscriptionFailure("GBP-USD", "GBP/USD", "403", "not available on websocket")]));
        var clock = new FixedTimeProvider(now);
        var rest = new TwelveDataRestClient(new HttpClient(handler), options, new TwelveDataCreditLimiter(clock));
        var prices = new TwelveDataReferencePriceProvider(db, rest, options, clock,
            new TwelveDataLiveQuoteStore(), subscriptions);
        var settings = new ForexAutomationSettings(true, ["GBP-USD"], 0,
            TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

        var created = await CreateService(db, prices, clock)
            .EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(4, created);
        Assert.Equal(4, await db.Markets.CountAsync());
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(1.25m, market.StrikePrice));
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("interval=1min", handler.RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Period_start_quote_with_wrong_window_end_does_not_create_market_or_job()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();

        var created = await CreateService(db, new ForexRouter(TimeSpan.FromMinutes(1)), new FixedTimeProvider(WithinGrace))
            .EnsureCurrentForexMarketsAsync(Settings(), CancellationToken.None);

        Assert.Equal(0, created);
        Assert.Equal(0, await db.Markets.CountAsync());
        Assert.Equal(0, await db.HourlyMarketJobs.CountAsync());
    }

    [Fact]
    public async Task Forex_resolution_uses_frozen_strike_and_equal_final_price_selects_no()
    {
        await using var db = CreateDb();
        var admin = User.Register("forex-admin@qanta.test", "Forex Admin", YearStart);
        admin.PromoteToAdmin(YearStart);
        var eventId = Guid.NewGuid();
        var end = YearStart.AddDays(1);
        var market = Market.Create(eventId, "eur-usd-day", "EUR/USD day", "Immutable rules",
            MarketTemplate.PriceDirection, YearStart, end, YearStart,
            HourlyWindowPlanner.TradingClosesAt(YearStart, end));
        market.ConfigureTwelveData("EUR-USD", "1d", end, 1.125m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        var no = market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(YearStart);
        market.BeginClosing(end);
        market.CompleteClosing(end);
        var job = HourlyMarketJob.Create("automatic:live-v1:1d:EUR-USD:20260101T000000Z", eventId,
            market.Id, "EUR-USD", "1d", YearStart, end, YearStart);
        job.MarkTrading(YearStart);
        job.MarkAwaitingCandle(end);
        db.AddRange(admin, market, job);
        await db.SaveChangesAsync();
        var now = end.AddMinutes(3);
        var candle = new ReferenceCandleData("twelvedata", "EUR-USD", YearStart, end,
            1.10m, 1.15m, 1.12m, 1.125m, 0m,
            "quote-store://twelvedata/EUR-USD/15m", "https://api.twelvedata.com/time_series");

        var result = await CreateService(db, new ForexRouter(), new FixedTimeProvider(now)).PersistResolutionAsync(
            job.Id, admin.Id, candle,
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0, TimeSpan.Zero, TimeSpan.FromMinutes(1)),
            now, CancellationToken.None);

        Assert.Equal(EfHourlyMarketAutomationService.PersistResolutionOutcome.Created, result);
        var resolution = await db.MarketResolutions.Include(x => x.Payouts).SingleAsync();
        Assert.Equal(ResolutionMethod.TwelveDataTimeSeries, resolution.Method);
        Assert.Equal(no.Id, resolution.WinningOutcomeId);
        Assert.Equal(MarketConstants.PayoutAtoms,
            resolution.Payouts.Single(x => x.OutcomeId == no.Id).PayoutAtoms);
        Assert.Contains("\"EqualPricesResolveTo\":\"NOT_UP\"", resolution.EvidenceJson, StringComparison.Ordinal);
    }

    private static ForexAutomationSettings Settings() => new(
        true, Symbols, 0, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

    private static EfHourlyMarketAutomationService CreateService(
        PredictionMarketDbContext db,
        IReferencePriceProvider prices,
        TimeProvider clock) =>
        new(db, new RejectingOrderCommands(), prices, new ConfigurationBuilder().Build(), clock,
            NullLogger<EfHourlyMarketAutomationService>.Instance);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"forex-automation-{Guid.NewGuid():N}").Options);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CountingHandler(string json) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });
        }
    }

    private sealed class ForexRouter(TimeSpan? windowEndOffset = null) : IReferencePriceProvider, IReferencePriceProviderRouter
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Legacy fetch is not used by Forex automation tests.");

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Legacy fetch is not used by Forex automation tests.");

        public Task<ReferencePriceFetchResult> FetchFinalAsync(string provider, string productId, string interval,
            DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReferencePriceFetchResult.Retryable("Not used."));

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string provider, string productId, string interval,
            DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            Assert.Equal("twelvedata", provider);
            var index = Array.IndexOf(Symbols, productId);
            var open = 1m + (index + 1) / 100m;
            return Task.FromResult(ReferencePriceFetchResult.Available(new ReferenceCandleData(
                provider, productId, windowStart, windowEnd + (windowEndOffset ?? TimeSpan.Zero), open - 0.001m, open + 0.001m,
                open, open, 0m, "quote-store://test")));
        }
    }

    private sealed class RejectingOrderCommands : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException();

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException();

        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }
}
