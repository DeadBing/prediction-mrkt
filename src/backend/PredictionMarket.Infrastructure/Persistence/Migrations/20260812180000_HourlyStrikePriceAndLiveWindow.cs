using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class HourlyStrikePriceAndLiveWindow : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "StrikePrice",
            table: "markets",
            type: "numeric(38,18)",
            precision: 38,
            scale: 18,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "TradingClosesAt",
            table: "markets",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_markets_strike_price",
            table: "markets",
            sql: "\"StrikePrice\" IS NULL OR \"StrikePrice\" > 0");

        migrationBuilder.AddCheckConstraint(
            name: "ck_markets_trading_closes",
            table: "markets",
            sql: "\"TradingClosesAt\" IS NULL OR (\"TradingClosesAt\" > \"OpensAt\" AND \"TradingClosesAt\" < \"ClosesAt\")");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_markets_trading_closes",
            table: "markets");

        migrationBuilder.DropCheckConstraint(
            name: "ck_markets_strike_price",
            table: "markets");

        migrationBuilder.DropColumn(
            name: "TradingClosesAt",
            table: "markets");

        migrationBuilder.DropColumn(
            name: "StrikePrice",
            table: "markets");
    }
}
