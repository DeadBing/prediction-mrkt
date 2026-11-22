using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Hourly_provider_releases_the_connection_and_respects_a_legacy_worker_that_starts_during_IO()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 10, TimeSpan.Zero);
        await using var db = database.CreateDbContext();
        db.WalletAccounts.Add(WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System MM", now));
        await db.SaveChangesAsync();
        var provider = new PausedStrikeProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["HourlyAutomation:Symbols:0"] = "BTC-USDT" }).Build();
        var service = new EfHourlyMarketAutomationService(db, new EmptyOrderCommandService(), provider, configuration,
            new FixedTimeProvider(now), NullLogger<EfHourlyMarketAutomationService>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var running = service.RunProvisioningCycleAsync(timeout.Token);
        await provider.Entered.Task.WaitAsync(timeout.Token);
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
        await using var legacy = new NpgsqlConnection(database.ConnectionString);
        await legacy.OpenAsync(timeout.Token);
        await using var legacyTransaction = await legacy.BeginTransactionAsync(timeout.Token);
        await using var command = new NpgsqlCommand(
            "SELECT pg_try_advisory_xact_lock(hashtextextended('prediction-market:hourly-automation:v1', 0))", legacy, legacyTransaction);
        Assert.Equal(true, await command.ExecuteScalarAsync(timeout.Token));
        provider.Release.SetResult();
        Assert.Equal(0, (await running).MarketsCreated);
        Assert.False((await service.RunProvisioningCycleAsync(timeout.Token)).LockAcquired);
        await legacyTransaction.RollbackAsync(timeout.Token);
        Assert.Equal(1, (await service.RunProvisioningCycleAsync(timeout.Token)).MarketsCreated);
    }

    private sealed class PausedStrikeProvider : IReferencePriceProvider
    {
        public string Name => "binance";
        public TaskCompletionSource Entered { get; } = NewStartSignal();
        public TaskCompletionSource Release { get; } = NewStartSignal();

        public Task<ReferencePriceFetchResult> FetchHourlyAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<ReferencePriceFetchResult> FetchPeriodStartAsync(string productId, DateTimeOffset windowStart,
            DateTimeOffset windowEnd, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return ReferencePriceFetchResult.Available(new ReferenceCandleData(Name, productId, windowStart, windowEnd,
                1m, 1m, 1m, 1m, 0m, "https://primary.test/open", "https://verification.test/open"));
        }
    }
}
