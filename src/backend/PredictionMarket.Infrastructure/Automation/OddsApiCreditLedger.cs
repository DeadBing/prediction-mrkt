using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

public sealed class OddsApiCreditLedger(PredictionMarketDbContext db, TimeProvider clock)
{
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public async Task<OddsApiCreditReservation> TryReserveAsync(int credits, int monthlyLimit,
        CancellationToken cancellationToken = default)
    {
        if (credits < 0) throw new ArgumentOutOfRangeException(nameof(credits));
        if (monthlyLimit <= 0) throw new ArgumentOutOfRangeException(nameof(monthlyLimit));
        if (credits == 0) return new OddsApiCreditReservation(true, TimeSpan.Zero);
        if (credits > monthlyLimit) return new OddsApiCreditReservation(false, UntilNextMonth(clock.GetUtcNow()));

        var now = clock.GetUtcNow().ToUniversalTime();
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await TryReservePostgresAsync(credits, monthlyLimit, now, cancellationToken);

        if (db.Database.IsRelational())
            throw new InvalidOperationException("Odds API durable credit reservations require PostgreSQL.");

        await InMemoryGate.WaitAsync(cancellationToken);
        try
        {
            var usage = await db.FootballOddsMonthlyCreditUsages
                .SingleOrDefaultAsync(x => x.UtcYear == now.Year && x.UtcMonth == now.Month, cancellationToken);
            if (usage is not null && !usage.TryReserve(credits, monthlyLimit, now))
                return new OddsApiCreditReservation(false, UntilNextMonth(now));
            if (usage is null)
                db.FootballOddsMonthlyCreditUsages.Add(FootballOddsMonthlyCreditUsage.Create(now.Year, now.Month, credits, now));
            await db.SaveChangesAsync(cancellationToken);
            return new OddsApiCreditReservation(true, TimeSpan.Zero);
        }
        finally
        {
            InMemoryGate.Release();
        }
    }

    private async Task<OddsApiCreditReservation> TryReservePostgresAsync(int credits, int monthlyLimit,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO football_odds_monthly_credit_usage ("UtcYear", "UtcMonth", "CreditsUsed", "UpdatedAt")
            VALUES ({{now.Year}}, {{now.Month}}, {{credits}}, {{now}})
            ON CONFLICT ("UtcYear", "UtcMonth") DO UPDATE
            SET "CreditsUsed" = football_odds_monthly_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE football_odds_monthly_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed" <= {{monthlyLimit}}
            """, cancellationToken);
        if (updated != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new OddsApiCreditReservation(false, UntilNextMonth(now));
        }

        await transaction.CommitAsync(cancellationToken);
        return new OddsApiCreditReservation(true, TimeSpan.Zero);
    }

    private static TimeSpan UntilNextMonth(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var next = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
        return next - utc;
    }
}

public sealed record OddsApiCreditReservation(bool Acquired, TimeSpan RetryAfter);
