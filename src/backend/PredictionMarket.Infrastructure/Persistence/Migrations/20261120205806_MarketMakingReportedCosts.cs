using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketMakingReportedCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "OtherCostsAtoms",
                table: "automatic_trading_profiles",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddCheckConstraint(
                name: "ck_automatic_market_costs",
                table: "automatic_trading_profiles",
                sql: "\"OtherCostsAtoms\" BETWEEN 0 AND 9000000000000000 AND (\"Scope\" = 'Market' OR \"OtherCostsAtoms\" = 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM automatic_trading_profiles WHERE "OtherCostsAtoms" <> 0)
                       OR EXISTS (SELECT 1 FROM automatic_trading_settings_history WHERE "ScopeKey" LIKE 'MarketCosts:%') THEN
                        RAISE EXCEPTION 'Cannot roll back reported market costs with audited financial history';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_automatic_market_costs",
                table: "automatic_trading_profiles");

            migrationBuilder.DropColumn(
                name: "OtherCostsAtoms",
                table: "automatic_trading_profiles");
        }
    }
}
