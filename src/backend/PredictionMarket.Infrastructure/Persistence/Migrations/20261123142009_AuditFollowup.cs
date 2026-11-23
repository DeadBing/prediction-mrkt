using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditFollowup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "StoredInPrivateBucket",
                table: "verification_documents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "StopId",
                table: "automatic_loss_stops",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.AddColumn<Guid>(
                name: "IncidentId",
                table: "football_protocols",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_football_protocols_IncidentId",
                table: "football_protocols",
                column: "IncidentId");

            migrationBuilder.AddForeignKey(
                name: "FK_football_protocols_resolution_incidents_IncidentId",
                table: "football_protocols",
                column: "IncidentId",
                principalTable: "resolution_incidents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateTable(
                name: "football_protocol_revisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalProtocolId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionNumber = table.Column<int>(type: "integer", nullable: false),
                    HomeScore = table.Column<int>(type: "integer", nullable: false),
                    AwayScore = table.Column<int>(type: "integer", nullable: false),
                    SourceUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_football_protocol_revisions", x => x.Id);
                    table.CheckConstraint("ck_football_protocol_revision_chain", "(\"RevisionNumber\" = 1 AND \"PreviousRevisionId\" IS NULL) OR\n(\"RevisionNumber\" > 1 AND \"PreviousRevisionId\" IS NOT NULL AND \"PreviousRevisionId\" <> \"Id\")");
                    table.CheckConstraint("ck_football_protocol_revision_confirmed", "(\"ConfirmedBy\" IS NULL AND \"ConfirmedAt\" IS NULL) OR\n(\"ConfirmedBy\" IS NOT NULL AND \"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" <> \"ProposedBy\" AND \"SupersededAt\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_admin_accounts_ConfirmedBy",
                        column: x => x.ConfirmedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_admin_accounts_ProposedBy",
                        column: x => x.ProposedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_football_matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "football_matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_football_protocol_revisions_Pre~",
                        column: x => x.PreviousRevisionId,
                        principalTable: "football_protocol_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_football_protocols_OriginalProt~",
                        column: x => x.OriginalProtocolId,
                        principalTable: "football_protocols",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocol_revisions_resolution_incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "resolution_incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_verification_private_bucket",
                table: "verification_documents",
                sql: "NOT \"StoredInPrivateBucket\" OR \"StoredSha256\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_ConfirmedBy",
                table: "football_protocol_revisions",
                column: "ConfirmedBy");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_IncidentId",
                table: "football_protocol_revisions",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_MatchId",
                table: "football_protocol_revisions",
                column: "MatchId",
                unique: true,
                filter: "\"ConfirmedAt\" IS NULL AND \"SupersededAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_MatchId_RevisionNumber",
                table: "football_protocol_revisions",
                columns: new[] { "MatchId", "RevisionNumber" },
                unique: true,
                filter: "\"SupersededAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_OriginalProtocolId",
                table: "football_protocol_revisions",
                column: "OriginalProtocolId");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_PreviousRevisionId",
                table: "football_protocol_revisions",
                column: "PreviousRevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocol_revisions_ProposedBy",
                table: "football_protocol_revisions",
                column: "ProposedBy");

            migrationBuilder.Sql("""
                CREATE FUNCTION premarex_require_protocol_incident_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NOT EXISTS (
                    SELECT 1 FROM resolution_incidents i
                    JOIN resolution_corrections c ON c."Id" = i."ResolvedByResolutionId"
                    JOIN football_match_markets l ON l."MarketId" = i."MarketId"
                    WHERE i."Id" = NEW."IncidentId" AND i."Status" = 'Resolved' AND l."MatchId" = NEW."MatchId"
                      AND c."MarketId" = i."MarketId" AND c."IncidentId" = i."Id" AND c."Status" = 'Confirmed'
                      AND c."EvidenceJson"->>'OfficialProtocol' = NEW."Id"::text
                      AND c."EvidenceJson"->>'IncidentId' = i."Id"::text
                  ) THEN
                    RAISE EXCEPTION 'Incident-bound football protocol requires confirmed incident evidence'
                      USING ERRCODE = '23514', CONSTRAINT = 'ck_football_protocol_incident_evidence';
                  END IF;
                  RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER premarex_require_protocol_incident_evidence
                  AFTER INSERT OR UPDATE OF "ConfirmedAt" ON football_protocols
                  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                  WHEN (NEW."IncidentId" IS NOT NULL AND NEW."ConfirmedAt" IS NOT NULL)
                  EXECUTE FUNCTION premarex_require_protocol_incident_evidence();
                """);

            // Preserve latches recorded on market states by earlier writers, including during rollout.
            migrationBuilder.Sql("""
                CREATE FUNCTION premarex_loss_stop_scope(reason text, category_id uuid, market_id uuid)
                RETURNS text LANGUAGE sql IMMUTABLE AS $$
                  SELECT CASE
                    WHEN reason IN ('automatic_global_daily_stop_loss', 'automatic_global_monthly_stop_loss') THEN 'Global'
                    WHEN reason IN ('automatic_category_daily_stop_loss', 'automatic_category_monthly_stop_loss') THEN 'Category:' || category_id::text
                    WHEN reason IN ('automatic_market_daily_stop_loss', 'automatic_market_monthly_stop_loss') THEN 'Market:' || market_id::text
                  END;
                $$;

                CREATE FUNCTION premarex_adopt_market_loss_stop() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  INSERT INTO automatic_loss_stops ("ScopeKey", "Reason", "TriggeredAt")
                  SELECT stop.scope, stop.reason, stop.occurred FROM (
                    SELECT premarex_loss_stop_scope(s."StopReason", e."CategoryId", s."MarketId") AS scope,
                      s."StopReason" AS reason, s."UpdatedAt" AS occurred
                    FROM automatic_market_states s
                    JOIN markets m ON m."Id" = s."MarketId"
                    JOIN events e ON e."Id" = m."EventId"
                    WHERE s."MarketId" = NEW."MarketId"
                  ) stop WHERE stop.scope IS NOT NULL
                  ON CONFLICT ("ScopeKey") DO NOTHING;
                  RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER premarex_adopt_market_loss_stop
                  AFTER INSERT OR UPDATE OF "StopReason" ON automatic_market_states
                  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW."StopReason" IS NOT NULL)
                  EXECUTE FUNCTION premarex_adopt_market_loss_stop();

                INSERT INTO automatic_loss_stops ("ScopeKey", "Reason", "TriggeredAt")
                SELECT DISTINCT ON (stop.scope) stop.scope, stop.reason, stop.occurred FROM (
                  SELECT premarex_loss_stop_scope(s."StopReason", e."CategoryId", s."MarketId") AS scope,
                    s."StopReason" AS reason, s."UpdatedAt" AS occurred
                  FROM automatic_market_states s
                  JOIN markets m ON m."Id" = s."MarketId"
                  JOIN events e ON e."Id" = m."EventId"
                  WHERE s."StopReason" IS NOT NULL
                ) stop WHERE stop.scope IS NOT NULL
                ORDER BY stop.scope, stop.occurred, stop.reason ON CONFLICT ("ScopeKey") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE football_protocols, football_protocol_revisions, verification_documents IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                  IF EXISTS (SELECT FROM football_protocol_revisions)
                    OR EXISTS (SELECT FROM football_protocols WHERE "IncidentId" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Football protocol revision history exists; retain the revision schema';
                  END IF;
                  IF EXISTS (SELECT FROM verification_documents WHERE "StoredInPrivateBucket") THEN
                    RAISE EXCEPTION 'KYC documents use the private bucket; restore verified legacy copies before downgrading';
                  END IF;
                END $$;
                DROP TRIGGER premarex_require_protocol_incident_evidence ON football_protocols;
                DROP FUNCTION premarex_require_protocol_incident_evidence();
                DROP TRIGGER premarex_adopt_market_loss_stop ON automatic_market_states;
                DROP FUNCTION premarex_adopt_market_loss_stop();
                DROP FUNCTION premarex_loss_stop_scope(text, uuid, uuid);
                """);
            migrationBuilder.DropTable(
                name: "football_protocol_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_verification_private_bucket",
                table: "verification_documents");

            migrationBuilder.DropColumn(
                name: "StoredInPrivateBucket",
                table: "verification_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_football_protocols_resolution_incidents_IncidentId",
                table: "football_protocols");

            migrationBuilder.DropIndex(
                name: "IX_football_protocols_IncidentId",
                table: "football_protocols");

            migrationBuilder.DropColumn(
                name: "IncidentId",
                table: "football_protocols");

            migrationBuilder.DropColumn(
                name: "StopId",
                table: "automatic_loss_stops");
        }
    }
}
