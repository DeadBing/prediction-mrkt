using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WhiteLabelBranding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "whitelabels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    DefaultLocale = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false, defaultValue: "ru"),
                    LogoUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    LogoDarkUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    FaviconUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    SupportEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_whitelabels", x => x.Id);
                    table.CheckConstraint("ck_whitelabels_default_active", "NOT \"IsDefault\" OR \"Status\" = 'Active'");
                    table.CheckConstraint("ck_whitelabels_host", "\"Host\" IS NULL OR \"Host\" ~ '^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$'");
                    table.CheckConstraint("ck_whitelabels_locale", "\"DefaultLocale\" IN ('ru', 'en')");
                    table.CheckConstraint("ck_whitelabels_serving_host", "\"Status\" = 'Draft' OR \"Host\" IS NOT NULL");
                    table.CheckConstraint("ck_whitelabels_slug", "\"Slug\" ~ '^[a-z0-9][a-z0-9-]*[a-z0-9]$'");
                });

            migrationBuilder.CreateTable(
                name: "colorschemes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WhiteLabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Background = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    BackgroundSoft = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Surface = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    SurfaceRaised = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Border = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    TextPrimary = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    TextMuted = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Accent = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    AccentHover = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    AccentContrast = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Positive = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Negative = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Warning = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Info = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    ExtraTokensJson = table.Column<string>(type: "jsonb", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_colorschemes", x => x.Id);
                    table.CheckConstraint("ck_colorschemes_extra_tokens", "\"ExtraTokensJson\" IS NULL OR jsonb_typeof(\"ExtraTokensJson\") = 'object'");
                    table.CheckConstraint("ck_colorschemes_tokens", "\"Background\" ~ '^#[0-9a-f]{6}$' AND \"BackgroundSoft\" ~ '^#[0-9a-f]{6}$' AND \"Surface\" ~ '^#[0-9a-f]{6}$' AND \"SurfaceRaised\" ~ '^#[0-9a-f]{6}$' AND \"Border\" ~ '^#[0-9a-f]{6}$' AND \"TextPrimary\" ~ '^#[0-9a-f]{6}$' AND \"TextMuted\" ~ '^#[0-9a-f]{6}$' AND \"Accent\" ~ '^#[0-9a-f]{6}$' AND \"AccentHover\" ~ '^#[0-9a-f]{6}$' AND \"AccentContrast\" ~ '^#[0-9a-f]{6}$' AND \"Positive\" ~ '^#[0-9a-f]{6}$' AND \"Negative\" ~ '^#[0-9a-f]{6}$' AND \"Warning\" ~ '^#[0-9a-f]{6}$' AND \"Info\" ~ '^#[0-9a-f]{6}$'");
                    table.ForeignKey(
                        name: "FK_colorschemes_whitelabels_WhiteLabelId",
                        column: x => x.WhiteLabelId,
                        principalTable: "whitelabels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_colorschemes_WhiteLabelId_Mode",
                table: "colorschemes",
                columns: new[] { "WhiteLabelId", "Mode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_whitelabels_Host",
                table: "whitelabels",
                column: "Host",
                unique: true,
                filter: "\"Host\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_whitelabels_IsDefault",
                table: "whitelabels",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.CreateIndex(
                name: "IX_whitelabels_Slug",
                table: "whitelabels",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_whitelabels_Status_Slug",
                table: "whitelabels",
                columns: new[] { "Status", "Slug" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Presentation-only tenant configuration. No market, order, fill, journal, resolution or settlement row
            // references a white label, so the rollback loses branding an operator entered and nothing economic or
            // auditable. Both tables are dropped children-first because colorschemes is cascade-owned by whitelabels.
            migrationBuilder.DropTable(
                name: "colorschemes");

            migrationBuilder.DropTable(
                name: "whitelabels");
        }
    }
}
