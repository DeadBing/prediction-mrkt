using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PredictionMarketDbContext))]
[Migration("20260812190000_AllowReferenceCandleReuse")]
public partial class AllowReferenceCandleReuse : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_reference_candles_Provider_Symbol_WindowStart",
            table: "reference_candles");

        migrationBuilder.CreateIndex(
            name: "IX_reference_candles_Provider_Symbol_WindowStart",
            table: "reference_candles",
            columns: new[] { "Provider", "Symbol", "WindowStart" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM reference_candles
                    GROUP BY "Provider", "Symbol", "WindowStart"
                    HAVING COUNT(*) > 1
                ) THEN
                    RAISE EXCEPTION 'Cannot restore the unique reference-candle index while multiple audited markets use the same provider window.';
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_reference_candles_Provider_Symbol_WindowStart",
            table: "reference_candles");

        migrationBuilder.CreateIndex(
            name: "IX_reference_candles_Provider_Symbol_WindowStart",
            table: "reference_candles",
            columns: new[] { "Provider", "Symbol", "WindowStart" },
            unique: true);
    }
}
