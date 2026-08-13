using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ForexCfdAutomation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_reference_candles_window",
                table: "reference_candles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_hourly_jobs_window",
                table: "hourly_market_jobs");

            migrationBuilder.AddColumn<string>(
                name: "Interval",
                table: "reference_candles",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "1h");

            migrationBuilder.AddColumn<string>(
                name: "Period",
                table: "hourly_market_jobs",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "1h");

            migrationBuilder.CreateTable(
                name: "quote_candles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Interval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Open = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    High = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Low = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Close = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Volume = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RetrievedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quote_candles", x => x.Id);
                    table.CheckConstraint("ck_quote_candles_interval", "\"Interval\" IN ('15m', '1h', '4h', '1d', '1mo')");
                    table.CheckConstraint("ck_quote_candles_values", "\"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND (\"Volume\" IS NULL OR \"Volume\" >= 0)");
                    table.CheckConstraint("ck_quote_candles_window", "(\"Interval\" = '15m' AND EXTRACT(SECOND FROM \"WindowStart\" AT TIME ZONE 'UTC') = 0 AND MOD(EXTRACT(MINUTE FROM \"WindowStart\" AT TIME ZONE 'UTC')::int, 15) = 0 AND \"WindowEnd\" = \"WindowStart\" + interval '15 minutes') OR (\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '4h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND MOD(EXTRACT(HOUR FROM \"WindowStart\" AT TIME ZONE 'UTC')::int, 4) = 0 AND \"WindowEnd\" = \"WindowStart\" + interval '4 hours') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_reference_candles_interval",
                table: "reference_candles",
                sql: "\"Interval\" IN ('1h', '1d', '1mo', '1y')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reference_candles_window",
                table: "reference_candles",
                sql: "(\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month') OR (\"Interval\" = '1y' AND \"WindowStart\" = (date_trunc('year', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 year')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_hourly_jobs_period",
                table: "hourly_market_jobs",
                sql: "\"Period\" IN ('1h', '1d', '1mo', '1y')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_hourly_jobs_window",
                table: "hourly_market_jobs",
                sql: "(\"Period\" = '1h' AND \"ObservationStart\" = (date_trunc('hour', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 hour') OR (\"Period\" = '1d' AND \"ObservationStart\" = (date_trunc('day', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 day') OR (\"Period\" = '1mo' AND \"ObservationStart\" = (date_trunc('month', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 month') OR (\"Period\" = '1y' AND \"ObservationStart\" = (date_trunc('year', \"ObservationStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"ObservationEnd\" = \"ObservationStart\" + interval '1 year')");

            migrationBuilder.CreateIndex(
                name: "IX_quote_candles_Provider_Symbol_Interval_WindowStart",
                table: "quote_candles",
                columns: new[] { "Provider", "Symbol", "Interval", "WindowStart" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quote_candles_Symbol_Interval_WindowStart",
                table: "quote_candles",
                columns: new[] { "Symbol", "Interval", "WindowStart" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE hourly_market_jobs IN ACCESS EXCLUSIVE MODE;
                LOCK TABLE reference_candles IN ACCESS EXCLUSIVE MODE;
                LOCK TABLE quote_candles IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM hourly_market_jobs WHERE "Period" <> '1h')
                       OR EXISTS (SELECT 1 FROM reference_candles WHERE "Interval" <> '1h')
                       OR EXISTS (SELECT 1 FROM quote_candles)
                    THEN
                        RAISE EXCEPTION 'Cannot roll back ForexCfdAutomation while non-hourly jobs, reference candles, or quote history exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "quote_candles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reference_candles_interval",
                table: "reference_candles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_reference_candles_window",
                table: "reference_candles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_hourly_jobs_period",
                table: "hourly_market_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_hourly_jobs_window",
                table: "hourly_market_jobs");

            migrationBuilder.DropColumn(
                name: "Interval",
                table: "reference_candles");

            migrationBuilder.DropColumn(
                name: "Period",
                table: "hourly_market_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_reference_candles_window",
                table: "reference_candles",
                sql: "\"WindowEnd\" = \"WindowStart\" + interval '1 hour'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_hourly_jobs_window",
                table: "hourly_market_jobs",
                sql: "\"ObservationEnd\" = \"ObservationStart\" + interval '1 hour'");
        }
    }
}
