using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuoteDisplayTicks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "quote_display_ticks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Price = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quote_display_ticks", x => x.Id);
                    table.CheckConstraint("ck_quote_display_ticks_price", "\"Price\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_quote_display_ticks_Provider_Symbol_At",
                table: "quote_display_ticks",
                columns: new[] { "Provider", "Symbol", "At" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quote_display_ticks_Symbol_At",
                table: "quote_display_ticks",
                columns: new[] { "Symbol", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Display-only last-price samples. Dropping them restores the previous empty-on-reload chart
            // and does not remove quote candles, journals, or resolution evidence.
            migrationBuilder.DropTable(
                name: "quote_display_ticks");
        }
    }
}
