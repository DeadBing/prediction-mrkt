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
    public async Task Reconcile_reserves_the_header_overage_and_releases_an_over_reserve()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-reconcile-{Guid.NewGuid():N}").Options);
        var ledger = new OddsApiCreditLedger(db, new FixedClock(Now));

        Assert.True((await ledger.TryReserveAsync(1, 500)).Acquired);
        Assert.True((await ledger.ReconcileAsync(1, 2, 500, Now)).Acquired);
        Assert.Equal(2, (await db.FootballOddsMonthlyCreditUsages.AsNoTracking().SingleAsync()).CreditsUsed);

        Assert.True((await ledger.ReconcileAsync(2, 1, 500, Now)).Acquired);
        Assert.Equal(1, (await db.FootballOddsMonthlyCreditUsages.AsNoTracking().SingleAsync()).CreditsUsed);
    }

    [Fact]
    public async Task A_billed_overage_past_the_local_cap_is_recorded_so_later_requests_stop()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-overage-{Guid.NewGuid():N}").Options);
        var ledger = new OddsApiCreditLedger(db, new FixedClock(Now));

        Assert.True((await ledger.TryReserveAsync(499, 500)).Acquired);
        Assert.True((await ledger.TryReserveAsync(1, 500)).Acquired);
        var overage = await ledger.ReconcileAsync(1, 2, 500, Now);

        Assert.False(overage.Acquired);
        Assert.Equal(501, (await db.FootballOddsMonthlyCreditUsages.AsNoTracking().SingleAsync()).CreditsUsed);
        Assert.False((await ledger.TryReserveAsync(1, 500)).Acquired);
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
        Assert.Equal(Now, reservation.PeriodUtc);
        Assert.Empty(await db.FootballOddsMonthlyCreditUsages.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Reconcile_releases_the_reserved_month_when_the_clock_crosses_the_boundary()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-month-release-{Guid.NewGuid():N}").Options);
        var clock = new MutableClock(new DateTimeOffset(2026, 9, 30, 23, 59, 59, TimeSpan.Zero));
        var ledger = new OddsApiCreditLedger(db, clock);

        var reservation = await ledger.TryReserveAsync(2, 500);
        Assert.True(reservation.Acquired);
        Assert.Equal(9, reservation.PeriodUtc.Month);

        clock.Set(new DateTimeOffset(2026, 10, 1, 0, 0, 1, TimeSpan.Zero));
        var released = await ledger.ReconcileAsync(2, 1, 500, reservation.PeriodUtc);

        Assert.True(released.Acquired);
        Assert.Equal(9, released.PeriodUtc.Month);
        var usage = Assert.Single(await db.FootballOddsMonthlyCreditUsages.AsNoTracking().ToListAsync());
        Assert.Equal(2026, usage.UtcYear);
        Assert.Equal(9, usage.UtcMonth);
        Assert.Equal(1, usage.CreditsUsed);
    }

    [Fact]
    public async Task Reconcile_adds_overage_to_the_reserved_month_after_midnight()
    {
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"football-credits-month-overage-{Guid.NewGuid():N}").Options);
        var clock = new MutableClock(new DateTimeOffset(2026, 9, 30, 23, 59, 59, TimeSpan.Zero));
        var ledger = new OddsApiCreditLedger(db, clock);

        var reservation = await ledger.TryReserveAsync(1, 500);
        clock.Set(new DateTimeOffset(2026, 10, 1, 0, 0, 1, TimeSpan.Zero));
        var extra = await ledger.ReconcileAsync(1, 2, 500, reservation.PeriodUtc);

        Assert.True(extra.Acquired);
        var usage = Assert.Single(await db.FootballOddsMonthlyCreditUsages.AsNoTracking().ToListAsync());
        Assert.Equal(9, usage.UtcMonth);
        Assert.Equal(2, usage.CreditsUsed);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset value) => _now = value;
    }
}
