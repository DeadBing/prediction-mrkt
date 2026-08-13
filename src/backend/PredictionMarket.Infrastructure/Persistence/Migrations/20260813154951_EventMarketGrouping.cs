using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EventMarketGrouping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The default is load-bearing twice: it backfills existing rows with a readable enum value, and it lets an
            // older API binary that does not know the column keep inserting events during a rolling deploy.
            migrationBuilder.AddColumn<string>(
                name: "Grouping",
                table: "events",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "SeriesKey",
                table: "events",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_events_SeriesKey_CreatedAt",
                table: "events",
                columns: new[] { "SeriesKey", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_events_SeriesKey_CreatedAt",
                table: "events");

            migrationBuilder.DropColumn(
                name: "Grouping",
                table: "events");

            migrationBuilder.DropColumn(
                name: "SeriesKey",
                table: "events");
        }
    }
}
