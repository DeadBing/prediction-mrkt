using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mm_batch_deadline_during_valuation_advances_the_durable_queue_without_renewing_quotes(bool missingState)
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var clock = new MutableTimeProvider(Now);
        var slow = await SeedMakerAsync(database, clock);
        await using (var setup = database.CreateDbContext())
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(slow.MarketId, MakerSettings(slow.AccountId), slow.AdminId)).Refreshed);
        clock.SetUtcNow(Now.AddSeconds(1));
        var healthy = await SeedMakerAsync(database, clock);
        await using (var setup = database.CreateDbContext())
        {
            Assert.True((await Maker(setup, clock).ConfigureMarketAsync(healthy.MarketId, MakerSettings(healthy.AccountId), healthy.AdminId)).Refreshed);
            if (missingState)
            {
                setup.MarketMakerStates.Remove(await setup.MarketMakerStates.SingleAsync(x => x.MarketId == slow.MarketId));
                await setup.SaveChangesAsync();
            }
        }

        // Repeat after reconstructing the scoped service and DbContext: queue progress must survive a restart.
        for (var cycle = 0; cycle < 2; cycle++)
        {
            clock.SetUtcNow(Now.AddSeconds(2 + cycle * 2));
            await using var workerDb = database.CreateDbContext();
            var before = await workerDb.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == slow.MarketId);
            var journalsBefore = await workerDb.LedgerJournals.CountAsync();
            var quotesBefore = await workerDb.Orders.AsNoTracking().Where(x => x.MarketId == slow.MarketId)
                .Select(x => new { x.Id, x.Status }).ToArrayAsync();
            var valuation = new BlockingQueueValuation(slow.MarketId);
            var commands = new EfOrderCommandService(workerDb, new OrderMatchingEngine(), clock, MakerRuntime);
            var maker = new EfMarketMakerService(workerDb, commands, MakerRuntime, clock,
                NullLogger<EfMarketMakerService>.Instance, CapitalService(workerDb, clock), valuations: valuation);
            using var deadline = new CancellationTokenSource();
            var attempt = maker.RefreshConfiguredMarketsAsync(1, deadline.Token);
            try
            {
                await valuation.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                await using var probe = database.CreateDbContext();
                await using var transaction = await probe.Database.BeginTransactionAsync();
                // Provider I/O must hold neither the safety gate nor the market lock.
                await PlatformSafetyGate.AcquireExclusiveAsync(probe, CancellationToken.None);
                await MarketTransactionLock.AcquireAsync(probe, slow.MarketId, CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(20));
                var attempted = await probe.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == slow.MarketId);
                Assert.NotNull(attempted);
                Assert.Equal(clock.GetUtcNow(), attempted.UpdatedAt);
                Assert.Equal(before?.LastRefreshAt, attempted.LastRefreshAt);
                Assert.Equal(before?.LastRefreshVersion ?? 0, attempted.LastRefreshVersion);
                Assert.Equal(before?.LastBookVersion ?? 0, attempted.LastBookVersion);
                Assert.Equal(journalsBefore, await probe.LedgerJournals.CountAsync());
                Assert.Equal(quotesBefore.OrderBy(x => x.Id), (await probe.Orders.AsNoTracking()
                    .Where(x => x.MarketId == slow.MarketId).Select(x => new { x.Id, x.Status }).ToArrayAsync()).OrderBy(x => x.Id));
                await transaction.CommitAsync();
            }
            finally
            {
                // The worker's shared batch deadline expires while the provider body is still being read.
                deadline.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
            }

            clock.SetUtcNow(Now.AddSeconds(3 + cycle * 2));
            await using var restarted = database.CreateDbContext();
            var result = await Maker(restarted, clock).RefreshConfiguredMarketsAsync(1);
            Assert.Equal(1, result.Refreshed);
            Assert.Equal(clock.GetUtcNow(), (await restarted.MarketMakerStates.AsNoTracking()
                .SingleAsync(x => x.MarketId == healthy.MarketId)).LastRefreshAt);
            await AssertBalancedJournalsAsync(restarted);
        }
    }

    private sealed class BlockingQueueValuation(Guid marketId) : IMarketMakerValuationService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MarketMakerValuationPreview> PreviewAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public async Task RefreshApprovedAsync(Guid id, CancellationToken ct = default)
        {
            Assert.Equal(marketId, id);
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
    }
}
