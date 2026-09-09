using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketMakerRiskCapital : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "market_maker_capital_proposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ConfirmedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpectedRevision = table.Column<long>(type: "bigint", nullable: false),
                    RequestJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_maker_capital_proposals", x => x.Id);
                    table.CheckConstraint("ck_mm_capital_approval", "\"ExpectedRevision\" >= 0 AND ((\"ConfirmedAt\" IS NULL AND \"ConfirmedBy\" IS NULL) OR (\"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" IS NOT NULL AND \"ConfirmedBy\" <> \"ProposedBy\" AND \"CancelledAt\" IS NULL))");
                    table.ForeignKey(
                        name: "FK_market_maker_capital_proposals_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_maker_capital_proposals_users_ConfirmedBy",
                        column: x => x.ConfirmedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_maker_capital_proposals_users_ProposedBy",
                        column: x => x.ProposedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "market_maker_capital",
                columns: table => new
                {
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    FundedAtoms = table.Column<long>(type: "bigint", nullable: false),
                    MaxLossAtoms = table.Column<long>(type: "bigint", nullable: false),
                    ReservedRiskAtoms = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ApprovedProposalId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReturnedAtoms = table.Column<long>(type: "bigint", nullable: false),
                    FinalLossAtoms = table.Column<long>(type: "bigint", nullable: false),
                    ReturnedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_maker_capital", x => x.MarketId);
                    table.CheckConstraint("ck_mm_capital_amounts", "\"FundedAtoms\" > 0 AND \"MaxLossAtoms\" BETWEEN 0 AND \"FundedAtoms\" AND \"ReservedRiskAtoms\" >= 0 AND \"ReturnedAtoms\" >= 0 AND \"FinalLossAtoms\" >= 0 AND \"Revision\" > 0");
                    table.CheckConstraint("ck_mm_capital_reservation", "(\"ReturnedAt\" IS NULL AND \"ReservedRiskAtoms\" >= \"MaxLossAtoms\") OR (\"ReturnedAt\" IS NOT NULL AND \"ReservedRiskAtoms\" = 0)");
                    table.ForeignKey(
                        name: "FK_market_maker_capital_market_maker_capital_proposals_Approve~",
                        column: x => x.ApprovedProposalId,
                        principalTable: "market_maker_capital_proposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_maker_capital_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_maker_capital_wallet_accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "wallet_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_capital_AccountId",
                table: "market_maker_capital",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_capital_ApprovedProposalId",
                table: "market_maker_capital",
                column: "ApprovedProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_capital_proposals_ConfirmedBy",
                table: "market_maker_capital_proposals",
                column: "ConfirmedBy");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_capital_proposals_MarketId",
                table: "market_maker_capital_proposals",
                column: "MarketId",
                unique: true,
                filter: "\"ConfirmedAt\" IS NULL AND \"CancelledAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_capital_proposals_ProposedBy",
                table: "market_maker_capital_proposals",
                column: "ProposedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM market_maker_capital_proposals)
                       OR EXISTS (SELECT 1 FROM wallet_accounts WHERE "Kind" = 'MarketMakerRisk') THEN
                        RAISE EXCEPTION 'Cannot roll back MM risk capital after proposals or funding: preserve approval and economic history; deploy a forward repair.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "market_maker_capital");

            migrationBuilder.DropTable(
                name: "market_maker_capital_proposals");
        }
    }
}
