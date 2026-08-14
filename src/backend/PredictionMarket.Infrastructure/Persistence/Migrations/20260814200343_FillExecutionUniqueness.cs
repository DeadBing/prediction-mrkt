using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FillExecutionUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SHARE ROW EXCLUSIVE blocks INSERT/UPDATE/DELETE on fills and orders while this transaction
            // validates existing rows and adds uniqueness/FK. An in-flight trade that already inserted a
            // fill holds ROW EXCLUSIVE and must commit or roll back before this lock is taken.
            migrationBuilder.Sql(
                """
                LOCK TABLE fills IN SHARE ROW EXCLUSIVE MODE;
                LOCK TABLE orders IN SHARE ROW EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM fills
                        GROUP BY "ExecutionGroupId", "ExecutionIndex"
                        HAVING COUNT(*) > 1
                    ) OR EXISTS (
                        SELECT 1
                        FROM fills
                        GROUP BY "TakerOrderId", "ExecutionIndex"
                        HAVING COUNT(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Cannot enforce fill execution uniqueness: duplicate fill execution grouping already exists.';
                    END IF;

                    IF EXISTS (
                        SELECT 1
                        FROM fills AS fill
                        WHERE NOT EXISTS (
                            SELECT 1 FROM orders AS ord WHERE ord."Id" = fill."TakerOrderId"
                        )
                    ) THEN
                        RAISE EXCEPTION 'Cannot enforce fill TakerOrderId foreign key: orphan TakerOrderId rows exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_fills_ExecutionGroupId",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_TakerOrderId",
                table: "fills");

            migrationBuilder.CreateIndex(
                name: "IX_fills_ExecutionGroupId_ExecutionIndex",
                table: "fills",
                columns: new[] { "ExecutionGroupId", "ExecutionIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fills_TakerOrderId_ExecutionIndex",
                table: "fills",
                columns: new[] { "TakerOrderId", "ExecutionIndex" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_fills_orders_TakerOrderId",
                table: "fills",
                column: "TakerOrderId",
                principalTable: "orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // An empty database can walk back through this migration so older rollback tests still reach their
            // own guards. Once fill history exists, dropping uniqueness or the TakerOrderId FK would reopen
            // duplicate or orphan legs against immutable economic rows.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM fills) THEN
                        RAISE EXCEPTION 'Cannot roll back FillExecutionUniqueness: dropping fill execution uniqueness or the TakerOrderId foreign key would reopen duplicate or orphan fill history.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_fills_orders_TakerOrderId",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_ExecutionGroupId_ExecutionIndex",
                table: "fills");

            migrationBuilder.DropIndex(
                name: "IX_fills_TakerOrderId_ExecutionIndex",
                table: "fills");

            migrationBuilder.CreateIndex(
                name: "IX_fills_ExecutionGroupId",
                table: "fills",
                column: "ExecutionGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_fills_TakerOrderId",
                table: "fills",
                column: "TakerOrderId");
        }
    }
}
