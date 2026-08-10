using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HourlyCryptoAutomation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Handle",
                table: "user_profiles",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.Sql("UPDATE user_profiles SET \"Handle\" = 'user_' || LEFT(REPLACE(\"UserId\"::text, '-', ''), 8) WHERE \"Handle\" IS NULL;");

            migrationBuilder.AlterColumn<string>(
                name: "Handle",
                table: "user_profiles",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24,
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "hourly_market_jobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AutomationKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ObservationStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ObservationEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hourly_market_jobs", x => x.Id);
                    table.CheckConstraint("ck_hourly_jobs_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_hourly_jobs_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_hourly_jobs_window", "\"ObservationEnd\" = \"ObservationStart\" + interval '1 hour'");
                    table.ForeignKey(
                        name: "FK_hourly_market_jobs_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_hourly_market_jobs_market_resolutions_ResolutionId",
                        column: x => x.ResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_hourly_market_jobs_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reference_candles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Low = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    High = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Open = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Close = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Volume = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: false),
                    SourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    RetrievedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reference_candles", x => x.Id);
                    table.CheckConstraint("ck_reference_candles_values", "\"Open\" > 0 AND \"Close\" > 0 AND \"Low\" > 0 AND \"High\" >= \"Low\" AND \"High\" >= GREATEST(\"Open\", \"Close\") AND \"Low\" <= LEAST(\"Open\", \"Close\") AND \"Volume\" >= 0");
                    table.CheckConstraint("ck_reference_candles_window", "\"WindowEnd\" = \"WindowStart\" + interval '1 hour'");
                    table.ForeignKey(
                        name: "FK_reference_candles_hourly_market_jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "hourly_market_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_reference_candles_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_user_profiles_Handle",
                table: "user_profiles",
                column: "Handle",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_AutomationKey",
                table: "hourly_market_jobs",
                column: "AutomationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_EventId",
                table: "hourly_market_jobs",
                column: "EventId");

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_MarketId",
                table: "hourly_market_jobs",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_ResolutionId",
                table: "hourly_market_jobs",
                column: "ResolutionId",
                unique: true,
                filter: "\"ResolutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_Status_NextAttemptAt",
                table: "hourly_market_jobs",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_hourly_market_jobs_Symbol_ObservationStart",
                table: "hourly_market_jobs",
                columns: new[] { "Symbol", "ObservationStart" });

            migrationBuilder.CreateIndex(
                name: "IX_reference_candles_JobId",
                table: "reference_candles",
                column: "JobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_reference_candles_MarketId",
                table: "reference_candles",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_reference_candles_Provider_Symbol_WindowStart",
                table: "reference_candles",
                columns: new[] { "Provider", "Symbol", "WindowStart" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reference_candles");

            migrationBuilder.DropTable(
                name: "hourly_market_jobs");

            migrationBuilder.DropIndex(
                name: "IX_user_profiles_Handle",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "Handle",
                table: "user_profiles");
        }
    }
}
