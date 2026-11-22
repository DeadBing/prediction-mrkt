using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EarthquakeThresholdPrecision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "MinimumMagnitude",
                table: "natural_earthquake_occurrences",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(5,2)",
                oldPrecision: 5,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "MinimumMagnitude",
                table: "natural_earthquake_ingestions",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(5,2)",
                oldPrecision: 5,
                oldScale: 2);
            // Old ledgers recorded completion time but not request start. Repeat the boundary-hour snapshot.
            migrationBuilder.Sql("""
                UPDATE natural_earthquake_ingestions SET "CompletedAt"=NULL
                WHERE "CompletedAt" BETWEEN "WindowEnd" AND "WindowEnd"+interval '1 hour' AND "LastSuccessAt"="CompletedAt";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE natural_earthquake_ingestions,natural_earthquake_occurrences IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM natural_earthquake_ingestions WHERE "MinimumMagnitude"<>round("MinimumMagnitude",2))
                        OR EXISTS (SELECT FROM natural_earthquake_occurrences WHERE "MinimumMagnitude"<>round("MinimumMagnitude",2)) THEN
                        RAISE EXCEPTION 'Downgrade would round published earthquake thresholds';
                    END IF;
                END $$;
                """);
            migrationBuilder.AlterColumn<decimal>(
                name: "MinimumMagnitude",
                table: "natural_earthquake_occurrences",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "MinimumMagnitude",
                table: "natural_earthquake_ingestions",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");
        }
    }
}
