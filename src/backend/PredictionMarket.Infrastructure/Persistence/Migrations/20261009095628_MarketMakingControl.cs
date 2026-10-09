using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketMakingControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Old binaries also observe OFF throughout the rolling upgrade; economic history remains intact.
            migrationBuilder.Sql("UPDATE market_maker_configs SET \"Enabled\" = FALSE WHERE \"Enabled\";");
            migrationBuilder.DropCheckConstraint(
                name: "ck_mm_capital_approval",
                table: "market_maker_capital_proposals");

            migrationBuilder.AddColumn<bool>(
                name: "IsSuperAdmin",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "PnlBasisVersion",
                table: "market_maker_capital",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "market_making_settings_history",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    BeforeJson = table.Column<string>(type: "text", nullable: false),
                    AfterJson = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_making_settings_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_market_making_settings_history_users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "risk_profiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CapitalAtoms = table.Column<long>(type: "bigint", nullable: true),
                    GlobalRiskLimitAtoms = table.Column<long>(type: "bigint", nullable: true),
                    EventRiskLimitAtoms = table.Column<long>(type: "bigint", nullable: true),
                    DailyVolumeLimitAtoms = table.Column<long>(type: "bigint", nullable: true),
                    MonthlyVolumeLimitAtoms = table.Column<long>(type: "bigint", nullable: true),
                    MaxOrderSizeAtoms = table.Column<long>(type: "bigint", nullable: true),
                    DailyStopLossAtoms = table.Column<long>(type: "bigint", nullable: true),
                    MonthlyStopLossAtoms = table.Column<long>(type: "bigint", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_risk_profiles", x => x.Id);
                    table.CheckConstraint("ck_risk_profile_amounts", "\"Version\" > 0 AND (\"CapitalAtoms\" IS NULL OR \"CapitalAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"GlobalRiskLimitAtoms\" IS NULL OR \"GlobalRiskLimitAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"EventRiskLimitAtoms\" IS NULL OR \"EventRiskLimitAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"DailyVolumeLimitAtoms\" IS NULL OR \"DailyVolumeLimitAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"MonthlyVolumeLimitAtoms\" IS NULL OR \"MonthlyVolumeLimitAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"MaxOrderSizeAtoms\" IS NULL OR \"MaxOrderSizeAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"DailyStopLossAtoms\" IS NULL OR \"DailyStopLossAtoms\" BETWEEN 0 AND 9000000000000000) AND (\"MonthlyStopLossAtoms\" IS NULL OR \"MonthlyStopLossAtoms\" BETWEEN 0 AND 9000000000000000)");
                    table.CheckConstraint("ck_risk_profile_global", "\"CategoryId\" IS NOT NULL OR (\"CapitalAtoms\" IS NOT NULL AND \"GlobalRiskLimitAtoms\" IS NOT NULL AND \"EventRiskLimitAtoms\" IS NOT NULL AND \"DailyVolumeLimitAtoms\" IS NOT NULL AND \"MonthlyVolumeLimitAtoms\" IS NOT NULL AND \"MaxOrderSizeAtoms\" IS NOT NULL AND \"DailyStopLossAtoms\" IS NOT NULL AND \"MonthlyStopLossAtoms\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_risk_profiles_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_risk_profiles_users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "market_making_category_settings",
                columns: table => new
                {
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    RiskProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    StopReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DailyPausedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_making_category_settings", x => x.CategoryId);
                    table.ForeignKey(
                        name: "FK_market_making_category_settings_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_making_category_settings_risk_profiles_RiskProfileId",
                        column: x => x.RiskProfileId,
                        principalTable: "risk_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "system_trading_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    RiskProfileId = table.Column<Guid>(type: "uuid", nullable: true),
                    QuoteLevels = table.Column<int>(type: "integer", nullable: false),
                    BaseQuoteSize = table.Column<long>(type: "bigint", nullable: false),
                    StopReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DailyPausedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_trading_settings", x => x.Id);
                    table.CheckConstraint("ck_system_trading_settings", "\"Id\" = 1 AND \"Mode\" IN ('EXCHANGE_ONLY', 'EXCHANGE_WITH_MM') AND \"Revision\" >= 0 AND \"QuoteLevels\" BETWEEN 1 AND 10 AND \"BaseQuoteSize\" BETWEEN 1 AND 1000000 AND (\"Mode\" = 'EXCHANGE_ONLY' OR \"RiskProfileId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_system_trading_settings_risk_profiles_RiskProfileId",
                        column: x => x.RiskProfileId,
                        principalTable: "risk_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "system_trading_settings",
                columns: new[] { "Id", "BaseQuoteSize", "DailyPausedUntil", "Mode", "QuoteLevels", "Revision", "RiskProfileId", "StopReason", "UpdatedAt" },
                values: new object[] { 1, 4L, null, "EXCHANGE_ONLY", 3, 0L, null, null, new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });

            migrationBuilder.AddCheckConstraint(
                name: "ck_mm_capital_approval",
                table: "market_maker_capital_proposals",
                sql: "\"ExpectedRevision\" >= 0 AND ((\"ConfirmedAt\" IS NULL AND \"ConfirmedBy\" IS NULL) OR (\"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" IS NOT NULL AND \"CancelledAt\" IS NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_market_making_category_settings_RiskProfileId",
                table: "market_making_category_settings",
                column: "RiskProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_market_making_settings_history_ActorId",
                table: "market_making_settings_history",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_market_making_settings_history_Revision",
                table: "market_making_settings_history",
                column: "Revision",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_risk_profiles_CategoryId_Version",
                table: "risk_profiles",
                columns: new[] { "CategoryId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_risk_profiles_CreatedBy",
                table: "risk_profiles",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_risk_profiles_Version",
                table: "risk_profiles",
                column: "Version",
                unique: true,
                filter: "\"CategoryId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_system_trading_settings_RiskProfileId",
                table: "system_trading_settings",
                column: "RiskProfileId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE system_trading_settings, market_making_category_settings, risk_profiles,
                    market_making_settings_history, users, market_maker_capital,
                    market_maker_capital_proposals IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM system_trading_settings WHERE "Revision" > 0 OR "Mode" <> 'EXCHANGE_ONLY')
                        OR EXISTS (SELECT 1 FROM risk_profiles)
                        OR EXISTS (SELECT 1 FROM market_making_settings_history)
                        OR EXISTS (SELECT 1 FROM market_making_category_settings)
                        OR EXISTS (SELECT 1 FROM users WHERE "IsSuperAdmin")
                        OR EXISTS (SELECT 1 FROM market_maker_capital WHERE "PnlBasisVersion" > 0)
                        OR EXISTS (SELECT 1 FROM market_maker_capital_proposals WHERE "ConfirmedBy" = "ProposedBy") THEN
                        RAISE EXCEPTION 'Cannot roll back MarketMakingControl after configuration, authority, accounting or approval history exists; use a compatible forward repair.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "market_making_category_settings");

            migrationBuilder.DropTable(
                name: "market_making_settings_history");

            migrationBuilder.DropTable(
                name: "system_trading_settings");

            migrationBuilder.DropTable(
                name: "risk_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_mm_capital_approval",
                table: "market_maker_capital_proposals");

            migrationBuilder.DropColumn(
                name: "IsSuperAdmin",
                table: "users");

            migrationBuilder.DropColumn(
                name: "PnlBasisVersion",
                table: "market_maker_capital");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mm_capital_approval",
                table: "market_maker_capital_proposals",
                sql: "\"ExpectedRevision\" >= 0 AND ((\"ConfirmedAt\" IS NULL AND \"ConfirmedBy\" IS NULL) OR (\"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" IS NOT NULL AND \"ConfirmedBy\" <> \"ProposedBy\" AND \"CancelledAt\" IS NULL))");
        }
    }
}
