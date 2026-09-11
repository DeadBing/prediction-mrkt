using Microsoft.EntityFrameworkCore;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class OddsApiCreditLedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reservations_stop_at_the_monthly_limit_and_do_not_invent_credits()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-{Guid.NewGuid():N}").Options);
        var clock = new FixedClock(Now);
        var ledger = new OddsApiCreditLedger(db, clock);

        var first = await ledger.TryReserveAsync(400, 500);
        var second = await ledger.TryReserveAsync(100, 500);
        var third = await ledger.TryReserveAsync(1, 500);

        Assert.True(first.Acquired);
        Assert.True(second.Acquired);
        Assert.False(third.Acquired);
        Assert.True(third.RetryAfter > TimeSpan.Zero);
        var usage = await db.FootballOddsMonthlyCreditUsages.AsNoTracking().SingleAsync();
        Assert.Equal(2026, usage.UtcYear);
        Assert.Equal(9, usage.UtcMonth);
        Assert.Equal(500, usage.CreditsUsed);
    }

    [Fact]
    public async Task A_zero_cost_request_does_not_consume_the_budget()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-zero-{Guid.NewGuid():N}").Options);
        var ledger = new OddsApiCreditLedger(db, new FixedClock(Now));

        var reservation = await ledger.TryReserveAsync(0, 500);

        Assert.True(reservation.Acquired);
        Assert.Empty(await db.FootballOddsMonthlyCreditUsages.AsNoTracking().ToListAsync());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
