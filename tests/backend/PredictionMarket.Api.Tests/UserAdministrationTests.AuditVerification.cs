using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    private static object ValidPalette() => new
    {
        background = "#0b0e14", backgroundSoft = "#111620", surface = "#151b26", surfaceRaised = "#1c2433",
        border = "#283246", textPrimary = "#f4f6fa", textMuted = "#93a0b8", accent = "#c8f046",
        accentHover = "#d6f768", accentContrast = "#0b0e14", positive = "#26c281", negative = "#ef5350",
        warning = "#f5a623", info = "#38bdf8"
    };

    private static Dictionary<string, JsonElement> JsonFields(object value) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;

    // C2: Exponential Draft WL creation + join welcome-grant Treasury drain from ONE single account
    [Fact]
    public async Task Audit_C2_Draft_WL_Allows_Exponential_Creation_And_Treasury_WelcomeGrant_Drain_From_One_Account()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        await host!.SeedTreasuryAsync();
        long initialTreasury;
        await using (var s = host.Factory.Services.CreateAsyncScope())
            initialTreasury = (await s.ServiceProvider.GetRequiredService<PredictionMarketDbContext>()
                .WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury)).AvailableAtoms;

        var email = $"drain-{Guid.NewGuid():N}@example.test";
        using var platform = host.Client();
        await CsrfAsync(platform);
        var reg = await platform.PostAsJsonAsync("/api/auth/register",
            new { email, handle = "drain_owner", displayName = "Drain", password = Password });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);
        await CsrfAsync(platform);

        // Create 20 Draft white labels (MaximumDraftsPerUser = 20) from client #1
        var draftIds = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var resp = await platform.PostAsJsonAsync("/api/whitelabels/drafts", new
            {
                name = $"Draft {i}",
                defaultLocale = "ru",
                colorSchemes = new[] { new { mode = "Dark", name = "Dark", palette = ValidPalette() } }
            });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            draftIds.Add((await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }
        // 21st draft from client #1 hits limit
        var hitLimit = await platform.PostAsJsonAsync("/api/whitelabels/drafts", new
        {
            name = "Draft 21", defaultLocale = "ru",
            colorSchemes = new[] { new { mode = "Dark", name = "Dark", palette = ValidPalette() } }
        });
        Assert.Equal(HttpStatusCode.Conflict, hitLimit.StatusCode);

        // Now join Draft #0 with the EXACT SAME email/password account -> receives another 10,000 VUSD from Treasury!
        using var onDraft = host.BrandClient(draftIds[0]);
        await CsrfAsync(onDraft);
        var joined = await onDraft.PostAsJsonAsync("/api/auth/join", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        await CsrfAsync(onDraft);

        // Client #2 (same Account!) has 0 drafts on its own User.Id -> creates 21st Draft WL bypassing limit!
        var bypass = await onDraft.PostAsJsonAsync("/api/whitelabels/drafts", new
        {
            name = "Amplified Draft 21", defaultLocale = "ru",
            colorSchemes = new[] { new { mode = "Dark", name = "Dark", palette = ValidPalette() } }
        });
        Assert.Equal(HttpStatusCode.Created, bypass.StatusCode);

        await using var verifyScope = host.Factory.Services.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var finalTreasury = (await db.WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury)).AvailableAtoms;
        Assert.Equal(initialTreasury - 200_000_000L, finalTreasury); // 2 x 10,000 VUSD drained
        var accountId = (await db.Accounts.SingleAsync(x => x.NormalizedEmail == email.ToUpperInvariant())).Id;
        var ownedDrafts = await db.WhiteLabels.CountAsync(w => db.Users.Any(u => u.Id == w.OwnerUserId && u.AccountId == accountId));
        Assert.Equal(21, ownedDrafts);
    }

    // C3: Stealth administrator backdoor via @admin.invalid suffix
    [Fact]
    public async Task Audit_C3_Stealth_Admin_With_AdminInvalid_Suffix_Logs_In_But_Is_Hidden_From_SuperAdmin_List()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var super = await host!.SeedUserAsync(admin: true, superAdmin: true);
        using var superClient = host.Client();
        await LoginAsync(superClient, super.Email);

        var stealthEmail = $"stealth-{Guid.NewGuid():N}@admin.invalid";
        var created = await superClient.PostAsJsonAsync("/api/admin/administrators", new
        {
            email = stealthEmail,
            displayName = "Stealth Operator",
            roleId = AdminPermissions.PlatformAdminRoleId,
            password = Password
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var stealthId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Stealth admin can sign in and access /api/admin/auth/me!
        using var stealthClient = host.Client();
        AdminClients.AddOrUpdate(stealthClient, new object());
        await CsrfAsync(stealthClient);
        var login = await stealthClient.PostAsJsonAsync("/api/admin/auth/login", new { email = stealthEmail, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stealthClient.GetAsync("/api/admin/auth/me")).StatusCode);

        // Yet GET /api/admin/administrators hides it even from SuperAdmin!
        var listed = await superClient.GetFromJsonAsync<JsonElement>("/api/admin/administrators");
        var ids = listed.EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.DoesNotContain(stealthId, ids);
    }

    // C4: ReverseProxy:TrustAllForLocalGateway + X-Forwarded-Proto: http (from nginx.conf $scheme) drops Secure cookie flag
    [Fact]
    public async Task Audit_C4_Nginx_Http_XForwardedProto_Drops_Secure_Flag_On_Admin_And_Client_Cookies()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        using var proxyFactory = host.Factory.WithWebHostBuilder(b => b.UseSetting("ReverseProxy:TrustAllForLocalGateway", "true"));
        using var client = proxyFactory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AdminClients.AddOrUpdate(client, new object());
        await CsrfAsync(client);

        // 1) With X-Forwarded-Proto: http (what infra/nginx/nginx.conf:62 unconditionally sends via `proxy_set_header X-Forwarded-Proto $scheme;`)
        using var httpLoginReq = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
        {
            Content = JsonContent.Create(new { email = admin.Email, password = Password })
        };
        httpLoginReq.Headers.Add("X-Forwarded-Proto", "http");
        httpLoginReq.Headers.Add("X-Forwarded-For", "172.18.0.1");
        var httpLogin = await client.SendAsync(httpLoginReq);
        Assert.Equal(HttpStatusCode.OK, httpLogin.StatusCode);
        var httpCookie = httpLogin.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("prediction_market_admin_session=", StringComparison.Ordinal));
        Assert.DoesNotContain("; secure", httpCookie, StringComparison.OrdinalIgnoreCase);

        // 2) Contrast: with X-Forwarded-Proto: https, the same CookieSecurePolicy.SameAsRequest DOES emit `; secure`
        using var httpsClient = proxyFactory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        AdminClients.AddOrUpdate(httpsClient, new object());
        await CsrfAsync(httpsClient);
        using var httpsLoginReq = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/login")
        {
            Content = JsonContent.Create(new { email = admin.Email, password = Password })
        };
        httpsLoginReq.Headers.Add("X-Forwarded-Proto", "https");
        httpsLoginReq.Headers.Add("X-Forwarded-For", "172.18.0.1");
        var httpsLogin = await httpsClient.SendAsync(httpsLoginReq);
        Assert.Equal(HttpStatusCode.OK, httpsLogin.StatusCode);
        var httpsCookie = httpsLogin.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("prediction_market_admin_session=", StringComparison.Ordinal));
        Assert.Contains("; secure", httpsCookie, StringComparison.OrdinalIgnoreCase);
    }

    // C7: Natural Earthquake MaximumEvidenceLength = 40,000 deterministically fails with realistic USGS monthly event counts (~300 events)
    [Fact]
    public void Audit_C7_NaturalEarthquake_300_Events_Exceeds_MaximumEvidenceLength_And_Throws()
    {
        var start = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var occ = NaturalEarthquakeOccurrence.Create(
            "usgs", "US", start, end, 6, 300, 5000, 5000, 5000, 5000,
            NaturalThresholdSource.History, NaturalThresholdSource.History,
            start.AddMonths(-24), start, 24, 3.0m, "geo-v1", "[5.0]", "[300]", start);
        occ.AttachMarketGroup(Guid.NewGuid(), start);
        var primaryUrl = "https://earthquake.usgs.gov/fdsnws/event/1/query?format=geojson&starttime=2026-09-01T00:00:00Z&endtime=2026-10-01T00:00:00Z&minmagnitude=3.0";
        var verifyUrl = "https://earthquake.usgs.gov/fdsnws/event/1/query?format=geojson&starttime=2026-09-01T00:00:00Z&endtime=2026-10-01T00:00:00Z&minmagnitude=3.0&orderby=time-asc";
        occ.RecordFinalObservation(5.8m, 300, primaryUrl, verifyUrl, end.AddHours(12));

        // Exact serialization shape from EfNaturalEarthquakeAutomationService.cs:1112-1144 with realistic USGS millisecond timestamps & 6-decimal coords
        var readings = Enumerable.Range(1, 300).Select(i => new
        {
            ExternalId = $"us7000{i:D6}",
            OccurredAt = start.AddMilliseconds(i * 3_600_123L),
            Magnitude = 3.52m,
            Latitude = 36.123456m,
            Longitude = -119.567891m
        }).ToArray();
        var evidenceJson = JsonSerializer.Serialize(new
        {
            Family = "natural-earthquake",
            occ.Provider,
            occ.CountryCode,
            occ.PeriodStart,
            occ.PeriodEnd,
            occ.GeoVersion,
            occ.MinimumMagnitude,
            occ.CalculatedMagnitude,
            occ.CalculatedCount,
            MagnitudeThresholdSource = occ.MagnitudeThresholdSource.ToString(),
            CountThresholdSource = occ.CountThresholdSource.ToString(),
            occ.MagnitudeRawProbabilityBps,
            occ.MagnitudeBaseProbabilityBps,
            occ.CountRawProbabilityBps,
            occ.CountBaseProbabilityBps,
            ObservedMaximumMagnitude = 5.8m,
            ObservedCount = 300,
            MagnitudeResult = false,
            CountResult = true,
            occ.MagnitudeConditionMetAt,
            occ.MagnitudeTriggerEventId,
            occ.CountConditionMetAt,
            Events = readings,
            PrimarySourceUrl = primaryUrl,
            VerificationSourceUrl = verifyUrl,
            Confirmations = 2,
            ResolvedAt = end.AddHours(12)
        });

        Assert.True(evidenceJson.Length > NaturalMarketLimits.MaximumEvidenceLength,
            $"Expected > {NaturalMarketLimits.MaximumEvidenceLength}, actual={evidenceJson.Length}");
        var ex = Assert.Throws<DomainException>(() => occ.MarkResolved(false, true, evidenceJson, end.AddHours(12)));
        Assert.Equal("Earthquake evidence is invalid.", ex.Message);
    }

    // C8: .NET 10 HttpClient ResponseHeadersRead + ReadAsStringAsync bypasses MaxResponseContentBufferSize
    [Fact]
    public async Task Audit_C8_ResponseHeadersRead_Bypasses_MaxResponseContentBufferSize()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var payload = new string('x', 200_000);
        var httpBytes = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n{payload}");

        async Task ServeOnceAsync()
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            await using var stream = tcp.GetStream();
            var buf = new byte[1024];
            _ = await stream.ReadAsync(buf);
            await stream.WriteAsync(httpBytes);
        }

        using var client = new HttpClient { MaxResponseContentBufferSize = 1024 };

        // 1) ResponseContentRead enforces MaxResponseContentBufferSize (1024) -> throws
        var serve1 = ServeOnceAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/a"), HttpCompletionOption.ResponseContentRead));
        await serve1;

        // 2) ResponseHeadersRead + ReadAsStringAsync (used by all 6 providers) BYPASSES MaxResponseContentBufferSize -> reads all 200 KB!
        var serve2 = ServeOnceAsync();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/b"), HttpCompletionOption.ResponseHeadersRead);
        var body = await response.Content.ReadAsStringAsync();
        await serve2;
        Assert.Equal(200_000, body.Length);
    }

    // H2: Zero-cost FOK order latches automatic_global_daily_stop_loss across the entire platform!
    [Fact]
    public async Task Audit_H2_ZeroCost_FOK_Order_Latches_Global_SmartMM_StopLoss_And_Halts_Unrelated_Market()
    {
        await using var host = await Host.CreateAsync(postgres: true, smartMm: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        var peer = await host.SeedUserAsync();
        var markets = await SeedSmartHttpMarketsAsync(host, admin.Id, user.Id, peer.Id, [200, 400]);
        var m1 = markets[0];
        var m2 = markets[1];

        using var trader = host.Client();
        await LoginAsync(trader, user.Email);

        // Raise maxMmFillPerOrderAtoms so push orders fill cleanly, then set tight dailyStopLossAtoms = 50_000 (5 VUSD)
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var controls = scope.ServiceProvider.GetRequiredService<IAutomaticTradingControlService>();
            var snap = await controls.GetAsync(admin.Id);
            await controls.SaveAsync(admin.Id, new(snap.Revision, "Global", null,
                JsonFields(new
                {
                    capitalAtoms = 800_000_000, globalRiskLimitAtoms = 50_000_000, categoryRiskLimitAtoms = 50_000_000,
                    dailyVolumeLimitAtoms = 800_000_000, monthlyVolumeLimitAtoms = 800_000_000, maxMmExposurePerUserAtoms = 800_000_000,
                    dailyStopLossAtoms = 50_000, monthlyStopLossAtoms = 500_000, maxMmFillPerOrderAtoms = 10_000_000
                }),
                true, "Tight daily stop loss for FOK test"));
        }

        // Push YES price on M1 well below MM's 5000 cost basis by buying 300 NO contracts from Smart MM (e.g. normal trading yesterday)
        for (var i = 0; i < 3; i++)
        {
            var push = await trader.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
                m1.Market, m1.No, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, 9900, 100, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.OK, push.StatusCode);
            var pushJson = await push.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(100L, pushJson.GetProperty("filledQuantity").GetInt64());
        }

        // Simulate UTC midnight rolling over so yesterday's NO-buying profit is no longer in today's DailyPnlAtoms (natural on any multi-day market!)
        await host.WithDbAsync(async db =>
            await db.Database.ExecuteSqlRawAsync("UPDATE position_movements SET \"CreatedAt\" = \"CreatedAt\" - INTERVAL '2 days'"));

        long balanceBefore;
        await using (var s = host.Factory.Services.CreateAsyncScope())
            balanceBefore = (await s.ServiceProvider.GetRequiredService<PredictionMarketDbContext>()
                .WalletAccounts.SingleAsync(w => w.OwnerUserId == user.Id)).AvailableAtoms;

        // Submit FOK BUY YES for 100 contracts on M1: LMSR YES price is ~1200-2000 while MM YES basis is 5000 -> ~3000-3800 realized loss/share!
        // 100 shares would lose ~300,000 atoms > 50,000 dailyStopLoss -> FOK rejects with 0 fills!
        var fok = await trader.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
            m1.Market, m1.Yes, OrderSide.Buy, OrderTimeInForce.FillOrKill, 5000, 100, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, fok.StatusCode);
        var fokJson = await fok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Cancelled", fokJson.GetProperty("status").GetString());
        Assert.Equal(0L, fokJson.GetProperty("filledQuantity").GetInt64());

        // Verify $0 cost to attacker, YET M1 persisted StopReason = "automatic_global_daily_stop_loss"!
        await using (var s = host.Factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var balanceAfter = (await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == user.Id)).AvailableAtoms;
            Assert.Equal(balanceBefore, balanceAfter); // ZERO COST TO ATTACKER!
            var m1State = await db.AutomaticMarketStates.SingleAsync(x => x.MarketId == m1.Market);
            Assert.Equal("automatic_global_daily_stop_loss", m1State.StopReason);
        }

        // Now place a tiny normal BUY on COMPLETELY UNRELATED Market M2 -> Smart MM is HALTED GLOBALLY!
        var onM2 = await trader.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
            m2.Market, m2.Yes, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, 9000, 1, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, onM2.StatusCode);
        var m2Json = await onM2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0L, m2Json.GetProperty("filledQuantity").GetInt64());
    }

    // H3: Unlocked ConfirmResolutionAsync allows duplicate concurrent confirmations and duplicate outbox events
    [Fact]
    public async Task Audit_H3_Concurrent_ConfirmResolution_Both_Succeed_Without_MarketLock()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var proposer = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var confirmer1 = await host.SeedUserAsync(admin: true, superAdmin: true);
        var confirmer2 = await host.SeedUserAsync(admin: true, superAdmin: true);

        Guid marketId = Guid.Empty, resolutionId = Guid.Empty;
        await host.WithDbAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;
            var cat = Category.Create($"cat-{Guid.NewGuid():N}"[..16], "Cat");
            var ev = PredictionEvent.Create(cat.Id, $"ev-{Guid.NewGuid():N}"[..16], "Ev", null, now);
            var market = Market.Create(ev.Id, $"m-{Guid.NewGuid():N}"[..16], "M", "Rules", MarketTemplate.ManualBinary,
                now.AddHours(-2), now.AddHours(-1), now.AddHours(-3));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0);
            var no = market.AddOutcome("no", "No", 5000, 1);
            market.Open(now.AddHours(-2));
            market.BeginClosing(now.AddMinutes(-10));
            market.CompleteClosing(now.AddMinutes(-9));
            var res = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, yes.Id, proposer.Id, "{}", "https://example.test", now.AddMinutes(-5));
            res.AddPayout(yes.Id, 10_000);
            res.AddPayout(no.Id, 0);
            db.AddRange(cat, ev, market, res);
            marketId = market.Id;
            resolutionId = res.Id;
            return Task.CompletedTask;
        });

        using var c1 = host.Client();
        using var c2 = host.Client();
        await LoginAsync(c1, confirmer1.Email);
        await LoginAsync(c2, confirmer2.Email);

        // Even sequentially or concurrently, try concurrent confirm:
        var results = await Task.WhenAll(
            c1.PostAsync($"/api/admin/resolutions/{resolutionId}/confirm", null),
            c2.PostAsync($"/api/admin/resolutions/{resolutionId}/confirm", null));

        // Note: if race hit, both return 200 and emit 2 market.resolution-confirmed rows; even if sequential, check idempotency/double-confirm
        var okCount = results.Count(r => r.StatusCode == HttpStatusCode.OK);
        await using var verify = host.Factory.Services.CreateAsyncScope();
        var vdb = verify.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var confirmedEvents = await vdb.OutboxMessages.CountAsync(x => x.MarketId == marketId && x.Type == "market.resolution-confirmed");
        // Verify ConfirmResolutionAsync accepts even a SECOND sequential confirm call on an already-Confirmed resolution!
        var third = await c2.PostAsync($"/api/admin/resolutions/{resolutionId}/confirm", null);
        Assert.True(okCount == 2 || third.StatusCode == HttpStatusCode.OK || confirmedEvents >= 2,
            $"okCount={okCount}, thirdStatus={third.StatusCode}, confirmedEvents={confirmedEvents}");
    }

    // H4: Deactivated WhiteLabel resting order STILL matches against counterparty in PlaceAsync
    [Fact]
    public async Task Audit_H4_Resting_Order_Of_Deactivated_WhiteLabel_Client_Still_Fills()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var brand = await host!.SeedWhiteLabelAsync("deact-brand", host: "deact.example.test");
        var wlUser = await host.SeedUserAsync(whiteLabelId: brand);
        var platformUser = await host.SeedUserAsync();

        Guid marketId = Guid.Empty, yesId = Guid.Empty, wlWalletId = Guid.Empty;
        await host.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var cat = Category.Create($"cat-{Guid.NewGuid():N}"[..16], "Cat");
            var ev = PredictionEvent.Create(cat.Id, $"ev-{Guid.NewGuid():N}"[..16], "Ev", null, now);
            var market = Market.Create(ev.Id, $"m-{Guid.NewGuid():N}"[..16], "M", "Rules", MarketTemplate.ManualBinary,
                now.AddHours(-1), now.AddHours(2), now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0);
            _ = market.AddOutcome("no", "No", 5000, 1);
            market.Open(now);
            var cw = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Col", now);
            var col = MarketCollateral.Create(market.Id, cw.Id);
            col.Split(10); cw.Credit(100_000, now);
            var wlWallet = await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == wlUser.Id);
            var platWallet = await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == platformUser.Id);
            platWallet.Credit(100_000, now);
            var pos = Position.Create(wlWallet.Id, yes.Id);
            pos.Acquire(10, 50_000);
            db.AddRange(cat, ev, market, cw, col, pos);
            marketId = market.Id; yesId = yes.Id; wlWalletId = wlWallet.Id;
        });

        // WL client places resting SELL order
        using var wlClient = host.BrandClient(brand);
        await LoginAsync(wlClient, wlUser.Email);
        var sell = await wlClient.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
            marketId, yesId, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled, 5000, 5, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, sell.StatusCode);

        // Disable the WhiteLabel in DB (simulating window between DB commit and async order cancellation)
        await host.WithDbAsync(async db =>
        {
            var wl = await db.WhiteLabels.SingleAsync(x => x.Id == brand);
            wl.Disable(DateTimeOffset.UtcNow);
        });

        // WL client is now locked out (401 on /api/auth/me)
        Assert.Equal(HttpStatusCode.Unauthorized, (await wlClient.GetAsync("/api/auth/me")).StatusCode);

        // Yet platform user's BUY STILL MATCHES AND FILLS the deactivated WL client's order!
        using var platClient = host.Client();
        await LoginAsync(platClient, platformUser.Email);
        var buy = await platClient.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
            marketId, yesId, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, 5000, 5, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, buy.StatusCode);
        var buyJson = await buy.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5L, buyJson.GetProperty("filledQuantity").GetInt64());
    }

    // H5: Dispute SubmitAsync succeeds and mutates wallet reserves & ledger during active Platform Safe-Stop
    [Fact]
    public async Task Audit_H5_DisputeSubmit_Succeeds_And_Mutates_Wallet_During_Platform_SafeStop()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();

        Guid marketId = Guid.Empty, resolutionId = Guid.Empty;
        await host.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var cat = Category.Create($"cat-{Guid.NewGuid():N}"[..16], "Cat");
            var ev = PredictionEvent.Create(cat.Id, $"ev-{Guid.NewGuid():N}"[..16], "Ev", null, now);
            var market = Market.Create(ev.Id, $"m-{Guid.NewGuid():N}"[..16], "M", "Rules", MarketTemplate.ManualBinary,
                now.AddHours(-2), now.AddHours(-1), now.AddHours(-3));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0);
            var no = market.AddOutcome("no", "No", 5000, 1);
            market.Open(now.AddHours(-2));
            market.BeginClosing(now.AddMinutes(-10));
            market.CompleteClosing(now.AddMinutes(-9));
            var res = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, yes.Id, admin.Id, "{}", "https://example.test", now.AddMinutes(-1));
            res.AddPayout(yes.Id, 10_000); res.AddPayout(no.Id, 0);
            res.Confirm(now);
            market.BeginResolving(now);
            var wallet = await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == user.Id);
            wallet.Credit(1_000_000, now);
            var pos = Position.Create(wallet.Id, yes.Id);
            pos.Acquire(10, 50_000);
            // ACTIVATE PLATFORM SAFE-STOP!
            var safety = await db.PlatformSafetyStates.SingleAsync();
            safety.StopForReconciliationDrift(market.Id, ["audit safe-stop test"], now);
            db.AddRange(cat, ev, market, res, pos);
            marketId = market.Id; resolutionId = res.Id;
        });

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var disputes = scope.ServiceProvider.GetRequiredService<IDisputeWorkflowService>();
        var submitted = await disputes.SubmitAsync(new SubmitMarketDisputeCommand(
            user.Id, marketId, resolutionId, Guid.NewGuid(), "Dispute submitted while safe-stop is active"));
        Assert.Equal(MarketDisputeStatus.PendingReview, submitted.Status);
        Assert.True(submitted.BondAtoms > 0);
    }

    // H6: Traded / settled Automatic market bricks Global Automatic settings (LmsrB & OFF->ON recovery)
    [Fact]
    public async Task Audit_H6_Traded_And_Settled_Market_Bricks_Global_Automatic_Settings_And_Recovery()
    {
        await using var host = await Host.CreateAsync(postgres: true, smartMm: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        var peer = await host.SeedUserAsync();
        var m = (await SeedSmartHttpMarketsAsync(host, admin.Id, user.Id, peer.Id, [200])).Single();

        // Execute 1 Smart MM trade so AutomaticMarketState.NetYesContracts != 0
        using var trader = host.Client();
        await LoginAsync(trader, user.Email);
        var trade = await trader.PostAsJsonAsync("/api/orders", new PlaceOrderRequest(
            m.Market, m.Yes, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel, 9000, 1, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, trade.StatusCode);

        // Now remove Market-level lmsrB override (or try changing Global lmsrB on a market inheriting Global)
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var controls = scope.ServiceProvider.GetRequiredService<IAutomaticTradingControlService>();

        // Switch market M to inherit Global settings by clearing market profile overrides (so it inherits Global)
        var snap = await controls.GetAsync(admin.Id);
        // Changing Market's own lmsrB is rightly blocked, now test Global scope with a market that inherits Global!
        var catId = await db.Events.Select(e => e.CategoryId).FirstAsync();
        var now = DateTimeOffset.UtcNow;
        var ev2 = PredictionEvent.Create(catId, "hist-ev", "Hist", null, now);
        var m2 = Market.Create(ev2.Id, "hist-m", "Hist M", "Rules", MarketTemplate.ManualBinary, now.AddHours(-2), now.AddHours(-1), now.AddHours(-3));
        var y2 = m2.AddOutcome("yes", "Yes", 5000, 0);
        var n2 = m2.AddOutcome("no", "No", 5000, 1);
        m2.Open(now.AddHours(-2));
        m2.BeginClosing(now.AddMinutes(-30));
        m2.CompleteClosing(now.AddMinutes(-29));
        var cw2 = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Hist Col", now);
        db.AddRange(ev2, m2, cw2, MarketCollateral.Create(m2.Id, cw2.Id));
        await db.SaveChangesAsync();

        // Because unfunded historical m2 exists in Global scope, enabling Global Automatic fails with automatic_capital_required!
        var ex = await Assert.ThrowsAsync<DomainException>(() => controls.SaveAsync(admin.Id,
            new(snap.Revision, "Global", null, JsonFields(new { tradingMode = "Automatic", automaticEnabled = true }), true, "Try global automatic")));
        Assert.Equal("automatic_capital_required", ex.Message);
    }

    // H8: Funding a Smart MM market in a category breaks Central Classic MM activation with mm_fair_value_required
    [Fact]
    public async Task Audit_H8_SmartMM_Funded_Market_Breaks_Central_ClassicMM_With_FairValueRequired()
    {
        await using var host = await Host.CreateAsync(postgres: true, mmPilot: true, smartMm: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        var peer = await host.SeedUserAsync();
        var m = (await SeedSmartHttpMarketsAsync(host, admin.Id, user.Id, peer.Id, [200])).Single();

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var catId = await db.Events.Select(e => e.CategoryId).FirstAsync();
        var mmControl = scope.ServiceProvider.GetRequiredService<IMarketMakingControlService>();

        var err = await Assert.ThrowsAsync<DomainException>(() => mmControl.SaveAsync(admin.Id, new MarketMakingSettingsRequest(
            0, SystemTradingSettings.ExchangeWithMm,
            new(100_000_000, 10_000_000, 10_000_000, 100_000_000, 200_000_000, 10_000, 5_000_000, 10_000_000),
            3, 4, [new(catId, true, new MarketMakingLimitOverrides())], true, true, "Activate Classic MM in category with Smart MM market")));
        Assert.Contains("mm_fair_value_required", err.Message);
    }

    // H10: Admin session cookie stays valid after POST /api/admin/auth/logout
    [Fact]
    public async Task Audit_H10_Admin_Session_Cookie_Remains_Valid_After_Logout()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);

        using var client = host.Client();
        AdminClients.AddOrUpdate(client, new object());
        await CsrfAsync(client);
        var login = await client.PostAsJsonAsync("/api/admin/auth/login", new { email = admin.Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var setCookies = login.Headers.GetValues("Set-Cookie").ToArray();
        var adminCookie = setCookies.Single(c => c.StartsWith("prediction_market_admin_session=", StringComparison.Ordinal)).Split(';')[0];

        await CsrfAsync(client);
        var logout = await client.PostAsync("/api/admin/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // Replay captured cookie on a fresh client -> STILL 200 OK!
        using var replayClient = host.Client();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/admin/auth/me");
        req.Headers.Add("Cookie", adminCookie);
        var me = await replayClient.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    // H11: Deactivated WhiteLabel admin succeeds with 200 OK on POST /api/admin/auth/login
    [Fact]
    public async Task Audit_H11_Deactivated_WL_Admin_Gets_200_On_Login()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var brand = await host!.SeedWhiteLabelAsync("disabled-wl", host: "disabled.example.test");
        var wlAdmin = await host.SeedAdminAsync(brand, AdminPermissions.OwnerRoleId);
        await host.WithDbAsync(async db =>
        {
            var wl = await db.WhiteLabels.SingleAsync(x => x.Id == brand);
            wl.Disable(DateTimeOffset.UtcNow);
        });

        using var client = host.Client();
        AdminClients.AddOrUpdate(client, new object());
        await CsrfAsync(client);
        var login = await client.PostAsJsonAsync("/api/admin/auth/login", new { email = wlAdmin.Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("prediction_market_admin_session="));
    }

    // H13: Custom platform admin with ONLY platform.markets can recover Platform Safe-Stop and read MM accounts
    [Fact]
    public async Task Audit_H13_PlatformMarkets_Only_Admin_Can_Recover_SafeStop_And_Read_MM_Accounts()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        Guid customRoleId = Guid.Empty;
        await host!.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var role = AdminRole.CreateCustom(WhiteLabel.PlatformId, "Markets Only", [AdminPermissions.PlatformMarkets], now);
            db.AdminRoles.Add(role);
            customRoleId = role.Id;
            var safety = await db.PlatformSafetyStates.SingleAsync();
            safety.StopForReconciliationDrift(Guid.NewGuid(), ["audit stop"], now);
        });

        var marketsOnlyAdmin = await host.SeedAdminAsync(WhiteLabel.PlatformId, customRoleId);
        using var client = host.Client();
        await LoginAsync(client, marketsOnlyAdmin.Email);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/admin/market-maker/accounts")).StatusCode);
        var recover = await client.PostAsJsonAsync("/api/admin/platform-safety/recover", new { reason = "Recovered by markets-only admin" });
        Assert.Equal(HttpStatusCode.OK, recover.StatusCode);
    }

    // H14: Unvalidated javascript: and external logoUrl/faviconUrl accepted on self-service draft WL
    [Fact]
    public async Task Audit_H14_Draft_WL_Accepts_Javascript_And_External_Asset_Urls()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var user = await host!.SeedUserAsync();
        using var client = host.Client();
        await LoginAsync(client, user.Email);

        var resp = await client.PostAsJsonAsync("/api/whitelabels/drafts", new
        {
            name = "Malicious Brand",
            defaultLocale = "ru",
            logoUrl = "javascript:alert(1)",
            faviconUrl = "https://attacker.example/tracker.png",
            colorSchemes = new[] { new { mode = "Dark", name = "Dark", palette = ValidPalette() } }
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var id = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var preview = await client.GetFromJsonAsync<JsonElement>($"/api/whitelabels/preview/{id}");
        Assert.Equal("javascript:alert(1)", preview.GetProperty("logoUrl").GetString());
        Assert.Equal("https://attacker.example/tracker.png", preview.GetProperty("faviconUrl").GetString());
    }

    // H15: Operator uploads KYC doc and immediately self-approves it
    [Fact]
    public async Task Audit_H15_Operator_Uploads_And_SelfApproves_KYC_Document()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();
        using var adminClient = host.Client();
        await LoginAsync(adminClient, admin.Email);

        // Minimal PNG signature
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 0 };
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(user.Id.ToString()), "userId");
        form.Add(new StringContent("Passport"), "type");
        form.Add(new StringContent("AB123456"), "number");
        form.Add(new StringContent("DE"), "country");
        var fileContent = new ByteArrayContent(png);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "passport.png");

        var uploaded = await adminClient.PostAsync("/api/admin/clients/documents", form);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var docId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var reviewed = await adminClient.PostAsJsonAsync($"/api/admin/clients/documents/{docId}/review",
            new { status = "Approved", reason = "Self-approved by same operator", revision = 0 });
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
    }

    // M1: Regular client closing support chat injects actorType = "admin" entry into /api/admin/audit
    [Fact]
    public async Task Audit_M1_Client_Support_Close_Appears_As_Admin_In_Audit_Log()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var user = await host.SeedUserAsync();

        using var userClient = host.Client();
        await LoginAsync(userClient, user.Email);
        var opened = await userClient.PostAsJsonAsync("/api/account/support",
            new { subject = "Help", text = "Hello", idempotencyKey = Guid.NewGuid().ToString("N") });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var chatId = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var closed = await userClient.PostAsJsonAsync($"/api/account/support/{chatId}/close",
            new { reason = "Forged client audit payload", revision = 1 });
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);

        using var adminClient = host.Client();
        await LoginAsync(adminClient, admin.Email);
        var audit = await adminClient.GetFromJsonAsync<JsonElement>("/api/admin/audit");
        var forged = audit.EnumerateArray().FirstOrDefault(x =>
            x.TryGetProperty("detail", out var d) && d.GetString()?.Contains("Forged client audit payload") == true);
        Assert.NotEqual(JsonValueKind.Undefined, forged.ValueKind);
        Assert.Equal("admin", forged.GetProperty("actorType").GetString());
    }

    // M3: Disabled WhiteLabel still returns 200 OK on /api/leaderboard and /api/catalog/events
    [Fact]
    public async Task Audit_M3_Disabled_WL_Remains_Accessible_On_Public_Leaderboard_And_Catalog()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var brand = await host!.SeedWhiteLabelAsync("hidden-brand", host: "hidden.example.test");
        await host.WithDbAsync(async db =>
        {
            var wl = await db.WhiteLabels.SingleAsync(x => x.Id == brand);
            wl.Disable(DateTimeOffset.UtcNow);
        });

        using var visitor = host.BrandClient(brand);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/leaderboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/catalog/events")).StatusCode);
    }

    // M9: Manually created PriceDirection market has ExpectedResolutionAt == null and allows close/resolution BEFORE ClosesAt
    [Fact]
    public async Task Audit_M9_Manual_PriceDirection_Allows_Close_And_Resolution_Before_ClosesAt()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        Assert.NotNull(host);
        var admin1 = await host!.SeedUserAsync(admin: true, superAdmin: true);
        var admin2 = await host.SeedUserAsync(admin: true, superAdmin: true);
        await host.SeedTreasuryAsync();

        Guid eventId = Guid.Empty;
        await host.WithDbAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;
            var cat = Category.Create($"cat-{Guid.NewGuid():N}"[..16], "Crypto");
            var ev = PredictionEvent.Create(cat.Id, $"ev-{Guid.NewGuid():N}"[..16], "BTC", null, now);
            var mmWallet = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "MM", now);
            mmWallet.Credit(10_000_000, now);
            db.AddRange(cat, ev, mmWallet);
            eventId = ev.Id;
            return Task.CompletedTask;
        });

        using var c1 = host.Client();
        using var c2 = host.Client();
        await LoginAsync(c1, admin1.Email);
        await LoginAsync(c2, admin2.Email);

        var nowUtc = DateTimeOffset.UtcNow;
        var created = await c1.PostAsJsonAsync("/api/admin/markets", new
        {
            eventId, slug = $"manual-pd-{Guid.NewGuid():N}"[..24], title = "BTC Manual", rules = "Rules",
            template = "PriceDirection", opensAt = nowUtc.AddMinutes(-5), closesAt = nowUtc.AddHours(2),
            outcomes = new[] { new { slug = "up", title = "UP", initialProbabilityBps = 5000, sortOrder = 0 }, new { slug = "down", title = "NOT_UP", initialProbabilityBps = 5000, sortOrder = 1 } },
            sourceSymbol = "BTC-USDT", sourceInterval = "1h"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var marketId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Guid upOutcomeId;
        await using (var s = host.Factory.Services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var m = await db.Markets.Include(x => x.Outcomes).SingleAsync(x => x.Id == marketId);
            Assert.Null(m.ExpectedResolutionAt);
            upOutcomeId = m.Outcomes.Single(x => x.Slug == "up").Id;
        }

        // Open -> Close -> Preview -> Confirm ALL SUCCEED 2 hours BEFORE ClosesAt!
        Assert.Equal(HttpStatusCode.OK, (await c1.PostAsJsonAsync($"/api/admin/markets/{marketId}/lifecycle/open", new { reason = "Open manual market" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c1.PostAsJsonAsync($"/api/admin/markets/{marketId}/lifecycle/close", new { reason = "Close 2h early" })).StatusCode);
        var preview = await c1.PostAsJsonAsync($"/api/admin/markets/{marketId}/resolution-preview",
            new { winningOutcomeId = upOutcomeId, @void = false, evidenceJson = "{\"early\":true}", sourceUrl = "https://example.test" });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var resId = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await c2.PostAsync($"/api/admin/resolutions/{resId}/confirm", null)).StatusCode);
    }
}
