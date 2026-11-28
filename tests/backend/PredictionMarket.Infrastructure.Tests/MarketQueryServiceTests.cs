using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketQueryServiceTests
{
    [Fact]
    public async Task Public_simple_fee_preview_matches_market_policy_and_does_not_persist_a_profile_on_read()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"simple-fee-query-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
        var category = Category.Create("simple-fees", "Simple fees");
        var occurrence = PredictionEvent.Create(category.Id, "simple-fees", "Simple fees", null, now);
        var market = Market.Create(occurrence.Id, "simple-fees", "Simple fees", "Rules", MarketTemplate.ManualBinary,
            now.AddHours(1), now.AddHours(2), now);
        var yes = market.AddOutcome("yes", "Yes", 5000, 0);
        var no = market.AddOutcome("no", "No", 5000, 1); market.Schedule(now);
        var global = AutomaticTradingProfile.Create("Global", null);
        global.Update("{\"tradingFeeRate\":0.03}", 7, now);
        var policy = AutomaticTradingProfile.Create("Market", market.Id);
        policy.Update("{\"tradingMode\":\"Automatic\",\"automaticEnabled\":true,\"maximumOrderAtoms\":10000000,\"priceTickAtoms\":100}", 7, now);
        var state = AutomaticMarketState.Create(market.Id, yes.Id, no.Id, 200, 5000, now);
        state.Apply(yes.Id, OrderSide.Buy, 10, now.AddMinutes(1));
        db.AddRange(category, occurrence, market, global, policy, state); await db.SaveChangesAsync();
        Assert.Null((await new EfMarketQueryService(db).GetMarketAsync(market.Id))!.SmartMmQuote);
        var runtime = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["AutomaticMarketMaking:Enabled"] = "true" }).Build();
        var detail = await new EfMarketQueryService(db, configuration: runtime).GetMarketAsync(market.Id);
        Assert.NotNull(detail);
        Assert.Equal("Automatic", detail.TradingMode);
        Assert.Equal(10_000_000, detail.MaximumOrderAtoms);
        Assert.Equal(100, detail.PriceTickAtoms);
        Assert.Equal("ExecutedNotional", detail.TradingFees!.FeeModel);
        Assert.Equal(.03m, detail.TradingFees.TradingFeeRate);
        Assert.Equal(TradingFeeProfile.ForExecutedNotional(market.Id, 7, .03m).Id, detail.TradingFees.ProfileId);
        Assert.Empty(await db.TradingFeeProfiles.Where(x => x.MarketId == market.Id).ToArrayAsync());
        Assert.NotNull(detail.SmartMmQuote);
        Assert.True(detail.SmartMmQuote.YesMarginalPriceAtoms > 5000);
        Assert.Equal(10000, detail.SmartMmQuote.YesMarginalPriceAtoms + detail.SmartMmQuote.NoMarginalPriceAtoms);
        Assert.Equal(now.AddMinutes(1), detail.SmartMmQuote.UpdatedAt);
        Assert.All(detail.Outcomes, x => { Assert.Null(x.BestBidAtoms); Assert.Null(x.BestAskAtoms); Assert.Null(x.LastPriceAtoms); });
        policy.Update("{\"tradingMode\":\"P2POnly\"}", 8, now.AddMinutes(2)); await db.SaveChangesAsync();
        Assert.Null((await new EfMarketQueryService(db).GetMarketAsync(market.Id))!.SmartMmQuote);
    }

    [Fact]
    public async Task Duplicate_public_slugs_are_rejected_while_guid_lookups_remain_exact()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-canonical-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        var first = Market.Create(Guid.NewGuid(), "shared-slug", "First market", "First rules", MarketTemplate.ManualBinary,
            now.AddHours(1), now.AddHours(2), now);
        first.AddOutcome("yes", "Yes", 5_000, 0); first.AddOutcome("no", "No", 5_000, 1); first.Schedule(now);
        var second = Market.Create(Guid.NewGuid(), "shared-slug", "Second market", "Second rules", MarketTemplate.ManualBinary,
            now.AddHours(1), now.AddHours(2), now.AddMinutes(1));
        second.AddOutcome("yes", "Yes", 5_000, 0); second.AddOutcome("no", "No", 5_000, 1); second.Schedule(now);
        db.Markets.AddRange(first, second);
        await db.SaveChangesAsync();
        var queries = new EfMarketQueryService(db);

        var ambiguous = await queries.GetMarketBySlugAsync("shared-slug");
        var exactFirst = await queries.GetMarketAsync(first.Id);
        var exactSecond = await queries.GetMarketAsync(second.Id);

        Assert.Null(ambiguous);
        Assert.Equal(first.Id, exactFirst?.Id);
        Assert.Equal("First market", exactFirst?.Title);
        Assert.Equal(second.Id, exactSecond?.Id);
        Assert.Equal("Second market", exactSecond?.Title);
    }

    [Fact]
    public async Task Public_queries_hide_drafts_keep_all_active_markets_and_slug_lookup_is_not_limited_by_recent_terminal_page()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-query-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var eventId = Guid.NewGuid();
        var baseTime = new DateTimeOffset(2026, 8, 10, 10, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 101; index++)
        {
            var createdAt = baseTime.AddSeconds(index);
            var market = Market.Create(eventId, $"scheduled-{index}", $"Scheduled {index}", $"Rules {index}", MarketTemplate.ManualBinary,
                baseTime.AddDays(1), baseTime.AddDays(2), createdAt);
            market.AddOutcome("yes", "Yes", 5_000, 0); market.AddOutcome("no", "No", 5_000, 1); market.Schedule(createdAt);
            db.Markets.Add(market);
        }
        var draft = Market.Create(eventId, "private-draft", "Private draft", "Secret rules", MarketTemplate.ManualBinary,
            baseTime.AddDays(1), baseTime.AddDays(2), baseTime);
        draft.AddOutcome("yes", "Yes", 5_000, 0); draft.AddOutcome("no", "No", 5_000, 1); db.Markets.Add(draft);
        await db.SaveChangesAsync();
        var queries = new EfMarketQueryService(db);

        var list = await queries.GetMarketsAsync();
        var outsideFirstPage = await queries.GetMarketBySlugAsync("scheduled-0");
        var hiddenDraftById = await queries.GetMarketAsync(draft.Id);
        var hiddenDraftBySlug = await queries.GetMarketBySlugAsync(draft.Slug);

        Assert.Equal(101, list.Count);
        Assert.All(list, market => Assert.NotEqual(MarketStatus.Draft, market.Status));
        Assert.Contains(list, market => market.Status == MarketStatus.Scheduled);
        Assert.Contains(list, market => market.Slug == "scheduled-0");
        Assert.NotNull(outsideFirstPage);
        Assert.Equal("Rules 0", outsideFirstPage!.Rules);
        Assert.Equal(MarketTemplate.ManualBinary, outsideFirstPage.Template);
        Assert.Equal(2, outsideFirstPage.Outcomes.Count);
        Assert.Equal("yes", outsideFirstPage.Outcomes[0].Slug);
        Assert.Equal(0, outsideFirstPage.VolumeAtoms);
        Assert.Equal(0, outsideFirstPage.TraderCount);
        Assert.Equal(0, outsideFirstPage.LiquidityAtoms);
        Assert.Empty(outsideFirstPage.RecentTrades);
        Assert.Null(outsideFirstPage.Resolution);
        Assert.Null(hiddenDraftById);
        Assert.Null(hiddenDraftBySlug);
    }

    [Fact]
    public async Task Detail_aggregates_live_depth_volume_unique_traders_and_recent_trade_quantity()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-stats-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "stats-market", "Stats market", "Public rules", MarketTemplate.ManualBinary,
            now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var sellerUser = User.RegisterExternal("seller@example.test", "Seller", now);
        var buyerUser = User.RegisterExternal("buyer@example.test", "Buyer", now);
        db.Users.AddRange(sellerUser, buyerUser);
        var seller = WalletAccount.CreateUser(sellerUser.Id, now);
        var buyer = WalletAccount.CreateUser(buyerUser.Id, now);
        var sell = Order.Create(seller.Id, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 4_000, 3, Guid.NewGuid(), 1, now);
        var buy = Order.Create(buyer.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
            OrderSource.Limit, 5_000, 3, Guid.NewGuid(), 2, now);
        var fill = Fill.Create(sell, buy, 2, now.AddSeconds(1));
        sell.ApplyFill(2, now.AddSeconds(1));
        buy.ApplyFill(2, now.AddSeconds(1));
        db.Markets.Add(market);
        db.WalletAccounts.AddRange(seller, buyer);
        db.Orders.AddRange(sell, buy);
        db.Fills.Add(fill);
        await db.SaveChangesAsync();

        var detail = await new EfMarketQueryService(db).GetMarketAsync(market.Id);

        Assert.NotNull(detail);
        Assert.Equal(8_000, detail!.VolumeAtoms);
        Assert.Equal(2, detail.TraderCount);
        Assert.Equal(9_000, detail.LiquidityAtoms);
        var recent = Assert.Single(detail.RecentTrades);
        Assert.Equal(2, recent.Quantity);
        Assert.Equal(4_000, recent.PriceAtoms);
        Assert.Equal(5_000, detail.Outcomes[0].BestBidAtoms);
        Assert.Equal(4_000, detail.Outcomes[0].BestAskAtoms);
        Assert.Equal(4_000, detail.Outcomes[0].LastPriceAtoms);
        var policy = AutomaticTradingProfile.Create("Market", market.Id);
        policy.Update("""{"tradingMode":"P2POnly","p2pEnabled":false}""", 1, now);
        db.Add(policy);
        await db.SaveChangesAsync();
        var disabled = (await new EfMarketQueryService(db).GetMarketAsync(market.Id))!;
        Assert.Equal(0, disabled.LiquidityAtoms);
        Assert.All(disabled.Outcomes, outcome => { Assert.Null(outcome.BestBidAtoms); Assert.Null(outcome.BestAskAtoms); });
        Assert.Equal(detail.VolumeAtoms, disabled.VolumeAtoms);
        policy.Update("""{"tradingMode":"P2POnly","p2pEnabled":true}""", 2, now);
        buyerUser.Account!.Block(now);
        await db.SaveChangesAsync();
        var afterBlock = await new EfMarketQueryService(db).GetMarketAsync(market.Id);
        Assert.Equal(4_000, afterBlock!.LiquidityAtoms);
        Assert.Null(afterBlock.Outcomes[0].BestBidAtoms);
        Assert.Null(afterBlock.Outcomes[1].BestAskAtoms);
        Assert.Equal(8_000, afterBlock.VolumeAtoms);
    }

    [Fact]
    public async Task Participant_count_includes_open_human_orders_once_and_excludes_system_accounts()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-participants-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "participant-market", "Participant market", "Public rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        var no = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now);
        var userWallet = WalletAccount.CreateUser(Guid.NewGuid(), now);
        var systemWallet = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", now);
        var firstUserOrder = Order.Create(userWallet.Id, market.Id, yes.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_800, 2, Guid.NewGuid(), 1, now);
        var secondUserOrder = Order.Create(userWallet.Id, market.Id, no.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_200, 2, Guid.NewGuid(), 2, now);
        var systemOrder = Order.Create(systemWallet.Id, market.Id, yes.Id, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.MarketMaker, 5_500, 10, Guid.NewGuid(), 3, now);
        db.Markets.Add(market);
        db.WalletAccounts.AddRange(userWallet, systemWallet);
        db.Orders.AddRange(firstUserOrder, secondUserOrder, systemOrder);
        await db.SaveChangesAsync();

        var detail = await new EfMarketQueryService(db).GetMarketAsync(market.Id);

        Assert.NotNull(detail);
        Assert.Equal(1, detail!.TraderCount);
        Assert.Equal(0, detail.VolumeAtoms);
        Assert.Empty(detail.RecentTrades);
    }

    [Fact]
    public async Task Detail_exposes_resolution_evidence_and_payouts_in_outcome_order()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-resolution-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var market = Market.Create(Guid.NewGuid(), "resolved-market", "Resolved market", "Public resolution rules",
            MarketTemplate.MutuallyExclusive, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var first = market.AddOutcome("first", "First", 4_000, 0);
        var second = market.AddOutcome("second", "Second", 3_500, 1);
        var winner = market.AddOutcome("winner", "Winner", 2_500, 2);
        market.Open(now);
        market.BeginClosing(now);
        market.CompleteClosing(now);
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, winner.Id, Guid.NewGuid(),
            "{\"source\":\"official-result\",\"observation\":\"verified\"}", "https://example.test/results/42", now.AddMinutes(1));
        // Persist out of outcome order to verify that the public payout vector remains deterministic.
        resolution.AddPayout(winner.Id, MarketConstants.PayoutAtoms);
        resolution.AddPayout(first.Id, 0);
        resolution.AddPayout(second.Id, 0);
        db.Markets.Add(market);
        db.MarketResolutions.Add(resolution);
        await db.SaveChangesAsync();

        var detail = await new EfMarketQueryService(db).GetMarketAsync(market.Id);

        Assert.NotNull(detail);
        var publicResolution = Assert.IsType<MarketResolutionDto>(detail!.Resolution);
        Assert.Equal(ResolutionMethod.Manual, publicResolution.Method);
        Assert.Equal(ResolutionStatus.Proposed, publicResolution.Status);
        Assert.Equal(winner.Id, publicResolution.WinningOutcomeId);
        Assert.Equal("{\"source\":\"official-result\",\"observation\":\"verified\"}", publicResolution.EvidenceJson);
        Assert.Equal("https://example.test/results/42", publicResolution.SourceUrl);
        Assert.Equal(now.AddMinutes(1), publicResolution.ProposedAt);
        Assert.Null(publicResolution.ConfirmedAt);
        Assert.Equal([first.Id, second.Id, winner.Id], publicResolution.Payouts.Select(x => x.OutcomeId));
        Assert.Equal([0, 0, MarketConstants.PayoutAtoms], publicResolution.Payouts.Select(x => x.PayoutAtoms));
    }

    [Fact]
    public async Task Detail_exposes_latest_confirmed_void_correction_without_the_baseline_winner()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-correction-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var now = new DateTimeOffset(2026, 8, 12, 16, 0, 0, TimeSpan.Zero);
        var proposer = Guid.NewGuid();
        var confirmer = Guid.NewGuid();
        var market = Market.Create(Guid.NewGuid(), "corrected-market", "Corrected market", "Public correction rules",
            MarketTemplate.ManualBinary, now.AddHours(-3), now.AddHours(-2), now.AddHours(-4));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        var no = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddHours(-3));
        market.BeginClosing(now.AddHours(-2));
        market.CompleteClosing(now.AddHours(-2));
        var baseline = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, yes.Id, proposer,
            "{\"source\":\"baseline\"}", "https://example.test/baseline", now.AddMinutes(-20));
        baseline.AddPayout(yes.Id, MarketConstants.PayoutAtoms);
        baseline.AddPayout(no.Id, 0);
        baseline.Confirm(now.AddMinutes(-19));
        market.BeginResolving(now.AddMinutes(-19));
        var incident = ResolutionIncident.OpenManually(
            market.Id, baseline.Id, proposer, "Official source can no longer determine the result", now.AddMinutes(-10));
        var correction = ResolutionCorrection.Propose(
            market.Id, baseline.Id, null, incident.Id, 2, ResolutionCorrectionKind.Correction,
            ResolutionMethod.Void, null, proposer, "Official source can no longer determine the result",
            "{\"source\":\"correction\"}", null, now.AddMinutes(-9));
        correction.AddPayout(yes.Id, 5_000);
        correction.AddPayout(no.Id, 5_000);
        correction.Confirm(confirmer, now.AddMinutes(-8));
        incident.Resolve(correction.Id, now.AddMinutes(-8));
        db.AddRange(market, baseline, incident, correction);
        await db.SaveChangesAsync();

        var detail = await new EfMarketQueryService(db).GetMarketAsync(market.Id);

        var publicResolution = Assert.IsType<MarketResolutionDto>(detail!.Resolution);
        Assert.Equal(correction.Id, publicResolution.Id);
        Assert.Equal(2, publicResolution.RevisionNumber);
        Assert.Equal(ResolutionCorrectionKind.Correction, publicResolution.CorrectionKind);
        Assert.Equal(ResolutionMethod.Void, publicResolution.Method);
        Assert.Null(publicResolution.WinningOutcomeId);
        Assert.Null(publicResolution.SourceUrl);
        Assert.Equal("{\"source\":\"correction\"}", publicResolution.EvidenceJson);
        Assert.Equal([5_000, 5_000], publicResolution.Payouts.Select(x => x.PayoutAtoms));
    }

    [Fact]
    public async Task Summaries_report_traded_price_change_since_the_period_start_and_volume_of_the_last_24_hours()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"market-price-change-{Guid.NewGuid():N}").Options;
        await using var db = new PredictionMarketDbContext(options);
        var readAt = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        var dayAgo = readAt.AddHours(-24);

        // A market older than a day: the period starts 24 hours before the read.
        var daily = Market.Create(Guid.NewGuid(), "daily-change", "Daily change", "Rules", MarketTemplate.ManualBinary,
            readAt.AddHours(-30), readAt.AddHours(10), readAt.AddHours(-31));
        var dailyYes = daily.AddOutcome("yes", "Yes", 5_000, 0);
        var dailyNo = daily.AddOutcome("no", "No", 5_000, 1);
        daily.Open(readAt.AddHours(-30));
        // A market opened 30 minutes ago: the period starts at OpensAt and the reference is the initial probability.
        var hourly = Market.Create(Guid.NewGuid(), "hourly-change", "Hourly change", "Rules", MarketTemplate.ManualBinary,
            readAt.AddMinutes(-30), readAt.AddMinutes(30), readAt.AddMinutes(-31));
        var hourlyYes = hourly.AddOutcome("yes", "Yes", 5_000, 0);
        var hourlyNo = hourly.AddOutcome("no", "No", 5_000, 1);
        hourly.Open(readAt.AddMinutes(-30));
        // A scheduled market has no period yet.
        var scheduled = Market.Create(Guid.NewGuid(), "scheduled-change", "Scheduled change", "Rules", MarketTemplate.ManualBinary,
            readAt.AddHours(1), readAt.AddHours(2), readAt);
        scheduled.AddOutcome("yes", "Yes", 5_000, 0); scheduled.AddOutcome("no", "No", 5_000, 1); scheduled.Schedule(readAt);

        var sequence = 0;
        Fill[] CompleteSet(Market market, Outcome yes, Outcome no, int yesPrice, long quantity, DateTimeOffset at)
        {
            var maker = Order.Create(Guid.NewGuid(), market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
                OrderSource.Limit, yesPrice, quantity, Guid.NewGuid(), ++sequence, at);
            var taker = Order.Create(Guid.NewGuid(), market.Id, no.Id, OrderSide.Buy, OrderTimeInForce.ImmediateOrCancel,
                OrderSource.Quick, MarketConstants.PayoutAtoms - yesPrice, quantity, Guid.NewGuid(), ++sequence, at);
            var group = Guid.NewGuid();
            db.Orders.AddRange(maker, taker);
            return
            [
                Fill.CreateCompleteSet(maker, taker, maker, yesPrice, quantity, at, 0, group),
                Fill.CreateCompleteSet(maker, taker, taker, MarketConstants.PayoutAtoms - yesPrice, quantity, at, 1, group),
            ];
        }

        var older = CompleteSet(daily, dailyYes, dailyNo, 5_200, 10, readAt.AddHours(-26));
        var atBoundary = CompleteSet(daily, dailyYes, dailyNo, 5_400, 3, dayAgo);
        var recent = CompleteSet(daily, dailyYes, dailyNo, 6_100, 5, readAt.AddHours(-2));
        var afterRead = CompleteSet(daily, dailyYes, dailyNo, 7_000, 2, readAt.AddSeconds(1));
        var hourlyFill = CompleteSet(hourly, hourlyYes, hourlyNo, 5_600, 4, readAt.AddMinutes(-10));
        db.Markets.AddRange(daily, hourly, scheduled);
        db.Fills.AddRange([.. older, .. atBoundary, .. recent, .. afterRead, .. hourlyFill]);
        await db.SaveChangesAsync();
        var queries = new EfMarketQueryService(db, new FixedClock(readAt));

        var dailySummary = (await queries.GetMarketAsync(daily.Id))!;
        Assert.Equal(dayAgo, dailySummary.PriceChangeSince);
        // A fill exactly at the period start is the reference; a fill strictly after readAt is excluded from both 24h metrics.
        Assert.Equal(6_100 - 5_400, dailySummary.Outcomes.Single(x => x.OutcomeId == dailyYes.Id).PriceChangeAtoms);
        Assert.Equal(3_900 - 4_600, dailySummary.Outcomes.Single(x => x.OutcomeId == dailyNo.Id).PriceChangeAtoms);
        Assert.Equal(recent.Sum(x => x.GrossAtoms), dailySummary.Volume24hAtoms);
        Assert.Equal(older.Concat(atBoundary).Concat(recent).Concat(afterRead).Sum(x => x.GrossAtoms), dailySummary.VolumeAtoms);

        var hourlySummary = (await queries.GetMarketAsync(hourly.Id))!;
        Assert.Equal(hourly.OpensAt, hourlySummary.PriceChangeSince);
        Assert.Equal(600, hourlySummary.Outcomes.Single(x => x.OutcomeId == hourlyYes.Id).PriceChangeAtoms);
        Assert.Equal(-600, hourlySummary.Outcomes.Single(x => x.OutcomeId == hourlyNo.Id).PriceChangeAtoms);
        Assert.Equal(hourlyFill.Sum(x => x.GrossAtoms), hourlySummary.Volume24hAtoms);

        var scheduledSummary = (await queries.GetMarketAsync(scheduled.Id))!;
        Assert.Null(scheduledSummary.PriceChangeSince);
        Assert.All(scheduledSummary.Outcomes, outcome => Assert.Null(outcome.PriceChangeAtoms));
        Assert.Equal(0, scheduledSummary.Volume24hAtoms);

        // Without a trade inside the period there is no change, even when an older trade exists.
        var later = new EfMarketQueryService(db, new FixedClock(readAt.AddHours(25)));
        var quiet = (await later.GetMarketAsync(daily.Id))!;
        Assert.Equal(readAt.AddHours(1), quiet.PriceChangeSince);
        Assert.All(quiet.Outcomes, outcome => Assert.Null(outcome.PriceChangeAtoms));
        Assert.Equal(0, quiet.Volume24hAtoms);
    }
}
