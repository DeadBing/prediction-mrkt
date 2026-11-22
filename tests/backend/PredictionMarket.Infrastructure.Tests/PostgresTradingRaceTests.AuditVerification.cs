using System.Data;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Resolution;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Settlement;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    private sealed class StaticHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://api.binance.com") };
    }

    private sealed class FakeBinanceKlinesHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    // H7: price-lognormal-v1 valuation ALWAYS fails on Binance hourly crypto markets (slugs "up"/"down") with mm_model_unsupported
    [Fact]
    public async Task Audit_H7_PriceLognormal_Valuation_Fails_On_Binance_UpDown_Market()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 5, 0, TimeSpan.Zero);
        Guid marketId;
        await using (var db = database!.CreateDbContext())
        {
            var cat = Category.Create("crypto-val", "Crypto");
            var ev = PredictionEvent.Create(cat.Id, "btc-val", "BTC", null, now);
            var m = Market.Create(ev.Id, "btc-1h-val", "BTC UP?", "Rules", MarketTemplate.PriceDirection,
                now.AddMinutes(-5), now.AddMinutes(55), now.AddMinutes(-6), now.AddMinutes(37));
            m.ConfigureBinance("BTC-USDT", "1h", now.AddMinutes(55), 90_000m);
            m.AddOutcome("up", "UP", 5000, 0);
            m.AddOutcome("down", "NOT_UP", 5000, 1);
            m.Open(now);
            db.AddRange(cat, ev, m);
            await db.SaveChangesAsync();
            marketId = m.Id;
        }

        // Build 121 valid Binance 1m klines ending at the exact minute boundary before now (close == start + 59_999)
        var minuteMs = new DateTimeOffset(now.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var klines = Enumerable.Range(0, 121).Select(i =>
        {
            var openMs = minuteMs - (121 - i) * 60_000L;
            var closeMs = openMs + 59_999L;
            var px = (90_000m + (i % 5) * 10m).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"[{openMs},\"{px}\",\"{px}\",\"{px}\",\"{px}\",\"10\",{closeMs}]";
        });
        var json = "[" + string.Join(",", klines) + "]";

        await using var verifyDb = database.CreateDbContext();
        var clock = new FixedTimeProvider(now);
        var priceData = new MarketMakerPriceData(new StaticHttpFactory(new FakeBinanceKlinesHandler(json)), null!, verifyDb, new TwelveDataLiveQuoteStore());
        var service = new EfMarketMakerValuationService(verifyDb, clock, priceData, null!, null!, null!, null!, null!);

        var preview = await service.PreviewAsync(marketId);
        Assert.False(preview.Available);
        Assert.Equal("mm_model_unsupported", preview.Error);
    }

    // H9: Settled-but-unreturned MM market disappears from MarketMakingControlReadModel.ReadRisksAsync AND has FinalLossAtoms == 0
    [Fact]
    public async Task Audit_H9_Settled_Unreturned_MM_Market_Vanishes_From_ReadRisks_And_FinalLoss()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        Guid marketId;
        await using (var db = database!.CreateDbContext())
        {
            var cat = Category.Create("mm-risk", "MM Risk");
            var ev = PredictionEvent.Create(cat.Id, "mm-risk-ev", "MM Risk", null, now);
            var m = Market.Create(ev.Id, "mm-risk-m", "MM Risk M", "Rules", MarketTemplate.ManualBinary,
                now.AddHours(-2), now.AddHours(-1), now.AddHours(-3));
            m.AddOutcome("yes", "Yes", 5000, 0);
            m.AddOutcome("no", "No", 5000, 1);
            m.Open(now.AddHours(-2));
            m.BeginClosing(now.AddMinutes(-30));
            m.CompleteClosing(now.AddMinutes(-29));
            m.BeginResolving(now.AddMinutes(-20));
            m.BeginSettlement(now.AddMinutes(-5));
            m.MarkSettled(now);

            var admin = AdminAccount.CreateSuperAdmin($"mm-admin-{Guid.NewGuid():N}@example.test", "Admin", WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, now);
            var mmWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketMakerRisk, "MM Risk Wallet", now);
            // Funded 1,000,000 atoms (100 VUSD), lost 800,000 atoms (80 VUSD) -> only 200,000 atoms left!
            mmWallet.Credit(200_000, now);
            var proposalId = Guid.NewGuid();
            var proposal = MarketMakerCapitalProposal.Create(proposalId, m.Id, admin.Id, 0, "{}", now);
            proposal.Confirm(admin.Id, now);
            var cap = MarketMakerCapital.Create(m.Id, mmWallet.Id);
            cap.Approve(proposalId, 1_000_000, 1_000_000, 0);
            db.AddRange(cat, ev, m, admin, mmWallet, proposal, cap);
            await db.SaveChangesAsync();
            marketId = m.Id;
        }

        await using var readDb = database.CreateDbContext();
        var risks = await MarketMakingControlReadModel.ReadRisksAsync(readDb, CancellationToken.None);
        var finalLoss = await readDb.MarketMakerCapitals.SumAsync(x => (long?)x.FinalLossAtoms) ?? 0;

        Assert.DoesNotContain(risks, x => x.MarketId == marketId); // Excluded because Status == Settled!
        Assert.Equal(0L, finalLoss); // Still 0 because ReturnSettledAsync hasn't run yet!
    }

    // H17: OpenMeteoWeatherProvider.ParseDaily silently accepts Fahrenheit ("°F") and wrong timezone ("GMT")
    [Fact]
    public void Audit_H17_OpenMeteo_ParseDaily_Silently_Accepts_Fahrenheit_And_GMT_Timezone()
    {
        var targetDate = new DateOnly(2026, 11, 22);
        var payload = """
        {
          "latitude": 35.68,
          "longitude": 139.69,
          "timezone": "GMT",
          "daily_units": { "time": "iso8601", "temperature_2m_max": "°F", "temperature_2m_min": "°F" },
          "daily": { "time": ["2026-11-22"], "temperature_2m_max": [55.4], "temperature_2m_min": [41.0] }
        }
        """;
        var (forecast, error) = OpenMeteoWeatherProvider.ParseDaily(payload, targetDate);
        Assert.Null(error);
        Assert.NotNull(forecast);
        Assert.Equal(55.4m, forecast!.MaximumCelsius); // Parsed °F as Celsius!
        Assert.Equal(0m, forecast.ResolvedElevation); // Missing elevation silently defaulted to 0
    }

    // M8: PlatformSafetyService.ReconcileAndStopAsync takes RepeatableRead BEFORE pg_advisory_xact_lock -> 40001 serialization failure!
    [Fact]
    public async Task Audit_M8_ReconcileAndStopAsync_RepeatableRead_Before_AdvisoryLock_Throws_40001()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);

        await using var db1 = database!.CreateDbContext();
        await using var tx1 = await db1.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await PlatformSafetyGate.AcquireExclusiveAsync(db1, CancellationToken.None);
        var state1 = await PlatformSafetyGate.LockStateAsync(db1, CancellationToken.None);
        Assert.NotNull(state1);

        var tx2Task = Task.Run(async () =>
        {
            await using var db2 = database.CreateDbContext();
            var settlement = new EfMarketSettlementService(db2, new EmptyOrderCommandService(), clock, NullLogger<EfMarketSettlementService>.Instance);
            var safety = new EfPlatformSafetyService(db2, settlement, clock);
            return await safety.ReconcileAndStopAsync();
        });

        await Task.Delay(300);

        state1!.StopForReconciliationDrift(Guid.NewGuid(), ["concurrent stop"], now);
        await db1.SaveChangesAsync();
        await tx1.CommitAsync();

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => tx2Task);
        var pgEx = ex as PostgresException ?? ex.InnerException as PostgresException ?? ex.GetBaseException() as PostgresException;
        Assert.NotNull(pgEx);
        Assert.Equal("40001", pgEx!.SqlState);
    }

    // M14: MarketMakerPriceData calls TryGetAtOrAfter(now - 30s) returning OLDEST tick, causing ObservedAt < 15m boundary -> mm_model_stale_source!
    [Fact]
    public async Task Audit_M14_TwelveData_PriceLognormal_Returns_Oldest_Tick_And_Fails_Stale_At_15m_Boundary()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 15, 5, TimeSpan.Zero);
        var boundary = new DateTimeOffset(2026, 11, 22, 12, 15, 0, TimeSpan.Zero);

        Guid marketId;
        await using (var db = database!.CreateDbContext())
        {
            var cat = Category.Create("fx-val", "Forex");
            var ev = PredictionEvent.Create(cat.Id, "eurusd-val", "EUR/USD", null, now);
            var m = Market.Create(ev.Id, "eurusd-1h", "EUR/USD UP?", "Rules", MarketTemplate.PriceDirection,
                now.AddMinutes(-15), now.AddMinutes(45), now.AddMinutes(-16), now.AddMinutes(27));
            m.ConfigureTwelveData("EUR-USD", "1h", now.AddMinutes(45), 1.0800m);
            m.AddOutcome("yes", "YES", 5000, 0);
            m.AddOutcome("no", "NO", 5000, 1);
            m.Open(now);
            db.AddRange(cat, ev, m);

            for (var i = 0; i < 64; i++)
            {
                var wEnd = boundary.AddMinutes(-15 * (63 - i));
                var px = 1.0800m + (i % 4) * 0.0005m;
                db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", "EUR-USD", "15m", wEnd.AddMinutes(-15), wEnd, px, px + 0.001m, px - 0.001m, px, null, "websocket", wEnd));
            }
            await db.SaveChangesAsync();
            marketId = m.Id;
        }

        var store = new TwelveDataLiveQuoteStore();
        store.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", boundary.AddSeconds(-5), 1.0810m, null, null, null, null, null, null, null, null, null));
        store.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", now.AddSeconds(-1), 1.0825m, null, null, null, null, null, null, null, null, null));

        await using var verifyDb = database.CreateDbContext();
        var clock = new FixedTimeProvider(now);
        var priceData = new MarketMakerPriceData(null!, null!, verifyDb, store);

        // 1) Prove PriceData picks the OLDER 12:14:55 tick (1.0810) instead of the newer 12:15:04 tick (1.0825)!
        var hist = await priceData.FetchAsync("twelvedata", "EUR-USD", now, CancellationToken.None);
        Assert.Equal(1.0810m, hist.Spot);
        Assert.Equal(boundary.AddSeconds(-5), hist.ObservedAt);

        // 2) Prove EfMarketMakerValuationService returns Available=false with Reason="mm_model_stale_source" because ObservedAt (12:14:55) < Points[^1].At (12:15:00)!
        var svc = new EfMarketMakerValuationService(verifyDb, clock, priceData, null!, null!, null!, null!, null!);
        var preview = await svc.PreviewAsync(marketId);
        Assert.False(preview.Available);
        Assert.Equal("mm_model_stale_source", preview.Error);
    }

    // H1a: Real PostgreSQL 40P01 deadlock between Classic MM RefreshLockedAsync (holding TradingFeeRevenueId across quotes)
    // and concurrent PlaceAsync on an unrelated market M2 (locking [W_UserA, TradingFeeRevenueId] in ascending order)!
    [Fact]
    public async Task Audit_H1a_Real_Postgres_40P01_Deadlock_When_Holding_TradingFeeRevenue_Then_Locking_Lower_UserWallet()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

        Guid userWalletId = Guid.Empty;
        await using (var db = database!.CreateDbContext())
        {
            WalletAccount? w = null;
            User? u = null;
            while (w is null || w.Id.CompareTo(WalletAccount.TradingFeeRevenueId) >= 0)
            {
                u = User.RegisterExternal($"dl-{Guid.NewGuid():N}@example.test", "DL", now);
                w = WalletAccount.CreateUser(u.Id, now);
            }
            w.Credit(500_000, now);
            db.AddRange(u!, w);
            await db.SaveChangesAsync();
            userWalletId = w.Id;
        }

        Assert.True(userWalletId.CompareTo(WalletAccount.TradingFeeRevenueId) < 0);

        var tx1LockedFee = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tx2LockedUser = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(async () =>
        {
            await using var db = database.CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = {0} FOR UPDATE", WalletAccount.TradingFeeRevenueId).ToListAsync();
            tx1LockedFee.SetResult();
            await tx2LockedUser.Task;
            await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = {0} FOR UPDATE", userWalletId).ToListAsync();
            await tx.CommitAsync();
        });

        var t2 = Task.Run(async () =>
        {
            await using var db = database.CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = {0} FOR UPDATE", userWalletId).ToListAsync();
            tx2LockedUser.SetResult();
            await tx1LockedFee.Task;
            await db.WalletAccounts.FromSqlRaw("SELECT * FROM wallet_accounts WHERE \"Id\" = {0} FOR UPDATE", WalletAccount.TradingFeeRevenueId).ToListAsync();
            await tx.CommitAsync();
        });

        PostgresException? deadlock = null;
        try { await Task.WhenAll(t1, t2); }
        catch (Exception ex) when (ex.GetBaseException() is PostgresException pg && pg.SqlState == "40P01") { deadlock = pg; }

        Assert.NotNull(deadlock);
        Assert.Equal("40P01", deadlock!.SqlState);
    }

    // H1b: Real PostgreSQL 40P01 deadlock between FootballMatch CloseMarketGroupAsync (MarketLock -> football_matches)
    // and REAL EfDisputeWorkflowService.SubmitAsync (FootballMatchMarketTransactionLock: football_matches -> MarketLock)!
    [Fact]
    public async Task Audit_H1b_Real_Postgres_40P01_Deadlock_FootballClose_Vs_DisputeSubmit()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        Assert.NotNull(database);
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        Guid matchId = Guid.Empty, userId = Guid.Empty;
        Guid[] marketIds = [];
        await using (var db = database!.CreateDbContext())
        {
            var cat = Category.Create("fb-dl", "Football");
            var ev = PredictionEvent.Create(cat.Id, "fb-dl-ev", "Match", null, now);
            var league = FootballLeague.Create("soccer_epl", "EPL", "АПЛ", 0, now);
            var match = FootballMatch.Create("oddsapi", "a1b2c3d4e5f60123456789abcdef0123", league.SportKey, league.TitleEn, "Team A", "Team B", now.AddHours(1), now);
            match.AttachMarketGroup(ev.Id, FootballProbabilitySource.ConsensusOdds, now);
            var variants = new[] { FootballMatchWinner.Home, FootballMatchWinner.Draw, FootballMatchWinner.Away };
            var createdMarkets = new List<Market>();
            var createdLinks = new List<FootballMatchMarket>();
            foreach (var variant in variants)
            {
                var m = Market.Create(ev.Id, $"fb-dl-{variant.ToString().ToLowerInvariant()}", $"Team {variant}?", "Rules", MarketTemplate.FootballMatch, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
                m.ConfigureFootballMatch("oddsapi", match.ExternalEventId, now.AddHours(3));
                m.AddOutcome("yes", "Yes", 5000, 0); m.AddOutcome("no", "No", 5000, 1);
                m.Open(now.AddHours(-1));
                m.BeginClosing(now);
                createdMarkets.Add(m);
                createdLinks.Add(FootballMatchMarket.Create(match.Id, m.Id, variant, now));
            }
            var u = User.RegisterExternal($"fb-{Guid.NewGuid():N}@example.test", "FB", now);
            var w = WalletAccount.CreateUser(u.Id, now);
            db.AddRange(cat, ev, league, match, u, w);
            db.AddRange(createdMarkets);
            db.AddRange(createdLinks);
            await db.SaveChangesAsync();
            matchId = match.Id;
            marketIds = createdMarkets.Select(x => x.Id).Order().ToArray();
            userId = u.Id;
        }

        var tx1LockedMarket = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tx2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Exact lock order of EfFootballOddsAutomationService.CloseMarketGroupAsync (lines 543-564): MarketLocks -> UPDATE football_matches
        var t1 = Task.Run(async () =>
        {
            await using var db = database.CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            foreach (var id in marketIds)
            {
                await MarketTransactionLock.AcquireAsync(db, id, CancellationToken.None);
                _ = await MarketTransactionLock.LoadMarketAsync(db, id, CancellationToken.None);
            }
            tx1LockedMarket.SetResult();
            await tx2Started.Task;
            await Task.Delay(300);
            var match = await db.FootballMatches.SingleAsync(x => x.Id == matchId);
            match.MarkAwaitingScore(now);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        });

        var t2 = Task.Run(async () =>
        {
            await tx1LockedMarket.Task;
            await using var db = database.CreateDbContext();
            var disputes = new EfDisputeWorkflowService(db, new FixedTimeProvider(now));
            tx2Started.SetResult();
            try
            {
                await disputes.SubmitAsync(new SubmitMarketDisputeCommand(
                    userId, marketIds[0], Guid.NewGuid(), Guid.NewGuid(), "Dispute racing match close"));
            }
            catch (DisputeWorkflowException) { }
        });

        PostgresException? deadlock = null;
        try { await Task.WhenAll(t1, t2); }
        catch (Exception ex) when (ex.GetBaseException() is PostgresException pg && pg.SqlState == "40P01") { deadlock = pg; }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "40P01") { deadlock = pg; }

        Assert.NotNull(deadlock);
        Assert.Equal("40P01", deadlock!.SqlState);
    }

    // C9: ReferencePriceProviderRouter unconditionally exposes "mock" even when primary is Binance, and ValidateResolutionProviderIdentity accepts ("mock","mock","mock")
    [Fact]
    public async Task Audit_C9_ReferencePriceProviderRouter_Wires_Mock_Unconditionally_Even_When_Mode_Is_Binance()
    {
        var binance = new BinanceReferencePriceProvider(new HttpClient(), new HttpClient());
        var mock = new MockReferencePriceProvider();
        var router = new ReferencePriceProviderRouter(binance, binance, null!, mock);

        Assert.Equal("binance", router.Name);
        var fetched = await ((IReferencePriceProviderRouter)router).FetchFinalAsync(
            "mock", "BTC-USDT", "1h", Now.AddHours(-1), Now, CancellationToken.None);
        Assert.NotNull(fetched.Candle);
        Assert.Equal("mock", fetched.Candle!.Provider);
        var method = EfHourlyMarketAutomationService.ValidateResolutionProviderIdentity("mock", "mock", fetched.Candle.Provider);
        Assert.Equal(ResolutionMethod.MockKline, method);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
