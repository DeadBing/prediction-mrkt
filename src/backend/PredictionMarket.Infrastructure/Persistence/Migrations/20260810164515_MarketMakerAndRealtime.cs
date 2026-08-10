using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketMakerAndRealtime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_ProcessedAt_OccurredAt",
                table: "outbox_messages");

            migrationBuilder.AddColumn<string>(
                name: "Audience",
                table: "outbox_messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "System");

            migrationBuilder.AddColumn<Guid>(
                name: "MarketId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Sequence",
                table: "outbox_messages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "market_maker_configs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    SystemAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    KillSwitch = table.Column<bool>(type: "boolean", nullable: false),
                    SpreadAtoms = table.Column<int>(type: "integer", nullable: false),
                    Levels = table.Column<int>(type: "integer", nullable: false),
                    LevelSpacingAtoms = table.Column<int>(type: "integer", nullable: false),
                    QuoteSize = table.Column<long>(type: "bigint", nullable: false),
                    MaxCashBudgetAtoms = table.Column<long>(type: "bigint", nullable: false),
                    MaxInventoryPerOutcome = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_maker_configs", x => x.Id);
                    table.CheckConstraint("ck_mm_levels", "\"Levels\" BETWEEN 1 AND 10 AND \"LevelSpacingAtoms\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("ck_mm_limits", "\"QuoteSize\" > 0 AND \"MaxCashBudgetAtoms\" > 0 AND \"MaxInventoryPerOutcome\" > 0");
                    table.CheckConstraint("ck_mm_spread", "\"SpreadAtoms\" BETWEEN 2 AND 9999");
                    table.ForeignKey(
                        name: "FK_market_maker_configs_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_market_maker_configs_wallet_accounts_SystemAccountId",
                        column: x => x.SystemAccountId,
                        principalTable: "wallet_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "market_maker_states",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastRefreshAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastRefreshVersion = table.Column<long>(type: "bigint", nullable: false),
                    LastBookVersion = table.Column<long>(type: "bigint", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ConsecutiveErrors = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_maker_states", x => x.Id);
                    table.CheckConstraint("ck_mm_state_errors", "\"ConsecutiveErrors\" >= 0");
                    table.CheckConstraint("ck_mm_state_versions", "\"LastRefreshVersion\" >= 0 AND \"LastBookVersion\" >= 0");
                    table.ForeignKey(
                        name: "FK_market_maker_states_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_ProcessedAt_Sequence",
                table: "outbox_messages",
                columns: new[] { "ProcessedAt", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_Sequence",
                table: "outbox_messages",
                column: "Sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_UserId_ProcessedAt",
                table: "outbox_messages",
                columns: new[] { "UserId", "ProcessedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_audience",
                table: "outbox_messages",
                sql: "(\"Audience\" = 'System' AND \"MarketId\" IS NULL AND \"UserId\" IS NULL) OR (\"Audience\" = 'PublicMarket' AND \"MarketId\" IS NOT NULL AND \"UserId\" IS NULL) OR (\"Audience\" = 'PrivateUser' AND \"MarketId\" IS NULL AND \"UserId\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_configs_MarketId",
                table: "market_maker_configs",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_configs_SystemAccountId",
                table: "market_maker_configs",
                column: "SystemAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_market_maker_states_MarketId",
                table: "market_maker_states",
                column: "MarketId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "market_maker_configs");

            migrationBuilder.DropTable(
                name: "market_maker_states");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_ProcessedAt_Sequence",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_Sequence",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_UserId_ProcessedAt",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_audience",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "Audience",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "MarketId",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "Sequence",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "outbox_messages");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_ProcessedAt_OccurredAt",
                table: "outbox_messages",
                columns: new[] { "ProcessedAt", "OccurredAt" });
        }
    }
}
