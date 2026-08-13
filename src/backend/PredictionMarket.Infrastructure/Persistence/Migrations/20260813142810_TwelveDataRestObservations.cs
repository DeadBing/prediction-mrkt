using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TwelveDataRestObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "twelve_data_rest_observations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Interval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SeriesFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CandleCount = table.Column<int>(type: "integer", nullable: false),
                    Open = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    High = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Low = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Close = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Volume = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    EvidenceSource = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_twelve_data_rest_observations", x => x.Id);
                    table.CheckConstraint("ck_twelve_data_rest_observations_fingerprint", "length(\"SeriesFingerprint\") = 64 AND \"SeriesFingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_twelve_data_rest_observations_interval", "\"Interval\" IN ('1h', '1d', '1mo', '1y')");
                    table.CheckConstraint("ck_twelve_data_rest_observations_values", "\"CandleCount\" > 0 AND \"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND \"Volume\" >= 0");
                    table.CheckConstraint("ck_twelve_data_rest_observations_window", "(\"Interval\" = '1h' AND \"WindowStart\" = (date_trunc('hour', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 hour') OR (\"Interval\" = '1d' AND \"WindowStart\" = (date_trunc('day', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 day') OR (\"Interval\" = '1mo' AND \"WindowStart\" = (date_trunc('month', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 month') OR (\"Interval\" = '1y' AND \"WindowStart\" = (date_trunc('year', \"WindowStart\" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC') AND \"WindowEnd\" = \"WindowStart\" + interval '1 year')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_twelve_data_rest_observations_Symbol_Interval_WindowStart_W~",
                table: "twelve_data_rest_observations",
                columns: new[] { "Symbol", "Interval", "WindowStart", "WindowEnd", "ObservedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE twelve_data_rest_observations IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM twelve_data_rest_observations) THEN
                        RAISE EXCEPTION 'Cannot roll back TwelveDataRestObservations while REST observations exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "twelve_data_rest_observations");
        }
    }
}
