using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Adds the operator's site switch for a brand. Additive and nullable: every existing brand upgrades as shown,
    /// and an old API binary neither reads nor writes the column, so its inserts stay shown during a rolling deploy.
    /// The new constraint holds for every existing row because none is disabled yet. Rolling back drops only which
    /// brands an operator had switched off — presentation state, nothing economic or audited — so those brands
    /// become visible again.
    /// </summary>
    public partial class WhiteLabelVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DisabledAt",
                table: "whitelabels",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_whitelabels_default_enabled",
                table: "whitelabels",
                sql: "NOT \"IsDefault\" OR \"DisabledAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_whitelabels_default_enabled",
                table: "whitelabels");

            migrationBuilder.DropColumn(
                name: "DisabledAt",
                table: "whitelabels");
        }
    }
}
