using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogSubcategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SubcategoryId",
                table: "events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "subcategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subcategories", x => x.Id);
                    table.UniqueConstraint("AK_subcategories_CategoryId_Id", x => new { x.CategoryId, x.Id });
                    table.ForeignKey(
                        name: "FK_subcategories_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_events_CategoryId_SubcategoryId",
                table: "events",
                columns: new[] { "CategoryId", "SubcategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_events_SubcategoryId",
                table: "events",
                column: "SubcategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_subcategories_CategoryId_Id",
                table: "subcategories",
                columns: new[] { "CategoryId", "Id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_subcategories_CategoryId_Slug",
                table: "subcategories",
                columns: new[] { "CategoryId", "Slug" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_events_subcategories_CategoryId_SubcategoryId",
                table: "events",
                columns: new[] { "CategoryId", "SubcategoryId" },
                principalTable: "subcategories",
                principalColumns: new[] { "CategoryId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_events_subcategories_CategoryId_SubcategoryId",
                table: "events");

            migrationBuilder.DropTable(
                name: "subcategories");

            migrationBuilder.DropIndex(
                name: "IX_events_CategoryId_SubcategoryId",
                table: "events");

            migrationBuilder.DropIndex(
                name: "IX_events_SubcategoryId",
                table: "events");

            migrationBuilder.DropColumn(
                name: "SubcategoryId",
                table: "events");
        }
    }
}
