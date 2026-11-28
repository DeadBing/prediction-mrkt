using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EconomicCalendarDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProviderPublishTime",
                table: "economic_releases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly[]>(
                name: "ReadableDates",
                table: "economic_calendar_sync_states",
                type: "date[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ScanEpoch",
                table: "economic_calendar_sync_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ScanStartedOn",
                table: "economic_calendar_sync_states",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly[]>(
                name: "ScannedDates",
                table: "economic_calendar_sync_states",
                type: "date[]",
                nullable: true);

            // Upgrade published, unresolved releases carrying the legacy machine-written drift diagnostic.
            // Leave all frozen boundaries, evidence and completed releases untouched.
            migrationBuilder.Sql("""
                WITH moved AS (
                    SELECT "Id", substring("ProviderDriftNote" from
                        'publish time moved from [^ ]+ to ([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+[+]00:00)') AS instant
                    FROM economic_releases
                    WHERE "PredictionEventId" IS NOT NULL AND "Status" <> 'Resolved' AND "ProviderDriftNote" IS NOT NULL
                )
                UPDATE economic_releases r SET "ProviderPublishTime" =
                    CASE WHEN pg_input_is_valid(m.instant, 'timestamptz') THEN m.instant::timestamptz END
                FROM moved m WHERE r."Id" = m."Id" AND m.instant IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM economic_releases WHERE "PredictionEventId" IS NOT NULL AND "Status" <> 'Resolved'
                        AND ("ProviderPublishTime" AT TIME ZONE 'America/New_York')::date <>
                            ("PublishTime" AT TIME ZONE 'America/New_York')::date) THEN
                        RAISE EXCEPTION 'Cannot downgrade while published releases need a rescheduled provider day';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "ProviderPublishTime",
                table: "economic_releases");

            migrationBuilder.DropColumn(
                name: "ReadableDates",
                table: "economic_calendar_sync_states");

            migrationBuilder.DropColumn(
                name: "ScanEpoch",
                table: "economic_calendar_sync_states");

            migrationBuilder.DropColumn(
                name: "ScanStartedOn",
                table: "economic_calendar_sync_states");

            migrationBuilder.DropColumn(
                name: "ScannedDates",
                table: "economic_calendar_sync_states");
        }
    }
}
