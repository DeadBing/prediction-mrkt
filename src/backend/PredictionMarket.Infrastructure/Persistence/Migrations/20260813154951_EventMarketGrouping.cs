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
            // Rollback of this pair is refused as soon as a release owns markets: these tables hold the only record
            // of the frozen basis those markets resolve against, and the markets themselves carry a template value an
            // older binary cannot read. The guard sits in the newest Down so nothing is dropped before it runs, and it
            // locks the tables first so a concurrent worker cannot insert between the check and the drop.
            migrationBuilder.Sql(
                """
                LOCK TABLE economic_releases IN ACCESS EXCLUSIVE MODE;
                LOCK TABLE economic_release_markets IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM economic_releases WHERE "PredictionEventId" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM economic_release_markets) THEN
                        RAISE EXCEPTION 'Cannot roll back the economic-calendar schema while released markets depend on their frozen forecast, previous and actual evidence.';
                    END IF;
                END $$;
                """);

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
