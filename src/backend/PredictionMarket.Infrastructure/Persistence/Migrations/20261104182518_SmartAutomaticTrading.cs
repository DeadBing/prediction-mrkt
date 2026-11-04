using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SmartAutomaticTrading : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "MarketId",
                table: "trading_fee_profiles",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "trading_fee_profiles",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "ProbabilityWeighted");

            migrationBuilder.AddColumn<string>(
                name: "FeeModel",
                table: "orders",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FeeProfileId",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FeeProfileRevision",
                table: "orders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SnapshotMakerFeeRate",
                table: "orders",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SnapshotTakerFeeRate",
                table: "orders",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BuyerAppliedFeeRate",
                table: "fills",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BuyerFeeModel",
                table: "fills",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BuyerFeeProfileId",
                table: "fills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BuyerFeeProfileRevision",
                table: "fills",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SellerAppliedFeeRate",
                table: "fills",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SellerFeeModel",
                table: "fills",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SellerFeeProfileId",
                table: "fills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SellerFeeProfileRevision",
                table: "fills",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "automatic_execution_records",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    FillId = table.Column<Guid>(type: "uuid", nullable: true),
                    LiquiditySource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OutcomeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Side = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    PriceAtoms = table.Column<int>(type: "integer", nullable: false),
                    GrossAtoms = table.Column<long>(type: "bigint", nullable: false),
                    FeeAtoms = table.Column<long>(type: "bigint", nullable: false),
                    YesPriceBeforeAtoms = table.Column<int>(type: "integer", nullable: false),
                    YesPriceAfterAtoms = table.Column<int>(type: "integer", nullable: false),
                    RiskBeforeAtoms = table.Column<long>(type: "bigint", nullable: false),
                    RiskAfterAtoms = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    MmStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_automatic_execution_records", x => x.Id);
                    table.CheckConstraint("ck_automatic_execution_amounts", "\"Quantity\" >= 0 AND \"GrossAtoms\" >= 0 AND \"FeeAtoms\" >= 0 AND \"RiskBeforeAtoms\" >= 0 AND \"RiskAfterAtoms\" >= 0");
                    table.ForeignKey(
                        name: "FK_automatic_execution_records_fills_FillId",
                        column: x => x.FillId,
                        principalTable: "fills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_automatic_execution_records_orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "automatic_market_states",
                columns: table => new
                {
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    YesOutcomeId = table.Column<Guid>(type: "uuid", nullable: false),
                    NoOutcomeId = table.Column<Guid>(type: "uuid", nullable: false),
                    B = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    InitialYesPriceBps = table.Column<int>(type: "integer", nullable: false),
                    NetYesContracts = table.Column<long>(type: "bigint", nullable: false),
                    NetNoContracts = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StopReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_automatic_market_states", x => x.MarketId);
                    table.CheckConstraint("ck_automatic_state_parameters", "\"B\" > 0 AND \"InitialYesPriceBps\" BETWEEN 100 AND 9900 AND \"YesOutcomeId\" <> \"NoOutcomeId\"");
                    table.CheckConstraint("ck_automatic_state_revision", "\"Revision\" >= 0");
                    table.ForeignKey(
                        name: "FK_automatic_market_states_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "automatic_trading_profiles",
                columns: table => new
                {
                    ScopeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ScopeId = table.Column<Guid>(type: "uuid", nullable: true),
                    OverridesJson = table.Column<string>(type: "jsonb", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_automatic_trading_profiles", x => x.ScopeKey);
                });

            migrationBuilder.CreateTable(
                name: "automatic_trading_settings_history",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScopeKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    BeforeJson = table.Column<string>(type: "jsonb", nullable: false),
                    AfterJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_automatic_trading_settings_history", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_trading_fee_profiles_MarketId",
                table: "trading_fee_profiles",
                column: "MarketId");

            migrationBuilder.CreateIndex(
                name: "IX_orders_FeeProfileId",
                table: "orders",
                column: "FeeProfileId");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_fee_snapshot",
                table: "orders",
                sql: "(\"FeeProfileId\" IS NULL AND \"FeeProfileRevision\" IS NULL AND \"FeeModel\" IS NULL AND \"SnapshotTakerFeeRate\" IS NULL AND \"SnapshotMakerFeeRate\" IS NULL) OR (\"FeeProfileId\" IS NOT NULL AND \"FeeProfileRevision\" IS NOT NULL AND \"FeeModel\" IS NOT NULL AND \"SnapshotTakerFeeRate\" IS NOT NULL AND \"SnapshotMakerFeeRate\" IS NOT NULL AND \"SnapshotTakerFeeRate\" BETWEEN 0 AND 1 AND \"SnapshotMakerFeeRate\" BETWEEN 0 AND 1)");

            migrationBuilder.CreateIndex(
                name: "IX_fills_BuyerFeeProfileId",
                table: "fills",
                column: "BuyerFeeProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_fills_SellerFeeProfileId",
                table: "fills",
                column: "SellerFeeProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_AccountId_CreatedAt",
                table: "automatic_execution_records",
                columns: new[] { "AccountId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_FillId",
                table: "automatic_execution_records",
                column: "FillId");

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_MarketId_CreatedAt",
                table: "automatic_execution_records",
                columns: new[] { "MarketId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_OrderId",
                table: "automatic_execution_records",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_automatic_execution_records_OrderId_FillId",
                table: "automatic_execution_records",
                columns: new[] { "OrderId", "FillId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_automatic_trading_profiles_Scope_ScopeId",
                table: "automatic_trading_profiles",
                columns: new[] { "Scope", "ScopeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_automatic_trading_settings_history_Revision_CreatedAt",
                table: "automatic_trading_settings_history",
                columns: new[] { "Revision", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_fills_trading_fee_profiles_BuyerFeeProfileId",
                table: "fills",
                column: "BuyerFeeProfileId",
                principalTable: "trading_fee_profiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_trading_fee_profiles_SellerFeeProfileId",
                table: "fills",
                column: "SellerFeeProfileId",
                principalTable: "trading_fee_profiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_orders_trading_fee_profiles_FeeProfileId",
                table: "orders",
                column: "FeeProfileId",
                principalTable: "trading_fee_profiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_trading_fee_profiles_markets_MarketId",
                table: "trading_fee_profiles",
                column: "MarketId",
                principalTable: "markets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                CREATE FUNCTION protect_automatic_trading_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'Automatic trading execution and configuration history is append-only'; END $$;
                CREATE TRIGGER automatic_execution_records_immutable BEFORE UPDATE OR DELETE ON automatic_execution_records
                    FOR EACH ROW EXECUTE FUNCTION protect_automatic_trading_history();
                CREATE TRIGGER automatic_trading_settings_history_immutable BEFORE UPDATE OR DELETE ON automatic_trading_settings_history
                    FOR EACH ROW EXECUTE FUNCTION protect_automatic_trading_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE automatic_trading_profiles, automatic_market_states, automatic_execution_records,
                    automatic_trading_settings_history, orders, fills, trading_fee_profiles IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM automatic_trading_profiles) OR EXISTS (SELECT 1 FROM automatic_market_states)
                        OR EXISTS (SELECT 1 FROM automatic_execution_records) OR EXISTS (SELECT 1 FROM automatic_trading_settings_history)
                        OR EXISTS (SELECT 1 FROM orders WHERE "FeeProfileId" IS NOT NULL OR "TimeInForce" = 'FillOrKill')
                        OR EXISTS (SELECT 1 FROM fills WHERE "BuyerFeeProfileId" IS NOT NULL OR "SellerFeeProfileId" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM trading_fee_profiles WHERE "Model" <> 'ProbabilityWeighted') THEN
                        RAISE EXCEPTION 'Cannot roll back SmartAutomaticTrading: configuration, orders or immutable execution history exists; use a forward repair';
                    END IF;
                END $$;
                DROP TRIGGER automatic_execution_records_immutable ON automatic_execution_records;
                DROP TRIGGER automatic_trading_settings_history_immutable ON automatic_trading_settings_history;
                DROP FUNCTION protect_automatic_trading_history();
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_fills_trading_fee_profiles_BuyerFeeProfileId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_fills_trading_fee_profiles_SellerFeeProfileId",
                table: "fills");

            migrationBuilder.DropForeignKey(
                name: "FK_orders_trading_fee_profiles_FeeProfileId",
                table: "orders");

            migrationBuilder.DropForeignKey(
                name: "FK_trading_fee_profiles_markets_MarketId",
                table: "trading_fee_profiles");

            migrationBuilder.DropTable(
                name: "automatic_execution_records");

            migrationBuilder.DropTable(
                name: "automatic_market_states");

            migrationBuilder.DropTable(
                name: "automatic_trading_profiles");

            migrationBuilder.DropTable(
                name: "automatic_trading_settings_history");

            migrationBuilder.DropIndex(
                name: "IX_trading_fee_profiles_MarketId",
                table: "trading_fee_profiles");

            migrationBuilder.DropIndex(
                name: "IX_orders_FeeProfileId",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_fee_snapshot",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_fills_BuyerFeeProfileId",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_SellerFeeProfileId",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "MarketId",
                table: "trading_fee_profiles");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "trading_fee_profiles");

            migrationBuilder.DropColumn(
                name: "FeeModel",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "FeeProfileId",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "FeeProfileRevision",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "SnapshotMakerFeeRate",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "SnapshotTakerFeeRate",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "BuyerAppliedFeeRate",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "BuyerFeeModel",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "BuyerFeeProfileId",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "BuyerFeeProfileRevision",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "SellerAppliedFeeRate",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "SellerFeeModel",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "SellerFeeProfileId",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "SellerFeeProfileRevision",
                table: "fills");
        }
    }
}
