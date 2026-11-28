using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RejectedManualResolutions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rejected_manual_resolutions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Method = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    WinningOutcomeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProposedByAdminId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: false),
                    SourceUrl = table.Column<string>(type: "text", nullable: true),
                    PayoutsJson = table.Column<string>(type: "jsonb", nullable: false),
                    RejectedByAdminId = table.Column<Guid>(type: "uuid", nullable: false),
                    RejectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rejected_manual_resolutions", x => x.Id);
                    table.CheckConstraint("ck_rejected_manual_resolution", " \"Revision\" > 0 AND \"Method\" IN ('Manual','Void') AND jsonb_typeof(\"PayoutsJson\") = 'array' AND jsonb_array_length(\"PayoutsJson\") >= 2 ");
                    table.ForeignKey(
                        name: "FK_rejected_manual_resolutions_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rejected_manual_resolutions_MarketId_Revision",
                table: "rejected_manual_resolutions",
                columns: new[] { "MarketId", "Revision" },
                unique: true);
            migrationBuilder.Sql("""
                CREATE FUNCTION protect_rejected_manual_resolution() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Rejected manual resolution history is immutable';
                END $$;
                CREATE TRIGGER rejected_manual_resolution_immutable BEFORE UPDATE OR DELETE ON rejected_manual_resolutions
                FOR EACH ROW EXECUTE FUNCTION protect_rejected_manual_resolution();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE rejected_manual_resolutions IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM rejected_manual_resolutions) THEN
                        RAISE EXCEPTION 'Rejected manual resolution history exists; use a compatible forward repair';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "rejected_manual_resolutions");
            migrationBuilder.Sql("DROP FUNCTION protect_rejected_manual_resolution()");
        }
    }
}
