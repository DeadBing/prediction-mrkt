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
        ["EUR-USD", "XAU-USD"];
    private static readonly DateTimeOffset YearStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WithinGrace = YearStart.AddMinutes(1);

    [Fact]
    public async Task New_year_boundary_creates_exactly_two_current_markets_for_each_supported_period()
    {
        await using var db = CreateDb();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", WithinGrace));
        await db.SaveChangesAsync();
        var prices = new ForexRouter();
        var service = CreateService(db, prices, new FixedTimeProvider(WithinGrace));
        var settings = Settings();

        var created = await service.EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);
        var duplicatePass = await service.EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(8, created);
        Assert.Equal(0, duplicatePass);
        var markets = await db.Markets.AsNoTracking().OrderBy(x => x.SourceInterval).ThenBy(x => x.SourceSymbol).ToListAsync();
        Assert.Equal(8, markets.Count);
        Assert.Equal(Symbols.Order(), markets.Select(x => x.SourceSymbol!).Distinct().Order());
        foreach (var interval in new[] { "1h", "1d", "1mo", "1y" })
            Assert.Equal(2, markets.Count(x => x.SourceInterval == interval));
        Assert.All(markets, market =>
        {
            Assert.Equal("twelvedata", market.SourceProvider);
            Assert.Equal(MarketStatus.Open, market.Status);
            Assert.Equal(YearStart, market.OpensAt);
            Assert.Equal(HourlyWindowPlanner.TradingClosesAt(market.OpensAt, market.ClosesAt), market.TradingClosesAt);
            Assert.Equal(market.ClosesAt, market.ExpectedResolutionAt);
            Assert.True(market.StrikePrice > 0);
        });
        Assert.Equal(2, markets.Count(x => x.ClosesAt == YearStart.AddHours(1)));
        Assert.Equal(2, markets.Count(x => x.ClosesAt == YearStart.AddDays(1)));
        Assert.Equal(2, markets.Count(x => x.ClosesAt == YearStart.AddMonths(1)));
        Assert.Equal(2, markets.Count(x => x.ClosesAt == YearStart.AddYears(1)));
        Assert.DoesNotContain(markets, market => market.OpensAt > WithinGrace);

        var jobs = await db.HourlyMarketJobs.AsNoTracking().ToListAsync();
        Assert.Equal(8, jobs.Count);
        Assert.All(jobs, job => Assert.StartsWith("automatic:live-v1:", job.AutomationKey, StringComparison.Ordinal));
        Assert.Equal(8, jobs.Select(x => x.AutomationKey).Distinct(StringComparer.Ordinal).Count());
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
            {"meta":{"symbol":"XAU/USD","interval":"1min","timezone":"UTC"},"values":[
              {"datetime":"2026-01-01 00:00:00","open":"2550","high":"2551","low":"2549","close":"2550.5"}
            ],"status":"ok"}
            """);
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(["XAU-USD"]);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("error", [],
            [new TwelveDataSubscriptionFailure("XAU-USD", "XAU/USD", "403", "not available on websocket")]));
        var clock = new FixedTimeProvider(now);
        var rest = new TwelveDataRestClient(new HttpClient(handler), options, new TwelveDataCreditLimiter(clock));
        var prices = new TwelveDataReferencePriceProvider(db, rest, options, clock,
            new TwelveDataLiveQuoteStore(), subscriptions);
        var settings = new ForexAutomationSettings(true, ["XAU-USD"], 0,
            TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

        var created = await CreateService(db, prices, clock)
            .EnsureCurrentForexMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(4, created);
        Assert.Equal(4, await db.Markets.CountAsync());
        Assert.All(await db.Markets.AsNoTracking().ToListAsync(), market => Assert.Equal(2550m, market.StrikePrice));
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
        var admin = User.Register("forex-admin@premarex.test", "Forex Admin", YearStart);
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
        Assert.Contains("\"ConfirmationKind\":\"two-delayed-rest-stability-observations\"",
            resolution.EvidenceJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Awaiting_forex_job_resolves_from_stable_rest_when_immutable_websocket_bars_disagree()
    {
        var start = YearStart;
        var end = start.AddHours(1);
        var now = end.AddMinutes(3);
        await using var db = CreateDb();
        var admin = User.Register("rest-stability-admin@premarex.test", "REST Stability Admin", start);
        admin.PromoteToAdmin(start);
        var eventId = Guid.NewGuid();
        var market = Market.Create(eventId, "eur-usd-rest-stability", "EUR/USD REST stability", "Rules",
            MarketTemplate.PriceDirection, start, end, start,
            HourlyWindowPlanner.TradingClosesAt(start, end));
        market.ConfigureTwelveData("EUR-USD", "1h", end, 1.15m);
        market.AddOutcome("yes", "YES", 5_000, 0);
        var no = market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(start);
        market.BeginClosing(end);
        market.CompleteClosing(end);
        var job = HourlyMarketJob.Create("automatic:live-v1:1h:EUR-USD:20260101T000000Z", eventId,
            market.Id, "EUR-USD", "1h", start, end, start);
        job.MarkTrading(start);
        job.MarkAwaitingCandle(end);
        db.AddRange(admin, market, job);
        db.QuoteCandles.AddRange(
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", start, start.AddMinutes(15),
                1.15m, 1.17m, 1.14m, 1.16m, null, "websocket", end.AddMinutes(1)),
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", start.AddMinutes(15), start.AddMinutes(30),
                1.16m, 1.18m, 1.15m, 1.17m, null, "websocket", end.AddMinutes(1)),
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", start.AddMinutes(30), start.AddMinutes(45),
                1.17m, 1.19m, 1.16m, 1.18m, null, "websocket", end.AddMinutes(1)),
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", start.AddMinutes(45), end,
                1.18m, 1.21m, 1.17m, 1.20m, null, "websocket", end.AddMinutes(1)));
        await db.SaveChangesAsync();
        var originalWebSocketBars = await SnapshotWebSocketBarsAsync(db);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["TwelveData:ApiKey"] = "testkey12345678",
                ["TwelveData:StabilityDelaySeconds"] = "2"
            }).Build();
        var options = TwelveDataRestOptions.Read(configuration, apiKeyRequired: true);
        var handler = new CountingHandler(RestResolutionHourJson());
        var clock = new MutableTimeProvider(now);
        var rest = new TwelveDataRestClient(new HttpClient(handler), options,
            new TwelveDataCreditLimiter(clock));
        var prices = new TwelveDataReferencePriceProvider(db, rest, options, clock,
            new TwelveDataLiveQuoteStore(), new TwelveDataSubscriptionState());
        var service = CreateService(db, prices, clock);
        var settings = AutomationMaintenanceSettings.From(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0,
                TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            Settings());

        var first = await service.ResolveDueMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(new EfHourlyMarketAutomationService.ResolutionPassResult(0, 1, 0), first);
        var awaiting = await db.HourlyMarketJobs.AsNoTracking().SingleAsync();
        Assert.Equal(HourlyMarketJobStatus.AwaitingCandle, awaiting.Status);
        Assert.Equal(1, awaiting.Attempts);
        Assert.Equal(now.AddMinutes(2), awaiting.NextAttemptAt);
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());
        Assert.Equal(1, await db.TwelveDataRestObservations.CountAsync());

        clock.Advance(TimeSpan.FromMinutes(2));
        var second = await service.ResolveDueMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(new EfHourlyMarketAutomationService.ResolutionPassResult(1, 0, 0), second);
        var resolution = await db.MarketResolutions.AsNoTracking().SingleAsync();
        Assert.Equal(ResolutionMethod.TwelveDataTimeSeries, resolution.Method);
        Assert.Equal(no.Id, resolution.WinningOutcomeId);
        Assert.Contains("\"ConfirmationKind\":\"two-delayed-rest-stability-observations\"",
            resolution.EvidenceJson, StringComparison.Ordinal);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(HourlyMarketJobStatus.Resolving,
            (await db.HourlyMarketJobs.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(1.10m, (await db.ReferenceCandles.AsNoTracking().SingleAsync()).Close);
        Assert.Equal(2, await db.TwelveDataRestObservations.CountAsync());
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(originalWebSocketBars, await SnapshotWebSocketBarsAsync(db));
    }

    [Fact]
    public async Task Resolution_pass_still_resolves_a_materialized_pre_cutover_legacy_symbol()
    {
        await using var db = CreateDb();
        var admin = User.Register("legacy-forex-admin@premarex.test", "Legacy Forex Admin", YearStart);
        admin.PromoteToAdmin(YearStart);
        var eventId = Guid.NewGuid();
        var end = YearStart.AddDays(1);
        var market = Market.Create(eventId, "legacy-gbp-usd-day", "GBP/USD day", "Immutable rules",
            MarketTemplate.PriceDirection, YearStart, end, YearStart,
            HourlyWindowPlanner.TradingClosesAt(YearStart, end));
        market.ConfigureTwelveData("EUR-USD", "1d", end, 1.25m);
        var yes = market.AddOutcome("yes", "YES", 5_000, 0);
        market.AddOutcome("no", "NO", 5_000, 1);
        market.Open(YearStart);
        market.BeginClosing(end);
        market.CompleteClosing(end);
        var job = HourlyMarketJob.Create("automatic:live-v1:1d:GBP-USD:20260101T000000Z", eventId,
            market.Id, "GBP-USD", "1d", YearStart, end, YearStart);
        job.MarkTrading(YearStart);
        job.MarkAwaitingCandle(end);
        db.AddRange(admin, market, job);
        await db.SaveChangesAsync();

        // Simulate a valid row created by a pre-cutover binary without reopening the creation allowlist.
        db.Entry(market).Property(x => x.SourceSymbol).CurrentValue = "GBP-USD";
        await db.SaveChangesAsync();

        var now = end.AddMinutes(3);
        var candle = new ReferenceCandleData("twelvedata", "GBP-USD", YearStart, end,
            1.24m, 1.27m, 1.25m, 1.26m, 0m,
            "quote-store://twelvedata/GBP-USD/15m", "https://api.twelvedata.com/time_series");
        var service = CreateService(db, new ForexRouter(finalCandle: candle), new FixedTimeProvider(now));
        var settings = AutomationMaintenanceSettings.From(
            new HourlyAutomationSettings(true, ["BTC-USDT"], 1, 0,
                TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            Settings());

        var result = await service.ResolveDueMarketsAsync(settings, CancellationToken.None);

        Assert.Equal(new EfHourlyMarketAutomationService.ResolutionPassResult(1, 0, 0), result);
        var resolution = await db.MarketResolutions.Include(x => x.Payouts).SingleAsync();
        Assert.Equal(ResolutionMethod.TwelveDataTimeSeries, resolution.Method);
        Assert.Equal(yes.Id, resolution.WinningOutcomeId);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.SingleAsync()).Status);
        Assert.Equal(HourlyMarketJobStatus.Resolving, (await db.HourlyMarketJobs.SingleAsync()).Status);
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

    private static async Task<List<CandleSnapshot>> SnapshotWebSocketBarsAsync(PredictionMarketDbContext db)
    {
        var candles = await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Interval == "15m")
            .OrderBy(candle => candle.WindowStart)
            .ToListAsync();
        return candles.Select(candle => new CandleSnapshot(
            candle.Id, candle.WindowStart, candle.WindowEnd, candle.Open, candle.High,
            candle.Low, candle.Close, candle.Volume, candle.Source, candle.RetrievedAt)).ToList();
    }

    private static string RestResolutionHourJson() =>
        """
        {"meta":{"symbol":"EUR/USD","interval":"15min","timezone":"UTC"},"values":[
          {"datetime":"2026-01-01 00:00:00","open":"1.15","high":"1.17","low":"1.14","close":"1.16"},
          {"datetime":"2026-01-01 00:15:00","open":"1.16","high":"1.18","low":"1.15","close":"1.17"},
          {"datetime":"2026-01-01 00:30:00","open":"1.17","high":"1.19","low":"1.12","close":"1.13"},
          {"datetime":"2026-01-01 00:45:00","open":"1.13","high":"1.14","low":"1.09","close":"1.10"}
        ],"status":"ok"}
        """;

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan value) => now += value;
    }

    private sealed record CandleSnapshot(
        Guid Id,
        DateTimeOffset WindowStart,
        DateTimeOffset WindowEnd,
        decimal Open,
        decimal High,
        decimal Low,
        decimal Close,
        decimal? Volume,
        string Source,
        DateTimeOffset RetrievedAt);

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

    private sealed class ForexRouter(
        TimeSpan? windowEndOffset = null,
        ReferenceCandleData? finalCandle = null) : IReferencePriceProvider, IReferencePriceProviderRouter
    {
        public string Name => "binance";

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Legacy fetch is not used by Forex automation tests.");

        public Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Legacy fetch is not used by Forex automation tests.");

        public Task<ReferencePriceFetchResult> FetchFinalAsync(string provider, string productId, string interval,
            DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            if (finalCandle is null)
                return Task.FromResult(ReferencePriceFetchResult.Retryable("Not used."));
            Assert.Equal("twelvedata", provider);
            Assert.Equal(finalCandle.Symbol, productId);
            Assert.Equal("1d", interval);
            Assert.Equal(finalCandle.WindowStart, windowStart);
            Assert.Equal(finalCandle.WindowEnd, windowEnd);
            return Task.FromResult(ReferencePriceFetchResult.Available(finalCandle));
        }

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
