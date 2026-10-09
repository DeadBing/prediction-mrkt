using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TradingFees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ReservedAtoms",
                table: "orders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BuyerFeeAtoms",
                table: "fills",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "FeeProfileId",
                table: "fills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FeeProfileRevision",
                table: "fills",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "MakerFeeRate",
                table: "fills",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<long>(
                name: "SellerFeeAtoms",
                table: "fills",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "TakerFeeRate",
                table: "fills",
                type: "numeric(7,6)",
                precision: 7,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "trading_fee_profiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    TakerFeeRate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    MakerFeeRate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trading_fee_profiles", x => x.Id);
                    table.CheckConstraint("ck_trading_fee_profile_rates", "\"TakerFeeRate\" BETWEEN 0 AND 1 AND \"MakerFeeRate\" BETWEEN 0 AND 1");
                    table.ForeignKey(
                        name: "FK_trading_fee_profiles_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trading_fee_category_settings",
                columns: table => new
                {
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    TakerFeeRate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: true),
                    MakerFeeRate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: true),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trading_fee_category_settings", x => x.CategoryId);
                    table.CheckConstraint("ck_trading_fee_category_rates", "(\"TakerFeeRate\" IS NULL OR \"TakerFeeRate\" BETWEEN 0 AND 1) AND (\"MakerFeeRate\" IS NULL OR \"MakerFeeRate\" BETWEEN 0 AND 1)");
                    table.ForeignKey(
                        name: "FK_trading_fee_category_settings_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_trading_fee_category_settings_trading_fee_profiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "trading_fee_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trading_fee_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ProfileId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trading_fee_settings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_trading_fee_settings_trading_fee_profiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "trading_fee_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "trading_fee_profiles",
                columns: new[] { "Id", "ActorId", "CategoryId", "CreatedAt", "MakerFeeRate", "Revision", "TakerFeeRate" },
                values: new object[] { new Guid("df66000d-7404-4b4f-a000-000000000001"), null, null, new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 0m, 0L, 0.04m });

            migrationBuilder.InsertData(
                table: "wallet_accounts",
                columns: new[] { "Id", "AvailableAtoms", "CreatedAt", "Kind", "Name", "OwnerUserId", "ReservedAtoms", "UpdatedAt" },
                values: new object[] { new Guid("df66000d-7404-4b4f-a000-000000000002"), 0L, new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "TradingFeeRevenue", "Trading fee revenue", null, 0L, new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });

            migrationBuilder.InsertData(
                table: "trading_fee_settings",
                columns: new[] { "Id", "ProfileId", "Revision" },
                values: new object[] { 1, new Guid("df66000d-7404-4b4f-a000-000000000001"), 0L });

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_reservation",
                table: "orders",
                sql: "\"ReservedAtoms\" IS NULL OR \"ReservedAtoms\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_fills_FeeProfileId",
                table: "fills",
                column: "FeeProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_trading_fee_category_settings_ProfileId",
                table: "trading_fee_category_settings",
                column: "ProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_trading_fee_profiles_CategoryId",
                table: "trading_fee_profiles",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_trading_fee_profiles_Revision_CategoryId",
                table: "trading_fee_profiles",
                columns: new[] { "Revision", "CategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_trading_fee_settings_ProfileId",
                table: "trading_fee_settings",
                column: "ProfileId");

            migrationBuilder.AddForeignKey(
                name: "FK_fills_trading_fee_profiles_FeeProfileId",
                table: "fills",
                column: "FeeProfileId",
                principalTable: "trading_fee_profiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE fills, orders, ledger_journals, trading_fee_settings, wallet_accounts IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM fills WHERE "FeeProfileId" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM trading_fee_settings WHERE "Revision" > 0)
                        OR EXISTS (SELECT 1 FROM ledger_journals WHERE "Type" = 'TradingFee')
                        OR EXISTS (SELECT 1 FROM orders WHERE "ReservedAtoms" > ("Quantity" - "FilledQuantity") * "LimitPriceAtoms")
                        OR EXISTS (SELECT 1 FROM wallet_accounts WHERE "Id" = 'df66000d-7404-4b4f-a000-000000000002' AND ("AvailableAtoms" <> 0 OR "ReservedAtoms" <> 0))
                    THEN RAISE EXCEPTION 'Cannot roll back TradingFees after fee configuration or execution; preserve financial history with a forward repair.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_fills_trading_fee_profiles_FeeProfileId",
                table: "fills");

            migrationBuilder.DropTable(
                name: "trading_fee_category_settings");

            migrationBuilder.DropTable(
                name: "trading_fee_settings");

            migrationBuilder.DropTable(
                name: "trading_fee_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_reservation",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_fills_FeeProfileId",
                table: "fills");

            migrationBuilder.DeleteData(
                table: "wallet_accounts",
                keyColumn: "Id",
                keyValue: new Guid("df66000d-7404-4b4f-a000-000000000002"));

            migrationBuilder.DropColumn(
                name: "ReservedAtoms",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "BuyerFeeAtoms",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "FeeProfileId",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "FeeProfileRevision",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "MakerFeeRate",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "SellerFeeAtoms",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "TakerFeeRate",
                table: "fills");
        }
    }
}
