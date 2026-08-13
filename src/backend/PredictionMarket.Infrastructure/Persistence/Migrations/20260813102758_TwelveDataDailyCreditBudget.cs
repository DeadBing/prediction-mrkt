using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TwelveDataDailyCreditBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "twelve_data_daily_credit_usage",
                columns: table => new
                {
                    UtcDay = table.Column<DateOnly>(type: "date", nullable: false),
                    CreditsUsed = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_twelve_data_daily_credit_usage", x => x.UtcDay);
                    table.CheckConstraint("ck_twelve_data_daily_credit_usage_positive", "\"CreditsUsed\" > 0");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                LOCK TABLE twelve_data_daily_credit_usage IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM twelve_data_daily_credit_usage) THEN
                        RAISE EXCEPTION 'Cannot roll back TwelveDataDailyCreditBudget while daily credit usage exists.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "twelve_data_daily_credit_usage");
        }
    }
}
