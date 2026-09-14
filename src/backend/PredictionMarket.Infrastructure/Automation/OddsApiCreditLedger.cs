using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

public sealed class OddsApiCreditLedger(PredictionMarketDbContext db, TimeProvider clock)
{
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public Task<OddsApiCreditReservation> TryReserveAsync(int credits, int monthlyLimit,
        CancellationToken cancellationToken = default) =>
        TryReserveAsync(credits, monthlyLimit, clock.GetUtcNow(), cancellationToken);

    public async Task<OddsApiCreditReservation> TryReserveAsync(int credits, int monthlyLimit,
        DateTimeOffset periodUtc, CancellationToken cancellationToken = default)
    {
        if (credits < 0) throw new ArgumentOutOfRangeException(nameof(credits));
        if (monthlyLimit <= 0) throw new ArgumentOutOfRangeException(nameof(monthlyLimit));
        var period = periodUtc.ToUniversalTime();
        if (credits == 0) return new OddsApiCreditReservation(true, TimeSpan.Zero, period);
        if (credits > monthlyLimit) return new OddsApiCreditReservation(false, UntilNextMonth(period), period);

        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await TryReservePostgresAsync(credits, monthlyLimit, period, cancellationToken);

        if (db.Database.IsRelational())
            throw new InvalidOperationException("Odds API durable credit reservations require PostgreSQL.");

        await InMemoryGate.WaitAsync(cancellationToken);
        try
        {
            var usage = await db.FootballOddsMonthlyCreditUsages
                .SingleOrDefaultAsync(x => x.UtcYear == period.Year && x.UtcMonth == period.Month, cancellationToken);
            if (usage is not null && !usage.TryReserve(credits, monthlyLimit, period))
                return new OddsApiCreditReservation(false, UntilNextMonth(period), period);
            if (usage is null)
                db.FootballOddsMonthlyCreditUsages.Add(
                    FootballOddsMonthlyCreditUsage.Create(period.Year, period.Month, credits, period));
            await db.SaveChangesAsync(cancellationToken);
            return new OddsApiCreditReservation(true, TimeSpan.Zero, period);
        }
        finally
        {
            InMemoryGate.Release();
        }
    }

    private async Task<OddsApiCreditReservation> TryReservePostgresAsync(int credits, int monthlyLimit,
        DateTimeOffset period, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO football_odds_monthly_credit_usage ("UtcYear", "UtcMonth", "CreditsUsed", "UpdatedAt")
            VALUES ({{period.Year}}, {{period.Month}}, {{credits}}, {{now}})
            ON CONFLICT ("UtcYear", "UtcMonth") DO UPDATE
            SET "CreditsUsed" = football_odds_monthly_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE football_odds_monthly_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed" <= {{monthlyLimit}}
            """, cancellationToken);
        if (updated != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new OddsApiCreditReservation(false, UntilNextMonth(period), period);
        }

        await transaction.CommitAsync(cancellationToken);
        return new OddsApiCreditReservation(true, TimeSpan.Zero, period);
    }

    /// <summary>
    /// Aligns the local monthly counter with the provider's billed cost for the month that reserved the request.
    /// Extra spend is reserved when it still fits the cap; an already-billed overage is recorded even past the cap
    /// so later requests in that month fail closed. An over-reserve is released from the same month.
    /// </summary>
    public async Task<OddsApiCreditReservation> ReconcileAsync(int reserved, int actual, int monthlyLimit,
        DateTimeOffset reservedAt, CancellationToken cancellationToken = default)
    {
        if (reserved < 0) throw new ArgumentOutOfRangeException(nameof(reserved));
        if (actual < 0) throw new ArgumentOutOfRangeException(nameof(actual));
        if (monthlyLimit <= 0) throw new ArgumentOutOfRangeException(nameof(monthlyLimit));
        var period = reservedAt.ToUniversalTime();
        var delta = actual - reserved;
        if (delta == 0) return new OddsApiCreditReservation(true, TimeSpan.Zero, period);
        if (delta > 0)
        {
            var extra = await TryReserveAsync(delta, monthlyLimit, period, cancellationToken);
            if (extra.Acquired) return extra;
            await ForceAddAsync(delta, period, cancellationToken);
            return new OddsApiCreditReservation(false, UntilNextMonth(period), period);
        }

        await ForceAddAsync(delta, period, cancellationToken);
        return new OddsApiCreditReservation(true, TimeSpan.Zero, period);
    }

    private async Task ForceAddAsync(int delta, DateTimeOffset period, CancellationToken cancellationToken)
    {
        if (delta == 0) return;
        var now = clock.GetUtcNow().ToUniversalTime();
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (delta > 0)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($$"""
                    INSERT INTO football_odds_monthly_credit_usage ("UtcYear", "UtcMonth", "CreditsUsed", "UpdatedAt")
                    VALUES ({{period.Year}}, {{period.Month}}, {{delta}}, {{now}})
                    ON CONFLICT ("UtcYear", "UtcMonth") DO UPDATE
                    SET "CreditsUsed" = football_odds_monthly_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed",
                        "UpdatedAt" = EXCLUDED."UpdatedAt"
                    """, cancellationToken);
            }
            else
            {
                var released = await db.Database.ExecuteSqlInterpolatedAsync($$"""
                    UPDATE football_odds_monthly_credit_usage
                    SET "CreditsUsed" = "CreditsUsed" + {{delta}},
                        "UpdatedAt" = {{now}}
                    WHERE "UtcYear" = {{period.Year}} AND "UtcMonth" = {{period.Month}}
                      AND "CreditsUsed" + {{delta}} >= 0
                    """, cancellationToken);
                if (released != 1)
                    throw new InvalidOperationException("Odds API credit release would make monthly usage negative.");
            }

            await transaction.CommitAsync(cancellationToken);
            return;
        }

        if (db.Database.IsRelational())
            throw new InvalidOperationException("Odds API durable credit reservations require PostgreSQL.");

        await InMemoryGate.WaitAsync(cancellationToken);
        try
        {
            var usage = await db.FootballOddsMonthlyCreditUsages
                .SingleOrDefaultAsync(x => x.UtcYear == period.Year && x.UtcMonth == period.Month, cancellationToken);
            if (usage is null)
            {
                if (delta < 0)
                    throw new InvalidOperationException("Odds API credit release would make monthly usage negative.");
                db.FootballOddsMonthlyCreditUsages.Add(
                    FootballOddsMonthlyCreditUsage.Create(period.Year, period.Month, delta, now));
            }
            else
            {
                usage.Adjust(delta, now);
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            InMemoryGate.Release();
        }
    }

    private static TimeSpan UntilNextMonth(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var next = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
        return next - utc;
    }
}

public sealed record OddsApiCreditReservation(bool Acquired, TimeSpan RetryAfter, DateTimeOffset PeriodUtc);
