using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GroupResolutionReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PlacementStatus",
                table: "orders",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "group_resolution_reviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SupersededAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    SourceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    FactsJson = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_group_resolution_reviews", x => x.Id);
                    table.CheckConstraint("ck_group_review_signatures", "(\"ConfirmedAt\" IS NULL AND \"ConfirmedBy\" IS NULL) OR (\"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" IS NOT NULL AND \"ConfirmedBy\" <> \"ProposedBy\" AND \"SupersededAt\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_group_resolution_reviews_admin_accounts_ConfirmedBy",
                        column: x => x.ConfirmedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_group_resolution_reviews_admin_accounts_ProposedBy",
                        column: x => x.ProposedBy,
                        principalTable: "admin_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_group_resolution_reviews_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_group_resolution_reviews_resolution_incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "resolution_incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_group_resolution_reviews_ConfirmedBy",
                table: "group_resolution_reviews",
                column: "ConfirmedBy");

            migrationBuilder.CreateIndex(
                name: "IX_group_resolution_reviews_EventId",
                table: "group_resolution_reviews",
                column: "EventId",
                unique: true,
                filter: " \"ConfirmedAt\" IS NULL AND \"SupersededAt\" IS NULL ");

            migrationBuilder.CreateIndex(
                name: "IX_group_resolution_reviews_IncidentId",
                table: "group_resolution_reviews",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_group_resolution_reviews_ProposedBy",
                table: "group_resolution_reviews",
                column: "ProposedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT FROM group_resolution_reviews) OR EXISTS (SELECT FROM orders WHERE "PlacementStatus" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade while immutable group review evidence or order placement receipts exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "group_resolution_reviews");

            migrationBuilder.DropColumn(
                name: "PlacementStatus",
                table: "orders");
        }
    }
}
