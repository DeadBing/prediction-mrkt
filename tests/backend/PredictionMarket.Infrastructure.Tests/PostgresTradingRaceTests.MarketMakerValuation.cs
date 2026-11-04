using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Trading;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    private static EfMarketMakerValuationService Valuations(PredictionMarketDbContext db, MutableTimeProvider clock, ValuationOdds odds) =>
        new(db, clock, null!, null!, null!, null!, odds, null!);

    [Fact]
    public async Task Pending_automatic_valuation_refresh_preserves_financial_fields_and_is_nonfinancial_idempotent()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var db = database.CreateDbContext();
        var preview = (await Valuations(db, clock, new ValuationOdds(clock, db)).PreviewAsync(seed.MarketId)).Valuation!;
        var service = CapitalService(db, clock);
        var original = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with {
            FairValue = preview.FairValue, ValuationId = preview.Id, AutomaticModel = preview.Model });
        var journals = await db.LedgerJournals.CountAsync();
        var wallets = await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms);
        clock.SetUtcNow(Now.AddMinutes(15));
        var fresh = (await Valuations(db, clock, new ValuationOdds(clock, db)).PreviewAsync(seed.MarketId)).Valuation!;
        var renewed = original.Request with { Id = Guid.NewGuid(), FairValue = fresh.FairValue,
            ValuationId = fresh.Id, ReplacesProposalId = original.Id };
        var changedMoney = renewed with { CapitalAtoms = renewed.CapitalAtoms + 1 };
        Assert.Equal("mm_capital_invalid_proposal", (await Assert.ThrowsAsync<DomainException>(() =>
            service.ProposeAsync(seed.MarketId, seed.AdminId, changedMoney))).Message);
        Assert.Null((await db.MarketMakerCapitalProposals.AsNoTracking().SingleAsync(x => x.Id == original.Id)).CancelledAt);
        var replacement = await service.ProposeAsync(seed.MarketId, seed.AdminId, renewed);
        Assert.Equal(renewed.Id, (await service.ProposeAsync(seed.MarketId, seed.AdminId, renewed)).Id);
        Assert.Equal(original.Id, replacement.Request.ReplacesProposalId);
        Assert.Equal(original.Request.CapitalAtoms, replacement.Request.CapitalAtoms);
        Assert.Equal(original.Request.CompleteSets, replacement.Request.CompleteSets);
        Assert.NotNull((await db.MarketMakerCapitalProposals.AsNoTracking().SingleAsync(x => x.Id == original.Id)).CancelledAt);
        Assert.Equal(2, await db.MarketMakerCapitalProposals.CountAsync());
        Assert.Empty(await db.MarketMakerCapitals.ToArrayAsync());
        Assert.Equal(journals, await db.LedgerJournals.CountAsync());
        Assert.Equal(wallets, await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms));
        Assert.False((await db.MarketMakerConfigs.SingleAsync()).Enabled);
    }

    [Fact]
    public async Task Concurrent_confirmation_prevents_stale_valuation_refresh_from_reminting_additional_sets()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var setup = database.CreateDbContext();
        var preview = (await Valuations(setup, clock, new ValuationOdds(clock, setup)).PreviewAsync(seed.MarketId)).Valuation!;
        var original = await CapitalService(setup, clock).ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with {
            FairValue = preview.FairValue, ValuationId = preview.Id, AutomaticModel = preview.Model });
        var fresh = (await Valuations(setup, clock, new ValuationOdds(clock, setup)).PreviewAsync(seed.MarketId)).Valuation!;
        var request = original.Request with { Id = Guid.NewGuid(), FairValue = fresh.FairValue,
            ValuationId = fresh.Id, ReplacesProposalId = original.Id };
        await using var blocker = database.CreateDbContext();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await PlatformSafetyGate.AcquireSharedAsync(blocker, default);
        await MarketTransactionLock.AcquireAsync(blocker, seed.MarketId, default);
        await using var confirming = database.CreateDbContext("mm-renew-confirm");
        await using var refreshing = database.CreateDbContext("mm-renew-replace");
        Task<MarketMakerCapitalProposalView>? confirm = null, replace = null;
        try
        {
            confirm = CapitalService(confirming, clock).ConfirmAsync(seed.MarketId, original.Id, seed.AdminId);
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-renew-confirm", "Lock", null));
            replace = CapitalService(refreshing, clock).ProposeAsync(seed.MarketId, seed.AdminId, request);
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, "mm-renew-replace", "Lock", null));
        }
        finally { await tx.CommitAsync(); }
        await confirm!.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("mm_capital_proposal_stale", (await Assert.ThrowsAsync<DomainException>(() => replace!)).Message);
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.MarketMakerCapitals.ToArrayAsync());
        Assert.Equal(original.Request.CapitalAtoms, (await verify.MarketMakerCapitals.SingleAsync()).FundedAtoms);
        Assert.Equal(50 + original.Request.CompleteSets, (await verify.MarketCollaterals.SingleAsync()).OutstandingSets);
        Assert.False(await verify.MarketMakerCapitalProposals.AnyAsync(x => x.Id == request.Id));
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Automatic_mm_missing_api_provider_key_is_unavailable_without_network_or_credits()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var db = database.CreateDbContext();
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        using var client = new HttpClient(new RejectNetwork()) { BaseAddress = new Uri("https://odds.test/") };
        var odds = new OddsApiFootballOddsProvider(client, new OddsApiCreditLedger(db, clock), db, clock, config);
        var service = new EfMarketMakerValuationService(db, clock, null!, null!, null!, null!, odds, null!, config);
        var result = await service.PreviewAsync(seed.MarketId);
        Assert.False(result.Available);
        Assert.Equal("mm_model_source_unavailable", result.Error);
        Assert.Empty(await db.FootballOddsMonthlyCreditUsages.ToArrayAsync());
        Assert.Empty(await db.FootballOddsApiRequestLogs.ToArrayAsync());
        Assert.Empty(await db.MarketMakerValuations.ToArrayAsync());
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An unconfigured model must not access the provider.");
    }

    [Fact]
    public async Task Automatic_mm_preview_is_nonfinancial_and_approval_renews_only_from_fresh_source_evidence()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var db = database.CreateDbContext();
        var odds = new ValuationOdds(clock, db);
        var valuations = Valuations(db, clock, odds);
        var walletAtoms = await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms);
        var journals = await db.LedgerJournals.CountAsync();
        var preview = await valuations.PreviewAsync(seed.MarketId);
        Assert.True(preview.Available, preview.Error);
        Assert.Empty(await db.MarketMakerCapitals.ToArrayAsync());
        Assert.Equal(journals, await db.LedgerJournals.CountAsync());
        Assert.Equal(walletAtoms, await db.WalletAccounts.SumAsync(x => x.AvailableAtoms + x.ReservedAtoms));
        Assert.False((await db.MarketMakerConfigs.SingleAsync()).Enabled);
        var request = CapitalRequest() with { FairValue = preview.Valuation!.FairValue,
            AutomaticModel = preview.Valuation.Model, ValuationId = preview.Valuation.Id };
        var capital = CapitalService(db, clock);
        var forged = request with { Id = Guid.NewGuid(), FairValue = request.FairValue with { Source = "Forged provider evidence" } };
        Assert.Equal("mm_model_approval_required", (await Assert.ThrowsAsync<DomainException>(() => capital.ProposeAsync(seed.MarketId, seed.AdminId, forged))).Message);
        var proposal = await capital.ProposeAsync(seed.MarketId, seed.AdminId, request);
        await capital.ConfirmAsync(seed.MarketId, proposal.Id, seed.AdminId);
        await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings((await capital.GetAsync(seed.MarketId)).Capital!.AccountId), seed.AdminId);
        Assert.Equal(request.FairValue.ObservedAt, (await MarketMakerQuoteSafety.ReadAsync(db, seed.MarketId, default))!.ObservedAt);
        clock.SetUtcNow(clock.GetUtcNow().AddMinutes(15));
        await Valuations(db, clock, new ValuationOdds(clock, db)).RefreshApprovedAsync(seed.MarketId);
        var renewed = (await MarketMakerQuoteSafety.ReadAsync(db, seed.MarketId, default))!;
        Assert.Equal(clock.GetUtcNow(), renewed.ObservedAt);
        var exposed = (await capital.GetAsync(seed.MarketId)).Capital!;
        Assert.Equal(renewed.Source, exposed.Valuation!.FairValue.Source);
        Assert.Equal(proposal.Id, (await db.MarketMakerValuations.SingleAsync(x => x.Id == exposed.Valuation.Id)).ApprovedProposalId);
        Assert.Equal(2, await db.MarketMakerValuations.CountAsync());
        Assert.Equal(request.FairValue.ObservedAt, (await db.MarketMakerValuations.SingleAsync(x => x.Id == preview.Valuation.Id)).ObservedAt);
        await AssertBalancedJournalsAsync(db);
        (await db.FootballMatches.SingleAsync()).RecordScore(2, 1, "https://odds.test/scores", null, clock.GetUtcNow());
        await db.SaveChangesAsync();
        Assert.Null(await MarketMakerQuoteSafety.ReadAsync(db, seed.MarketId, default));
        Assert.Equal("mm_model_result_known", (await Valuations(db, clock, new ValuationOdds(clock, db)).PreviewAsync(seed.MarketId)).Error);
        clock.SetUtcNow(Now.AddHours(1));
        // Normal cutoff cleanup must not become a provider failure or a newly latched model stop.
        await Valuations(db, clock, new ValuationOdds(clock, db) { BeforeFetch = () => throw new InvalidOperationException("No I/O at cutoff") })
            .RefreshApprovedAsync(seed.MarketId);
    }

    [Fact]
    public async Task Automatic_mm_does_not_retimestamp_stale_odds_and_existing_quotes_cannot_execute_after_expiry()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var db = database.CreateDbContext();
        var odds = new ValuationOdds(clock, db) { QuoteTime = Now };
        var preview = await Valuations(db, clock, odds).PreviewAsync(seed.MarketId);
        var capital = CapitalService(db, clock);
        var proposal = await capital.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with {
            FairValue = preview.Valuation!.FairValue, AutomaticModel = preview.Valuation.Model, ValuationId = preview.Valuation.Id });
        await capital.ConfirmAsync(seed.MarketId, proposal.Id, seed.AdminId);
        var funded = (await capital.GetAsync(seed.MarketId)).Capital!;
        await Maker(db, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings(funded.AccountId), seed.AdminId);
        clock.SetUtcNow(clock.GetUtcNow().AddMinutes(15));
        var unavailable = await Valuations(db, clock, odds).PreviewAsync(seed.MarketId);
        Assert.False(unavailable.Available);
        Assert.Equal("mm_model_insufficient_data", unavailable.Error);
        Assert.Single(await db.MarketMakerValuations.ToArrayAsync());
        var commands = new EfOrderCommandService(db, new OrderMatchingEngine(), clock, MakerRuntime);
        Assert.Equal(0, (await commands.PlaceAsync(MakerTaker(seed))).FilledQuantity);
        Assert.Empty(await db.Fills.ToArrayAsync());
        var service = new EfMarketMakerService(db, commands, MakerRuntime, clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EfMarketMakerService>.Instance, capital,
            valuations: Valuations(db, clock, odds));
        Assert.True((await service.RefreshMarketAsync(seed.MarketId)).Halted);
        Assert.False(await db.Orders.AnyAsync(x => x.Source == OrderSource.MarketMaker && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)));
    }

    [Fact]
    public async Task Automatic_mm_slow_provider_cannot_publish_for_a_replaced_capital_approval()
    {
        await using var database = await RaceDatabase.TryCreateAsync(); if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, approveCapital: false, automaticFootball: true);
        await using var first = database.CreateDbContext();
        var preview = await Valuations(first, clock, new ValuationOdds(clock, first)).PreviewAsync(seed.MarketId);
        var service = CapitalService(first, clock);
        var proposal = await service.ProposeAsync(seed.MarketId, seed.AdminId, CapitalRequest() with { FairValue = preview.Valuation!.FairValue,
            AutomaticModel = preview.Valuation.Model, ValuationId = preview.Valuation.Id });
        await service.ConfirmAsync(seed.MarketId, proposal.Id, seed.AdminId);
        await Maker(first, clock).ConfigureMarketAsync(seed.MarketId, MakerSettings((await service.GetAsync(seed.MarketId)).Capital!.AccountId), seed.AdminId);
        clock.SetUtcNow(clock.GetUtcNow().AddMinutes(15));
        var entered = NewStartSignal(); var release = NewStartSignal();
        var slow = new ValuationOdds(clock, first) { BeforeFetch = async () => { entered.TrySetResult(); await release.Task; } };
        var refresh = Valuations(first, clock, slow).RefreshApprovedAsync(seed.MarketId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            // This approval must finish while the provider is waiting: I/O owns no market/safety lock.
            await using var other = database.CreateDbContext();
            var replacement = CapitalService(other, clock);
            var manual = await replacement.ProposeAsync(seed.MarketId, seed.AdminId,
                CapitalRequest(sets: 0) with { FairValue = FixtureFairValue(seed.YesId, seed.NoId, clock.GetUtcNow()) });
            await replacement.ConfirmAsync(seed.MarketId, manual.Id, seed.AdminId).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { release.TrySetResult(); }
        Assert.Equal("mm_capital_proposal_stale", (await Assert.ThrowsAsync<DomainException>(() => refresh)).Message);
        Assert.Single(await first.MarketMakerValuations.ToArrayAsync());
        Assert.Equal("Independent test evidence", (await MarketMakerQuoteSafety.ReadAsync(first, seed.MarketId, default))!.Source);
    }

    [Fact]
    public async Task Automatic_mm_migration_preserves_existing_funding_and_evidence_is_append_only_with_closed_rollback()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false); if (database is null) return;
        await using var db = database.CreateDbContext();
        // Seed legacy-compatible rows through the current model, then restore the actual old schema.
        // The newer simple-fee columns are absent there and must not be queried by the fixture writer.
        await db.Database.MigrateAsync();
        var clock = new MutableTimeProvider(Now);
        var seed = await SeedMakerAsync(database, clock, automaticFootball: true);
        await db.Database.MigrateAsync("20261018121120_WhiteLabelTenancy");
        var before = await db.MarketMakerCapitals.AsNoTracking().SingleAsync();
        var journals = await db.LedgerJournals.Select(x => x.Id).ToArrayAsync();
        await db.Database.MigrateAsync();
        Assert.Equal(before.ApprovedProposalId, (await db.MarketMakerCapitals.AsNoTracking().SingleAsync()).ApprovedProposalId);
        Assert.Equal(journals.Length, await db.LedgerJournals.CountAsync(x => journals.Contains(x.Id)));
        Assert.Empty(await db.MarketMakerValuations.ToArrayAsync());
        var preview = await Valuations(db, clock, new ValuationOdds(clock, db)).PreviewAsync(seed.MarketId);
        Assert.True(preview.Available, preview.Error);
        var update = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE market_maker_valuations SET \"Model\" = 'forged'"));
        Assert.Contains("append-only", update.MessageText);
        var rollback = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync("20261018121120_WhiteLabelTenancy"));
        Assert.Contains("immutable valuation evidence exists", rollback.MessageText);
        Assert.Single(await db.MarketMakerValuations.AsNoTracking().ToArrayAsync());
        Assert.Equal(before.ApprovedProposalId, (await db.MarketMakerCapitals.AsNoTracking().SingleAsync()).ApprovedProposalId);
        await AssertBalancedJournalsAsync(db);
    }

    private sealed class ValuationOdds(MutableTimeProvider clock, PredictionMarketDbContext db) : IFootballOddsProvider
    {
        public string Name => "oddsapi";
        public DateTimeOffset? QuoteTime { get; init; }
        public Func<Task>? BeforeFetch { get; init; }
        public async Task<FootballOddsFetchResult> FetchOddsAsync(string sportKey, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default)
        {
            Assert.Null(db.Database.CurrentTransaction);
            if (BeforeFetch is not null) await BeforeFetch();
            var quotes = eventIds.SelectMany(id => new[] { "book-a", "book-b" }.SelectMany(book =>
                new[] { ("Home", 2m), ("Draw", 3m), ("Away", 4m) }.Select(row =>
                    new FootballOddsQuoteEntry(id, book, row.Item1, row.Item2, QuoteTime ?? clock.GetUtcNow(), QuoteTime ?? clock.GetUtcNow())))).ToArray();
            return FootballOddsFetchResult.Available(quotes, "https://odds.test/h2h", 1, 100, 1);
        }
        public async Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default) =>
            FootballEventsFetchResult.Available(await db.FootballMatches.AsNoTracking().Where(x => x.SportKey == sportKey)
                .Select(x => new FootballFixtureEntry(x.ExternalEventId, x.SportKey, x.LeagueTitle, x.HomeTeam, x.AwayTeam, x.CommenceTime))
                .ToArrayAsync(cancellationToken), "https://odds.test/events");
        public Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(string sportKey, IReadOnlyList<string> eventIds, int daysFrom, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
