using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompleteSetMintFills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SelfTradePrevented",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.DropIndex(
                name: "IX_fills_MarketId_CreatedAt",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_OutcomeId_CreatedAt",
                table: "fills");

            migrationBuilder.AlterColumn<Guid>(
                name: "SellerAccountId",
                table: "fills",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "SellOrderId",
                table: "fills",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutionGroupId",
                table: "fills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExecutionIndex",
                table: "fills",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "fills",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MatchSequence",
                table: "fills",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql(
                """
                WITH ranked AS (
                    SELECT f."Id",
                           taker."BookSequence" AS match_sequence,
                           (ROW_NUMBER() OVER (
                               PARTITION BY f."TakerOrderId"
                               ORDER BY CASE WHEN taker."Side" = 'Buy' THEN f."PriceAtoms" ELSE -f."PriceAtoms" END,
                                        maker."BookSequence",
                                        f."Id") - 1)::integer AS execution_index
                    FROM fills AS f
                    JOIN orders AS taker ON taker."Id" = f."TakerOrderId"
                    JOIN orders AS maker ON maker."Id" = f."MakerOrderId"
                )
                UPDATE fills AS f
                SET "Kind" = 'Trade',
                    "ExecutionGroupId" = f."Id",
                    "MatchSequence" = ranked.match_sequence,
                    "ExecutionIndex" = ranked.execution_index
                FROM ranked
                WHERE ranked."Id" = f."Id";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "ExecutionGroupId",
                table: "fills",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "ExecutionIndex",
                table: "fills",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "fills",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30,
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MatchSequence",
                table: "fills",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_fills_ExecutionGroupId",
                table: "fills",
                column: "ExecutionGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_fills_MarketId_CreatedAt_MatchSequence_ExecutionIndex",
                table: "fills",
                columns: new[] { "MarketId", "CreatedAt", "MatchSequence", "ExecutionIndex" });

            migrationBuilder.CreateIndex(
                name: "IX_fills_OutcomeId_CreatedAt_MatchSequence_ExecutionIndex",
                table: "fills",
                columns: new[] { "OutcomeId", "CreatedAt", "MatchSequence", "ExecutionIndex" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_fills_counterparty_kind",
                table: "fills",
                sql: "(\"Kind\" = 'Trade' AND \"SellOrderId\" IS NOT NULL AND \"SellerAccountId\" IS NOT NULL) OR (\"Kind\" = 'CompleteSetMint' AND \"SellOrderId\" IS NULL AND \"SellerAccountId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fills_execution_order",
                table: "fills",
                sql: "\"MatchSequence\" > 0 AND \"ExecutionIndex\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SelfTradePrevented",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_fills_ExecutionGroupId",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_MarketId_CreatedAt_MatchSequence_ExecutionIndex",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_OutcomeId_CreatedAt_MatchSequence_ExecutionIndex",
                table: "fills");

            migrationBuilder.DropCheckConstraint(
                name: "ck_fills_counterparty_kind",
                table: "fills");

            migrationBuilder.DropCheckConstraint(
                name: "ck_fills_execution_order",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "ExecutionGroupId",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "ExecutionIndex",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "fills");

            migrationBuilder.DropColumn(
                name: "MatchSequence",
                table: "fills");

            migrationBuilder.AlterColumn<Guid>(
                name: "SellerAccountId",
                table: "fills",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "SellOrderId",
                table: "fills",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_fills_MarketId_CreatedAt",
                table: "fills",
                columns: new[] { "MarketId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_fills_OutcomeId_CreatedAt",
                table: "fills",
                columns: new[] { "OutcomeId", "CreatedAt" });
        }
    }
}
