using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FootballOddsMarkets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "football_leagues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SportKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    TitleEn = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TitleRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_leagues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "football_matches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ExternalEventId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Sport = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SportKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    LeagueTitle = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    HomeTeam = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    AwayTeam = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CommenceTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SkipReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PredictionEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    Result = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    HomeScore = table.Column<int>(type: "integer", nullable: true),
                    AwayScore = table.Column<int>(type: "integer", nullable: true),
                    ProbabilitySource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ProviderDriftNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    VerificationSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    MarketsCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ScoreObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_football_matches", x => x.Id);
                    table.CheckConstraint("ck_football_matches_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_football_matches_resolved", "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"HomeScore\" IS NOT NULL AND \"AwayScore\" IS NOT NULL AND \"ScoreObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_football_matches_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_football_matches_score_range", "(\"HomeScore\" IS NULL OR \"HomeScore\" >= 0) AND (\"AwayScore\" IS NULL OR \"AwayScore\" >= 0)");
                    table.CheckConstraint("ck_football_matches_scores", "(\"HomeScore\" IS NULL) = (\"AwayScore\" IS NULL)");
                    table.CheckConstraint("ck_football_matches_sport", "\"Sport\" = 'soccer'");
                    table.CheckConstraint("ck_football_matches_status", "(\"Status\" = 'Discovered' AND \"PredictionEventId\" IS NULL) OR (\"Status\" <> 'Discovered' AND \"PredictionEventId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_football_matches_events_PredictionEventId",
                        column: x => x.PredictionEventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "football_odds_api_request_logs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    RequestType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SportKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    CreditsUsed = table.Column<int>(type: "integer", nullable: false),
                    CreditsRemaining = table.Column<int>(type: "integer", nullable: true),
                    CreditsUsedTotal = table.Column<int>(type: "integer", nullable: true),
                    Success = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    HttpStatus = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_odds_api_request_logs", x => x.Id);
                    table.CheckConstraint("ck_football_odds_api_request_logs_credits", "\"CreditsUsed\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "football_odds_monthly_credit_usage",
                columns: table => new
                {
                    UtcYear = table.Column<int>(type: "integer", nullable: false),
                    UtcMonth = table.Column<int>(type: "integer", nullable: false),
                    CreditsUsed = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_odds_monthly_credit_usage", x => new { x.UtcYear, x.UtcMonth });
                    table.CheckConstraint("ck_football_odds_monthly_credit_usage_month", "\"UtcMonth\" BETWEEN 1 AND 12");
                    table.CheckConstraint("ck_football_odds_monthly_credit_usage_used", "\"CreditsUsed\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "football_odds_sync_states",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextEligibleAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastCreditsRemaining = table.Column<int>(type: "integer", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_odds_sync_states", x => x.Id);
                    table.CheckConstraint("ck_football_odds_sync_attempts", "\"Attempts\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "football_match_markets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Variant = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_match_markets", x => x.Id);
                    table.CheckConstraint("ck_football_match_markets_resolved", "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_football_match_markets_football_matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "football_matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_match_markets_market_resolutions_ResolutionId",
                        column: x => x.ResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_match_markets_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "football_odds_quotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalEventId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Bookmaker = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Market = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Price = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    LastUpdate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_odds_quotes", x => x.Id);
                    table.CheckConstraint("ck_football_odds_quotes_price", "\"Price\" > 0");
                    table.ForeignKey(
                        name: "FK_football_odds_quotes_football_matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "football_matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_football_leagues_SortOrder",
                table: "football_leagues",
                column: "SortOrder");

            migrationBuilder.CreateIndex(
                name: "IX_football_leagues_SportKey",
                table: "football_leagues",
                column: "SportKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_football_match_markets_MarketId",
                table: "football_match_markets",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_football_match_markets_MatchId_Variant",
                table: "football_match_markets",
                columns: new[] { "MatchId", "Variant" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_football_match_markets_ResolutionId",
                table: "football_match_markets",
                column: "ResolutionId",
                unique: true,
                filter: "\"ResolutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_matches_CommenceTime",
                table: "football_matches",
                column: "CommenceTime");

            migrationBuilder.CreateIndex(
                name: "IX_football_matches_PredictionEventId",
                table: "football_matches",
                column: "PredictionEventId",
                unique: true,
                filter: "\"PredictionEventId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_matches_Provider_ExternalEventId",
                table: "football_matches",
                columns: new[] { "Provider", "ExternalEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_football_matches_Status_CommenceTime",
                table: "football_matches",
                columns: new[] { "Status", "CommenceTime" });

            migrationBuilder.CreateIndex(
                name: "IX_football_matches_Status_NextAttemptAt",
                table: "football_matches",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_football_odds_api_request_logs_RequestType_Timestamp",
                table: "football_odds_api_request_logs",
                columns: new[] { "RequestType", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_football_odds_api_request_logs_Timestamp",
                table: "football_odds_api_request_logs",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_football_odds_quotes_ExternalEventId",
                table: "football_odds_quotes",
                column: "ExternalEventId");

            migrationBuilder.CreateIndex(
                name: "IX_football_odds_quotes_MatchId_FetchedAt",
                table: "football_odds_quotes",
                columns: new[] { "MatchId", "FetchedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_football_odds_sync_states_Provider",
                table: "football_odds_sync_states",
                column: "Provider",
                unique: true);

            SeedMvpLeagues(migrationBuilder);
        }

        /// <summary>
        /// Bundesliga and UEFA Champions League are the only competitions the first release publishes.
        /// The table can grow later without a code change; these two rows must exist on a fresh database.
        /// </summary>
        private static void SeedMvpLeagues(MigrationBuilder migrationBuilder)
        {
            var seededAt = new DateTimeOffset(2026, 9, 11, 0, 0, 0, TimeSpan.Zero);
            migrationBuilder.InsertData(
                table: "football_leagues",
                columns: new[] { "Id", "SportKey", "TitleEn", "TitleRu", "IsActive", "SortOrder", "CreatedAt", "UpdatedAt" },
                values: new object[,]
                {
                    {
                        new Guid("6c1b0d2e-9a44-5f21-8c7d-0b3e4a5f6170"), "soccer_germany_bundesliga",
                        "Bundesliga", "Бундеслига", true, 10, seededAt, seededAt
                    },
                    {
                        new Guid("8d2c1e3f-0b55-5032-9d8e-1c4f5b607281"), "soccer_uefa_champs_league",
                        "UEFA Champions League", "Лига чемпионов УЕФА", true, 20, seededAt, seededAt
                    }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rolling back would drop the fixture rows that explain published football markets, and would leave
            // markets and resolutions behind carrying template and method values an older binary cannot
            // deserialise. There is no safe way to restore that, so the rollback fails closed instead.
            migrationBuilder.Sql("""
                DO $$
                DECLARE affected bigint;
                BEGIN
                    LOCK TABLE football_matches IN ACCESS EXCLUSIVE MODE;
                    LOCK TABLE football_match_markets IN ACCESS EXCLUSIVE MODE;
                    SELECT count(*) INTO affected FROM markets
                    WHERE "Template" = 'FootballMatch';
                    IF affected > 0 THEN
                        RAISE EXCEPTION
                            'Cannot roll back FootballOddsMarkets: % published football market(s) exist. Settle or cancel them and remove their rows before rolling back, otherwise their published economics lose the fixture data that explains them.', affected;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "football_leagues");

            migrationBuilder.DropTable(
                name: "football_match_markets");

            migrationBuilder.DropTable(
                name: "football_odds_api_request_logs");

            migrationBuilder.DropTable(
                name: "football_odds_monthly_credit_usage");

            migrationBuilder.DropTable(
                name: "football_odds_quotes");

            migrationBuilder.DropTable(
                name: "football_odds_sync_states");

            migrationBuilder.DropTable(
                name: "football_matches");
        }
    }
}
