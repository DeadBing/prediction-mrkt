using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditSafeguards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ledger_entries_ledger_journals_JournalId",
                table: "ledger_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_resolution_payouts_market_resolutions_ResolutionId",
                table: "resolution_payouts");

            migrationBuilder.DropIndex(
                name: "IX_automatic_execution_records_OrderId_FillId",
                table: "automatic_execution_records");

            migrationBuilder.AddColumn<Guid>(
                name: "SubmittedByAdminId",
                table: "verification_documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ObservedMaximumMagnitude",
                table: "natural_earthquake_occurrences",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(5,2)",
                oldPrecision: 5,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Magnitude",
                table: "natural_earthquake_observations",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(5,2)",
                oldPrecision: 5,
                oldScale: 2);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WithdrawnAt",
                table: "natural_earthquake_observations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "admin_sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AdminId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_admin_sessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_admin_sessions_admin_accounts_AdminId",
                        column: x => x.AdminId,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "automatic_loss_stops",
                columns: table => new
                {
                    ScopeKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TriggeredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_automatic_loss_stops", x => x.ScopeKey);
                });

            migrationBuilder.CreateTable(
                name: "football_protocols",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MatchId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_football_protocols", x => x.Id);
                    table.CheckConstraint("ck_football_protocol_confirm", "(\"ConfirmedBy\" IS NULL AND \"ConfirmedAt\" IS NULL) OR\n(\"ConfirmedBy\" IS NOT NULL AND \"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" <> \"ProposedBy\" AND \"SupersededAt\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_football_protocols_admin_accounts_ConfirmedBy",
                        column: x => x.ConfirmedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocols_admin_accounts_ProposedBy",
                        column: x => x.ProposedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_football_protocols_football_matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "football_matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_wallet_accounts_Kind",
                table: "wallet_accounts",
                column: "Kind",
                unique: true,
                filter: "\"Kind\" IN ('Treasury', 'TradingFeeRevenue')");

            migrationBuilder.CreateIndex(
                name: "IX_verification_documents_SubmittedByAdminId",
                table: "verification_documents",
                column: "SubmittedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_position_movements_FromAccountId_CreatedAt",
                table: "position_movements",
                columns: new[] { "FromAccountId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_position_movements_ToAccountId_CreatedAt",
                table: "position_movements",
                columns: new[] { "ToAccountId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_OccurredAt",
                table: "outbox_messages",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_orders_AccountId_CreatedAt_Id",
                table: "orders",
                columns: new[] { "AccountId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_AccountId_Status_CreatedAt",
                table: "orders",
                columns: new[] { "AccountId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_fills_BuyerAccountId_CreatedAt",
                table: "fills",
                columns: new[] { "BuyerAccountId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_fills_MakerOrderId",
                table: "fills",
                column: "MakerOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_fills_SellerAccountId_CreatedAt",
                table: "fills",
                columns: new[] { "SellerAccountId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_OrderId_FillId",
                table: "automatic_execution_records",
                columns: new[] { "OrderId", "FillId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_admin_sessions_AdminId",
                table: "admin_sessions",
                column: "AdminId");

            migrationBuilder.CreateIndex(
                name: "IX_admin_sessions_ExpiresAt",
                table: "admin_sessions",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocols_ConfirmedBy",
                table: "football_protocols",
                column: "ConfirmedBy");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocols_MatchId",
                table: "football_protocols",
                column: "MatchId",
                unique: true,
                filter: "\"SupersededAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_football_protocols_ProposedBy",
                table: "football_protocols",
                column: "ProposedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_fills_markets_MarketId",
                table: "fills",
                column: "MarketId",
                principalTable: "markets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_orders_MakerOrderId",
                table: "fills",
                column: "MakerOrderId",
                principalTable: "orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_orders_TakerOrderId",
                table: "fills",
                column: "TakerOrderId",
                principalTable: "orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_outcomes_OutcomeId",
                table: "fills",
                column: "OutcomeId",
                principalTable: "outcomes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_wallet_accounts_BuyerAccountId",
                table: "fills",
                column: "BuyerAccountId",
                principalTable: "wallet_accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_wallet_accounts_SellerAccountId",
                table: "fills",
                column: "SellerAccountId",
                principalTable: "wallet_accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ledger_entries_ledger_journals_JournalId",
                table: "ledger_entries",
                column: "JournalId",
                principalTable: "ledger_journals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_position_movements_outcomes_OutcomeId",
                table: "position_movements",
                column: "OutcomeId",
                principalTable: "outcomes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_position_movements_wallet_accounts_FromAccountId",
                table: "position_movements",
                column: "FromAccountId",
                principalTable: "wallet_accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_position_movements_wallet_accounts_ToAccountId",
                table: "position_movements",
                column: "ToAccountId",
                principalTable: "wallet_accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_resolution_payouts_market_resolutions_ResolutionId",
                table: "resolution_payouts",
                column: "ResolutionId",
                principalTable: "market_resolutions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_verification_documents_admin_accounts_SubmittedByAdminId",
                table: "verification_documents",
                column: "SubmittedByAdminId",
                principalTable: "admin_accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS premarex_pick_platform_slug ON whitelabels;
                DROP FUNCTION IF EXISTS premarex_pick_platform_slug();
                CREATE FUNCTION premarex_legacy_platform_client() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."AccountId" IS NULL THEN
                        PERFORM pg_advisory_xact_lock_shared(hashtextextended('prediction-market:platform-safety:v1',0));
                        IF NOT EXISTS (SELECT FROM platform_safety_state WHERE "Id"='3f33f3e2-7ac8-48cb-a31b-4642b43307d9' AND NOT "IsStopped") THEN
                            RAISE EXCEPTION 'Platform registration unavailable' USING ERRCODE='23514';
                        END IF;
                        IF NEW."Role"='Admin' THEN RAISE EXCEPTION 'Use administrator provisioning after the tenancy cutover'; END IF;
                        INSERT INTO accounts ("Id","Email","NormalizedEmail","PasswordLoginEnabled","PasswordHash","IsBlocked","CreatedAt","UpdatedAt")
                        VALUES (NEW."Id",NEW."Email",NEW."NormalizedEmail",NEW."PasswordLoginEnabled",NEW."PasswordHash",NEW."IsBlocked",NEW."CreatedAt",NEW."UpdatedAt");
                        NEW."AccountId":=NEW."Id";
                        NEW."WhiteLabelId":='6f1b8c9e-0000-4000-8000-000000000001';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER premarex_legacy_platform_client BEFORE INSERT ON users FOR EACH ROW EXECUTE FUNCTION premarex_legacy_platform_client();
                CREATE FUNCTION premarex_legacy_platform_profile() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."WhiteLabelId" IS NULL THEN SELECT "WhiteLabelId" INTO NEW."WhiteLabelId" FROM users WHERE "Id"=NEW."UserId"; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER premarex_legacy_platform_profile BEFORE INSERT ON user_profiles FOR EACH ROW EXECUTE FUNCTION premarex_legacy_platform_profile();
                CREATE FUNCTION premarex_require_regulation_score() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Method"='OddsApiScores' AND NEW."EvidenceJson"->>'Scope' IS DISTINCT FROM 'regulation-time' THEN
                        RAISE EXCEPTION 'Football score scope must be verified before resolution' USING ERRCODE='23514', CONSTRAINT='ck_regulation_score_scope';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER premarex_require_regulation_score BEFORE INSERT OR UPDATE OF "Method","EvidenceJson","Status"
                    ON market_resolutions FOR EACH ROW EXECUTE FUNCTION premarex_require_regulation_score();
                CREATE FUNCTION premarex_require_legacy_football_review() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" NOT IN ('Settled','Cancelled') AND NEW."Status" IN ('Settling','Settled','Cancelled') AND EXISTS (
                        SELECT 1 FROM market_resolutions b WHERE b."MarketId" = NEW."Id" AND b."Method"='OddsApiScores'
                            AND b."EvidenceJson"->>'Scope' IS DISTINCT FROM 'regulation-time'
                            AND NOT EXISTS (
                                SELECT 1 FROM football_match_markets l JOIN football_protocols p ON p."MatchId"=l."MatchId"
                                JOIN resolution_corrections c ON c."BaselineResolutionId"=b."Id" AND c."MarketId"=l."MarketId"
                                WHERE l."MarketId"=NEW."Id" AND p."ConfirmedAt" IS NOT NULL AND c."Status"='Confirmed'
                                    AND c."EvidenceJson"->>'Scope'='regulation-time' AND c."EvidenceJson"->>'OfficialProtocol'=p."Id"::text
                                    AND NOT EXISTS (SELECT 1 FROM resolution_corrections later WHERE later."MarketId"=c."MarketId"
                                        AND later."Status"='Confirmed' AND later."RevisionNumber">c."RevisionNumber"))
                    ) THEN
                        RAISE EXCEPTION 'Legacy live football result requires an approved regulation-time group protocol'
                            USING ERRCODE='23514', CONSTRAINT='ck_legacy_football_payout_protocol';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER premarex_require_legacy_football_review BEFORE UPDATE OF "Status" ON markets
                    FOR EACH ROW WHEN (OLD."Status" IS DISTINCT FROM NEW."Status") EXECUTE FUNCTION premarex_require_legacy_football_review();
                INSERT INTO automatic_loss_stops ("ScopeKey", "Reason", "TriggeredAt")
                SELECT DISTINCT ON (key) key, reason, occurred FROM (
                    SELECT CASE WHEN s."StopReason" IN ('automatic_global_daily_stop_loss','automatic_global_monthly_stop_loss')
                             THEN 'Global' ELSE 'Category:' || e."CategoryId"::text END AS key,
                           s."StopReason" AS reason, s."UpdatedAt" AS occurred
                    FROM automatic_market_states s JOIN markets m ON m."Id" = s."MarketId"
                    JOIN events e ON e."Id" = m."EventId"
                    WHERE s."StopReason" IN ('automatic_global_daily_stop_loss','automatic_global_monthly_stop_loss',
                        'automatic_category_daily_stop_loss','automatic_category_monthly_stop_loss')
                ) old ORDER BY key, occurred, reason ON CONFLICT DO NOTHING;

                UPDATE verification_documents d SET "SubmittedByAdminId" = evidence.actor
                FROM (
                    SELECT msg."PayloadJson"->>'entityId' AS document, min(a."Id"::text)::uuid AS actor
                    FROM outbox_messages msg JOIN admin_accounts a ON a."Id"::text = msg."PayloadJson"->>'actorId'
                    WHERE msg."Type" = 'admin.client-operation' AND msg."PayloadJson"->>'action' = 'document-upload'
                    GROUP BY msg."PayloadJson"->>'entityId' HAVING count(DISTINCT a."Id") = 1
                ) evidence
                WHERE d."Id"::text = evidence.document AND d."UserId" <> evidence.actor;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE admin_sessions, automatic_loss_stops, football_protocols, verification_documents,
                    markets, market_resolutions, natural_earthquake_occurrences, natural_earthquake_observations IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM market_resolutions b JOIN markets m ON m."Id"=b."MarketId"
                        WHERE b."Method"='OddsApiScores' AND b."Status"='Confirmed'
                            AND b."EvidenceJson"->>'Scope' IS DISTINCT FROM 'regulation-time'
                            AND m."Status" NOT IN ('Settled','Cancelled')) THEN
                        RAISE EXCEPTION 'Unpaid legacy football results require the regulation-time payout safeguard';
                    END IF;
                    IF EXISTS (SELECT FROM football_protocols) OR EXISTS (SELECT FROM automatic_loss_stops)
                        OR EXISTS (SELECT FROM admin_sessions WHERE "ExpiresAt" > now())
                        OR EXISTS (SELECT FROM verification_documents WHERE "SubmittedByAdminId" IS NOT NULL)
                        OR EXISTS (SELECT FROM natural_earthquake_observations WHERE "WithdrawnAt" IS NOT NULL OR "Magnitude" <> round("Magnitude",2))
                        OR EXISTS (SELECT FROM natural_earthquake_occurrences WHERE "ObservedMaximumMagnitude" <> round("ObservedMaximumMagnitude",2)) THEN
                        RAISE EXCEPTION 'Protected approval, session, trading or provider history exists; AuditSafeguards cannot be rolled back without discarding evidence';
                    END IF;
                END $$;
                DROP TRIGGER premarex_require_regulation_score ON market_resolutions;
                DROP FUNCTION premarex_require_regulation_score();
                DROP TRIGGER premarex_require_legacy_football_review ON markets;
                DROP FUNCTION premarex_require_legacy_football_review();
                DROP TRIGGER premarex_legacy_platform_profile ON user_profiles;
                DROP FUNCTION premarex_legacy_platform_profile();
                DROP TRIGGER premarex_legacy_platform_client ON users;
                DROP FUNCTION premarex_legacy_platform_client();
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_fills_markets_MarketId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_orders_MakerOrderId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_orders_TakerOrderId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_outcomes_OutcomeId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_wallet_accounts_BuyerAccountId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_wallet_accounts_SellerAccountId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_ledger_entries_ledger_journals_JournalId",
                table: "ledger_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_position_movements_outcomes_OutcomeId",
                table: "position_movements");

            migrationBuilder.DropForeignKey(
                name: "FK_position_movements_wallet_accounts_FromAccountId",
                table: "position_movements");

            migrationBuilder.DropForeignKey(
                name: "FK_position_movements_wallet_accounts_ToAccountId",
                table: "position_movements");

            migrationBuilder.DropForeignKey(
                name: "FK_resolution_payouts_market_resolutions_ResolutionId",
                table: "resolution_payouts");

            migrationBuilder.DropForeignKey(
                name: "FK_verification_documents_admin_accounts_SubmittedByAdminId",
                table: "verification_documents");

            migrationBuilder.DropTable(
                name: "admin_sessions");

            migrationBuilder.DropTable(
                name: "automatic_loss_stops");

            migrationBuilder.DropTable(
                name: "football_protocols");

            migrationBuilder.DropIndex(
                name: "IX_wallet_accounts_Kind",
                table: "wallet_accounts");

            migrationBuilder.DropIndex(
                name: "IX_verification_documents_SubmittedByAdminId",
                table: "verification_documents");

            migrationBuilder.DropIndex(
                name: "IX_position_movements_FromAccountId_CreatedAt",
                table: "position_movements");

            migrationBuilder.DropIndex(
                name: "IX_position_movements_ToAccountId_CreatedAt",
                table: "position_movements");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_OccurredAt",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_orders_AccountId_CreatedAt_Id",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_orders_AccountId_Status_CreatedAt",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_fills_BuyerAccountId_CreatedAt",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_MakerOrderId",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_SellerAccountId_CreatedAt",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_automatic_execution_records_OrderId_FillId",
                table: "automatic_execution_records");

            migrationBuilder.DropColumn(
                name: "SubmittedByAdminId",
                table: "verification_documents");

            migrationBuilder.DropColumn(
                name: "WithdrawnAt",
                table: "natural_earthquake_observations");

            migrationBuilder.AlterColumn<decimal>(
                name: "ObservedMaximumMagnitude",
                table: "natural_earthquake_occurrences",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Magnitude",
                table: "natural_earthquake_observations",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_OrderId_FillId",
                table: "automatic_execution_records",
                columns: new[] { "OrderId", "FillId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ledger_entries_ledger_journals_JournalId",
                table: "ledger_entries",
                column: "JournalId",
                principalTable: "ledger_journals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_resolution_payouts_market_resolutions_ResolutionId",
                table: "resolution_payouts",
                column: "ResolutionId",
                principalTable: "market_resolutions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
