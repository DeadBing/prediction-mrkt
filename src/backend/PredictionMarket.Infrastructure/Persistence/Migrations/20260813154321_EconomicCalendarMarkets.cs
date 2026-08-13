using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EconomicCalendarMarkets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "economic_calendar_sync_states",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CompletedEpoch = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_economic_calendar_sync_states", x => x.Id);
                    table.CheckConstraint("ck_economic_calendar_sync_attempts", "\"Attempts\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "economic_releases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EventName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Country = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Currency = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    EventType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PublishTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ForecastValueRaw = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ForecastValueNum = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    PreviousValueRaw = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PreviousValueNum = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    ActualValueRaw = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ActualValueNum = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    ObservedPreviousValueRaw = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ObservedPreviousValueNum = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SkipReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PredictionEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    Result = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    EpsilonUsed = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    ProviderDriftNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    VerificationSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    MarketsCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ActualObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LastSyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_economic_releases", x => x.Id);
                    table.CheckConstraint("ck_economic_releases_actual", "(\"ActualValueRaw\" IS NULL) = (\"ActualValueNum\" IS NULL)");
                    table.CheckConstraint("ck_economic_releases_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_economic_releases_epsilon", "\"EpsilonUsed\" IS NULL OR \"EpsilonUsed\" >= 0");
                    table.CheckConstraint("ck_economic_releases_market_group", "\"PredictionEventId\" IS NULL OR (\"ForecastValueNum\" IS NOT NULL AND \"PreviousValueNum\" IS NOT NULL AND \"EpsilonUsed\" IS NOT NULL)");
                    table.CheckConstraint("ck_economic_releases_resolved", "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"ActualValueNum\" IS NOT NULL AND \"EpsilonUsed\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_economic_releases_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_economic_releases_status", "(\"Status\" = 'Discovered' AND \"PredictionEventId\" IS NULL) OR (\"Status\" <> 'Discovered' AND \"PredictionEventId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_economic_releases_events_PredictionEventId",
                        column: x => x.PredictionEventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "economic_release_markets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Variant = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_economic_release_markets", x => x.Id);
                    table.CheckConstraint("ck_economic_release_markets_resolved", "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_economic_release_markets_economic_releases_ReleaseId",
                        column: x => x.ReleaseId,
                        principalTable: "economic_releases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_economic_release_markets_market_resolutions_ResolutionId",
                        column: x => x.ResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_economic_release_markets_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_economic_calendar_sync_states_Provider",
                table: "economic_calendar_sync_states",
                column: "Provider",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_release_markets_MarketId",
                table: "economic_release_markets",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_release_markets_ReleaseId_Variant",
                table: "economic_release_markets",
                columns: new[] { "ReleaseId", "Variant" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_release_markets_ResolutionId",
                table: "economic_release_markets",
                column: "ResolutionId",
                unique: true,
                filter: "\"ResolutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_economic_releases_PredictionEventId",
                table: "economic_releases",
                column: "PredictionEventId",
                unique: true,
                filter: "\"PredictionEventId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_economic_releases_Provider_ExternalId",
                table: "economic_releases",
                columns: new[] { "Provider", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_releases_PublishTime",
                table: "economic_releases",
                column: "PublishTime");

            migrationBuilder.CreateIndex(
                name: "IX_economic_releases_Status_NextAttemptAt",
                table: "economic_releases",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_releases_Status_PublishTime",
                table: "economic_releases",
                columns: new[] { "Status", "PublishTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Once a release owns markets, these tables hold the only record of the frozen basis those markets were
            // resolved against, and the markets themselves carry a template value an older binary cannot read.
            // Rollback therefore fails closed instead of deleting published economic history.
            migrationBuilder.Sql(
                """
                LOCK TABLE economic_releases IN ACCESS EXCLUSIVE MODE;
                LOCK TABLE economic_release_markets IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM economic_releases WHERE "PredictionEventId" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM economic_release_markets) THEN
                        RAISE EXCEPTION 'Cannot drop the economic-calendar tables while released markets depend on their frozen forecast, previous and actual evidence.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "economic_calendar_sync_states");

            migrationBuilder.DropTable(
                name: "economic_release_markets");

            migrationBuilder.DropTable(
                name: "economic_releases");
        }
    }
}
