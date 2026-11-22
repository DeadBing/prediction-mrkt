using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeferredBondsAndProviderReads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_market_disputes_status",
                table: "market_disputes");

            migrationBuilder.CreateTable(
                name: "twelve_data_rest_chunks",
                columns: table => new
                {
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Generation = table.Column<Guid>(type: "uuid", nullable: false),
                    ChunkStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Bars = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_twelve_data_rest_chunks", x => new { x.Symbol, x.WindowStart, x.WindowEnd, x.Generation, x.ChunkStart });
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_market_disputes_status",
                table: "market_disputes",
                sql: "(\"Status\" = 'PendingReview' AND \"BondStatus\" IN ('Reserved', 'AwaitingDeposit') AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Accepted' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Rejected' AND \"BondStatus\" = 'Forfeited' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Resolved' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE market_disputes IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM market_disputes WHERE "BondStatus"='AwaitingDeposit') THEN
                        RAISE EXCEPTION 'Outstanding deferred dispute bonds require recovery before downgrade';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "twelve_data_rest_chunks");

            migrationBuilder.DropCheckConstraint(
                name: "ck_market_disputes_status",
                table: "market_disputes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_market_disputes_status",
                table: "market_disputes",
                sql: "(\"Status\" = 'PendingReview' AND \"BondStatus\" = 'Reserved' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Accepted' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Rejected' AND \"BondStatus\" = 'Forfeited' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Resolved' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        }
    }
}
