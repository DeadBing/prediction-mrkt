using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReferenceSubscriptionHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reference_subscription_health",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Connected = table.Column<bool>(type: "boolean", nullable: false),
                    ActiveSymbols = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    FallbackSymbols = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    LastAcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastFailureAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastFailureReason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reference_subscription_health", x => x.Id);
                    table.CheckConstraint("ck_reference_subscription_health_connected", "NOT \"Connected\" OR \"LastAcknowledgedAt\" IS NOT NULL");
                });

            migrationBuilder.CreateIndex(
                name: "IX_reference_subscription_health_Provider",
                table: "reference_subscription_health",
                column: "Provider",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reference_subscription_health");
        }
    }
}
