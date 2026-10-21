using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutomaticMarketMakerValuations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "market_maker_valuations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedProposalId = table.Column<Guid>(type: "uuid", nullable: true),
                    Model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    BindingHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InputHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EvidenceJson = table.Column<string>(type: "character varying(262144)", maxLength: 262144, nullable: false),
                    FairValueJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_maker_valuations", x => x.Id);
                    table.CheckConstraint("ck_mm_valuation_time", "\"ObservedAt\" <= \"CreatedAt\" AND \"ValidUntil\" > \"CreatedAt\" AND \"ValidUntil\" <= \"ObservedAt\" + interval '15 minutes'");
                    table.ForeignKey(
                        name: "FK_market_maker_valuations_market_maker_capital_proposals_Appr~",
                        column: x => x.ApprovedProposalId,
                        principalTable: "market_maker_capital_proposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_maker_valuations_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_valuations_ApprovedProposalId",
                table: "market_maker_valuations",
                column: "ApprovedProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_valuations_MarketId_ApprovedProposalId_Observe~",
                table: "market_maker_valuations",
                columns: new[] { "MarketId", "ApprovedProposalId", "ObservedAt", "CreatedAt" });

            migrationBuilder.Sql("""
                CREATE FUNCTION protect_market_maker_valuation_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'MM valuation evidence is append-only';
                END $$;
                CREATE TRIGGER market_maker_valuation_history_immutable
                    BEFORE UPDATE OR DELETE ON market_maker_valuations
                    FOR EACH ROW EXECUTE FUNCTION protect_market_maker_valuation_history();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM market_maker_valuations) THEN
                        RAISE EXCEPTION 'Cannot roll back AutomaticMarketMakerValuations: immutable valuation evidence exists; use a forward repair';
                    END IF;
                END $$;
                DROP TRIGGER market_maker_valuation_history_immutable ON market_maker_valuations;
                DROP FUNCTION protect_market_maker_valuation_history();
                """);
            migrationBuilder.DropTable(
                name: "market_maker_valuations");
        }
    }
}
