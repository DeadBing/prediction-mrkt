using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PredictionMarket.Infrastructure.Persistence;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PredictionMarketDbContext))]
[Migration("20260811140000_HourlyCryptoTimeNeutralTitles")]
public partial class HourlyCryptoTimeNeutralTitles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE markets AS market
            SET "Title" = format(
                'Будет ли цена закрытия %s выше цены открытия за час наблюдения?',
                replace(job."Symbol", '-', '/'))
            FROM hourly_market_jobs AS job
            WHERE job."MarketId" = market."Id"
              AND market."Title" = format(
                  'Будет ли цена закрытия %s выше цены открытия за период с %s UTC до %s UTC?',
                  replace(job."Symbol", '-', '/'),
                  to_char(job."ObservationStart" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'),
                  to_char(job."ObservationEnd" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'));

            WITH event_dates AS (
                SELECT job."EventId", min(job."ObservationStart") AS observation_start
                FROM hourly_market_jobs AS job
                GROUP BY job."EventId")
            UPDATE events AS event
            SET "Title" = 'Почасовые рынки криптовалют'
            FROM event_dates
            WHERE event_dates."EventId" = event."Id"
              AND event."Title" = format(
                  'Почасовые рынки криптовалют — %s UTC',
                  to_char(event_dates.observation_start AT TIME ZONE 'UTC', 'YYYY-MM-DD'));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            UPDATE markets AS market
            SET "Title" = format(
                'Будет ли цена закрытия %s выше цены открытия за период с %s UTC до %s UTC?',
                replace(job."Symbol", '-', '/'),
                to_char(job."ObservationStart" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'),
                to_char(job."ObservationEnd" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'))
            FROM hourly_market_jobs AS job
            WHERE job."MarketId" = market."Id"
              AND market."Title" = format(
                  'Будет ли цена закрытия %s выше цены открытия за час наблюдения?',
                  replace(job."Symbol", '-', '/'));

            WITH event_dates AS (
                SELECT job."EventId", min(job."ObservationStart") AS observation_start
                FROM hourly_market_jobs AS job
                GROUP BY job."EventId")
            UPDATE events AS event
            SET "Title" = format(
                'Почасовые рынки криптовалют — %s UTC',
                to_char(event_dates.observation_start AT TIME ZONE 'UTC', 'YYYY-MM-DD'))
            FROM event_dates
            WHERE event_dates."EventId" = event."Id"
              AND event."Title" = 'Почасовые рынки криптовалют';
            """);
    }
}
