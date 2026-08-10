using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketTradingEndedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TradingEndedAt",
                table: "markets",
                type: "timestamp with time zone",
                nullable: true);

            // Prefer the immutable close lifecycle event for early-closed markets. Older rows without
            // such an outbox record fall back to their last lifecycle timestamp, clamped to the authored
            // trading window so the new constraint is safe for every existing terminal row.
            migrationBuilder.Sql(
                """
                UPDATE markets AS market
                SET "TradingEndedAt" = LEAST(
                    market."ClosesAt",
                    GREATEST(
                        market."OpensAt",
                        COALESCE(
                            (
                                SELECT MIN(message."OccurredAt")
                                FROM outbox_messages AS message
                                WHERE message."MarketId" = market."Id"
                                  AND message."Type" = 'market.lifecycle-changed'
                                  AND message."PayloadJson" ->> 'Status' IN
                                      ('Closing', 'Closed', 'Resolving', 'Settling', 'Settled', 'Cancelled')
                            ),
                            market."UpdatedAt")))
                WHERE market."Status" IN
                    ('Closing', 'Closed', 'Resolving', 'Settling', 'Settled', 'Cancelled');
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_markets_trading_ended",
                table: "markets",
                sql: "\"TradingEndedAt\" IS NULL OR (\"TradingEndedAt\" >= \"OpensAt\" AND \"TradingEndedAt\" <= \"ClosesAt\")");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_markets_trading_ended",
                table: "markets");

            migrationBuilder.DropColumn(
                name: "TradingEndedAt",
                table: "markets");
        }
    }
}
