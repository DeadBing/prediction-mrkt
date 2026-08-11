using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LaunchPriceBounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fills_price",
                table: "fills");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_price",
                table: "orders");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fills_price",
                table: "fills",
                sql: "\"PriceAtoms\" BETWEEN 100 AND 9900");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_price",
                table: "orders",
                sql: "\"LimitPriceAtoms\" BETWEEN 100 AND 9900");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_fills_price",
                table: "fills");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_price",
                table: "orders");

            migrationBuilder.AddCheckConstraint(
                name: "ck_fills_price",
                table: "fills",
                sql: "\"PriceAtoms\" BETWEEN 1 AND 9999");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_price",
                table: "orders",
                sql: "\"LimitPriceAtoms\" BETWEEN 1 AND 9999");
        }
    }
}
