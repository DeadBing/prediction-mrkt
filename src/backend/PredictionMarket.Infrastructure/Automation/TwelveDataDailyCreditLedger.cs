using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Automation;

public sealed class TwelveDataDailyCreditLedger(PredictionMarketDbContext db, TimeProvider clock)
{
    private const int DailyRetentionDays = 7;
    private const int MinuteRetentionHours = 24;
    private const int CleanupBatchSize = 32;
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public async Task<TwelveDataCreditReservation> TryReserveAsync(int credits,
        int minuteLimit, int minuteReserve, int dayLimit, int dayReserve,
        CancellationToken cancellationToken = default)
    {
        Validate(credits, minuteLimit, minuteReserve, dayLimit, dayReserve);
        var minuteAvailable = minuteLimit - minuteReserve;
        var dayAvailable = dayLimit - dayReserve;
        if (credits > minuteAvailable)
            return new TwelveDataCreditReservation(false, UntilNextMinute(clock.GetUtcNow()));
        if (credits > dayAvailable)
            return new TwelveDataCreditReservation(false, UntilNextDay(clock.GetUtcNow()));

        var now = clock.GetUtcNow().ToUniversalTime();
        var minute = StartOfMinute(now);
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await TryReservePostgresAsync(credits, minuteLimit, minuteReserve, dayLimit, dayReserve,
                now, minute, day, cancellationToken);

        if (db.Database.IsRelational())
            throw new InvalidOperationException("Twelve Data durable credit reservations require PostgreSQL.");

        await InMemoryGate.WaitAsync(cancellationToken);
        try
        {
            var daily = await db.TwelveDataDailyCreditUsages.SingleOrDefaultAsync(x => x.UtcDay == day, cancellationToken);
            if (daily is not null && daily.CreditsUsed > dayAvailable - credits)
                return new TwelveDataCreditReservation(false, UntilNextDay(now));
            var perMinute = await db.TwelveDataMinuteCreditUsages
                .SingleOrDefaultAsync(x => x.MinuteStart == minute, cancellationToken);
            if (perMinute is not null && perMinute.CreditsUsed > minuteAvailable - credits)
                return new TwelveDataCreditReservation(false, UntilNextMinute(now));

            if (daily is null) db.TwelveDataDailyCreditUsages.Add(TwelveDataDailyCreditUsage.Create(day, credits, now));
            else _ = daily.TryReserve(credits, dayAvailable, now);
            if (perMinute is null) db.TwelveDataMinuteCreditUsages.Add(TwelveDataMinuteCreditUsage.Create(minute, credits, now));
            else _ = perMinute.TryReserve(credits, minuteAvailable, now);
            await CleanupInMemoryAsync(day, minute, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return new TwelveDataCreditReservation(true, TimeSpan.Zero);
        }
        finally
        {
            InMemoryGate.Release();
        }
    }

    private async Task<TwelveDataCreditReservation> TryReservePostgresAsync(int credits,
        int minuteLimit, int minuteReserve, int dayLimit, int dayReserve, DateTimeOffset now,
        DateTimeOffset minute, DateOnly day, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var daily = await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO twelve_data_daily_credit_usage ("UtcDay", "CreditsUsed", "UpdatedAt")
            VALUES ({{day}}, {{credits}}, {{now}})
            ON CONFLICT ("UtcDay") DO UPDATE
            SET "CreditsUsed" = twelve_data_daily_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE twelve_data_daily_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed" <= {{dayLimit - dayReserve}}
            """, cancellationToken);
        if (daily != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new TwelveDataCreditReservation(false, UntilNextDay(now));
        }

        var perMinute = await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO twelve_data_minute_credit_usage ("MinuteStart", "CreditsUsed", "UpdatedAt")
            VALUES ({{minute}}, {{credits}}, {{now}})
            ON CONFLICT ("MinuteStart") DO UPDATE
            SET "CreditsUsed" = twelve_data_minute_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE twelve_data_minute_credit_usage."CreditsUsed" + EXCLUDED."CreditsUsed" <= {{minuteLimit - minuteReserve}}
            """, cancellationToken);
        if (perMinute != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new TwelveDataCreditReservation(false, UntilNextMinute(now));
        }

        var expiredDay = day.AddDays(-DailyRetentionDays);
        var expiredMinute = minute.AddHours(-MinuteRetentionHours);
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            DELETE FROM twelve_data_daily_credit_usage
            WHERE "UtcDay" IN (
                SELECT "UtcDay" FROM twelve_data_daily_credit_usage
                WHERE "UtcDay" < {{expiredDay}} ORDER BY "UtcDay" LIMIT {{CleanupBatchSize}}
            );
            DELETE FROM twelve_data_minute_credit_usage
            WHERE "MinuteStart" IN (
                SELECT "MinuteStart" FROM twelve_data_minute_credit_usage
                WHERE "MinuteStart" < {{expiredMinute}} ORDER BY "MinuteStart" LIMIT {{CleanupBatchSize}}
            )
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new TwelveDataCreditReservation(true, TimeSpan.Zero);
    }

    private async Task CleanupInMemoryAsync(DateOnly day, DateTimeOffset minute, CancellationToken cancellationToken)
    {
        var oldDays = await db.TwelveDataDailyCreditUsages.Where(x => x.UtcDay < day.AddDays(-DailyRetentionDays))
            .OrderBy(x => x.UtcDay).Take(CleanupBatchSize).ToListAsync(cancellationToken);
        var oldMinutes = await db.TwelveDataMinuteCreditUsages
            .Where(x => x.MinuteStart < minute.AddHours(-MinuteRetentionHours))
            .OrderBy(x => x.MinuteStart).Take(CleanupBatchSize).ToListAsync(cancellationToken);
        db.RemoveRange(oldDays);
        db.RemoveRange(oldMinutes);
    }

    private static void Validate(int credits, int minuteLimit, int minuteReserve, int dayLimit, int dayReserve)
    {
        if (credits <= 0 || minuteLimit <= 0 || minuteReserve < 0 || minuteReserve > minuteLimit ||
            dayLimit <= 0 || dayReserve < 0 || dayReserve > dayLimit)
            throw new ArgumentOutOfRangeException(nameof(credits));
    }

    private static DateTimeOffset StartOfMinute(DateTimeOffset now) =>
        new(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
    private static TimeSpan UntilNextMinute(DateTimeOffset now) => StartOfMinute(now) + TimeSpan.FromMinutes(1) - now;
    private static TimeSpan UntilNextDay(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        return new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) - now;
    }
}
