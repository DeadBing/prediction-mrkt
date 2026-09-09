using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WhiteLabelOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "whitelabels",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_whitelabels_OwnerUserId",
                table: "whitelabels",
                column: "OwnerUserId",
                filter: "\"OwnerUserId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_whitelabels_users_OwnerUserId",
                table: "whitelabels",
                column: "OwnerUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nullable and additive, so the upgrade adopts existing operator-created tenants as ownerless, which is
            // exactly what they are. The rollback only forgets which participant built a self-service draft: the
            // brand and its palettes survive, and no economic or audit row references this column.
            migrationBuilder.DropForeignKey(
                name: "FK_whitelabels_users_OwnerUserId",
                table: "whitelabels");

            migrationBuilder.DropIndex(
                name: "IX_whitelabels_OwnerUserId",
                table: "whitelabels");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "whitelabels");
        }
    }
}
