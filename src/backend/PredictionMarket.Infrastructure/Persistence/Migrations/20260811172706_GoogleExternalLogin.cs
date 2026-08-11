using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class GoogleExternalLogin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_users_NormalizedEmail",
            table: "users");

        migrationBuilder.AddColumn<bool>(
            name: "PasswordLoginEnabled",
            table: "users",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "users",
            type: "character varying(512)",
            maxLength: 512,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(512)",
            oldMaxLength: 512);

        migrationBuilder.AddCheckConstraint(
            name: "ck_users_password_credential",
            table: "users",
            sql: "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)");

        migrationBuilder.CreateTable(
            name: "user_external_logins",
            columns: table => new
            {
                Provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                ProviderSubject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_user_external_logins", x => new { x.Provider, x.ProviderSubject });
                table.ForeignKey(
                    name: "FK_user_external_logins_users_UserId",
                    column: x => x.UserId,
                    principalTable: "users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_users_NormalizedEmail",
            table: "users",
            column: "NormalizedEmail",
            unique: true,
            filter: "\"PasswordLoginEnabled\"");

        migrationBuilder.CreateIndex(
            name: "IX_user_external_logins_UserId_Provider",
            table: "user_external_logins",
            columns: new[] { "UserId", "Provider" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Restoring the former global email uniqueness would either discard external identities or merge
        // unrelated accounts. Refuse a downgrade once this feature has been used so recovery is explicit.
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM user_external_logins)
                   OR EXISTS (SELECT 1 FROM users WHERE NOT "PasswordLoginEnabled" OR "PasswordHash" IS NULL) THEN
                    RAISE EXCEPTION 'Cannot downgrade GoogleExternalLogin after external accounts have been created.';
                END IF;
            END
            $$;
            """);

        migrationBuilder.DropTable(
            name: "user_external_logins");

        migrationBuilder.DropIndex(
            name: "IX_users_NormalizedEmail",
            table: "users");

        migrationBuilder.DropCheckConstraint(
            name: "ck_users_password_credential",
            table: "users");

        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "users",
            type: "character varying(512)",
            maxLength: 512,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(512)",
            oldMaxLength: 512,
            oldNullable: true);

        migrationBuilder.DropColumn(
            name: "PasswordLoginEnabled",
            table: "users");

        migrationBuilder.CreateIndex(
            name: "IX_users_NormalizedEmail",
            table: "users",
            column: "NormalizedEmail",
            unique: true);
    }
}
