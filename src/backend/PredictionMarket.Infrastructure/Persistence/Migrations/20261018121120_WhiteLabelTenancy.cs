using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// ADR 0004: white-label tenancy. Adds the platform tenant, splits login accounts from clients, binds every client
    /// to a white label, moves administrators to their own table with their original identifiers, and adds the
    /// catalog visibility tables.
    /// <para>
    /// Upgrade with existing rows: every client becomes a client of the platform tenant with an account of the same
    /// ID and the same credentials, so existing sessions keep their credential version. Every administrator row and
    /// every user referenced by an administrator actor column is copied into <c>admin_accounts</c> with the same ID,
    /// so immutable audit history is not rewritten and the two-person rules compare the same identities.
    /// </para>
    /// <para>
    /// The legacy <c>users.PasswordHash</c> column is kept (unmapped) so binaries of the previous release can still
    /// read credentials during the rollout. Rollback fails closed once a white-label client, a further client of an
    /// existing account, or an administrator created after the upgrade exists.
    /// </para>
    /// </summary>
    public partial class WhiteLabelTenancy : Migration
    {
        private const string PlatformId = "6f1b8c9e-0000-4000-8000-000000000001";
        private const string PlatformAdminRoleId = "7a000000-0000-4000-8000-000000000008";

        private static readonly (string Id, string Key, string Name)[] SystemRoles =
        [
            ("7a000000-0000-4000-8000-000000000001", "owner", "Владелец WL"),
            ("7a000000-0000-4000-8000-000000000002", "wl_admin", "Администратор WL"),
            ("7a000000-0000-4000-8000-000000000003", "support", "Поддержка"),
            ("7a000000-0000-4000-8000-000000000004", "finance", "Финансы"),
            ("7a000000-0000-4000-8000-000000000005", "risk_manager", "Риск-менеджер"),
            ("7a000000-0000-4000-8000-000000000006", "market_manager", "Менеджер рынков"),
            ("7a000000-0000-4000-8000-000000000007", "viewer", "Наблюдатель / аналитик"),
            (PlatformAdminRoleId, "platform_admin", "Администратор платформы")
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Administrator actor columns move to admin_accounts; the support author column holds either identity.
            migrationBuilder.DropForeignKey(name: "FK_dispute_decisions_users_AdminUserId", table: "dispute_decisions");
            migrationBuilder.DropForeignKey(name: "FK_market_maker_capital_proposals_users_ConfirmedBy", table: "market_maker_capital_proposals");
            migrationBuilder.DropForeignKey(name: "FK_market_maker_capital_proposals_users_ProposedBy", table: "market_maker_capital_proposals");
            migrationBuilder.DropForeignKey(name: "FK_market_making_settings_history_users_ActorId", table: "market_making_settings_history");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_users_ConfirmedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_users_ProposedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_users_RejectedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_incidents_users_OpenedByUserId", table: "resolution_incidents");
            migrationBuilder.DropForeignKey(name: "FK_risk_profiles_users_CreatedBy", table: "risk_profiles");
            migrationBuilder.DropForeignKey(name: "FK_support_messages_users_AuthorId", table: "support_messages");

            // The platform tenant: served by the platform routes, so it is active without a host.
            migrationBuilder.DropCheckConstraint(name: "ck_whitelabels_serving_host", table: "whitelabels");
            migrationBuilder.AddCheckConstraint(
                name: "ck_whitelabels_serving_host",
                table: "whitelabels",
                sql: $"\"Status\" = 'Draft' OR \"Host\" IS NOT NULL OR \"Id\" = '{PlatformId}'");
            migrationBuilder.AddColumn<bool>(
                name: "MarketsEnabled",
                table: "whitelabels",
                type: "boolean",
                nullable: false,
                defaultValue: true);
            migrationBuilder.Sql($"""
                INSERT INTO whitelabels ("Id", "Slug", "Name", "Host", "Status", "IsDefault", "DefaultLocale", "MarketsEnabled", "CreatedAt", "UpdatedAt")
                SELECT '{PlatformId}'::uuid,
                       CASE WHEN EXISTS (SELECT 1 FROM whitelabels WHERE "Slug" = 'premarex') THEN 'premarex-platform' ELSE 'premarex' END,
                       'Premarex', NULL, 'Active', FALSE, 'ru', TRUE, now(), now()
                WHERE NOT EXISTS (SELECT 1 FROM whitelabels WHERE "Id" = '{PlatformId}'::uuid);
                """);
            migrationBuilder.AddCheckConstraint(
                name: "ck_whitelabels_platform_served",
                table: "whitelabels",
                sql: $"\"Id\" <> '{PlatformId}' OR (\"Status\" = 'Active' AND \"DisabledAt\" IS NULL)");

            // Login accounts: one per existing client, with the same ID and the same credentials.
            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    PasswordLoginEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    IsBlocked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_accounts", x => x.Id);
                    table.CheckConstraint("ck_accounts_password_credential", "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)");
                });
            migrationBuilder.Sql("""
                INSERT INTO accounts ("Id", "Email", "NormalizedEmail", "PasswordLoginEnabled", "PasswordHash", "IsBlocked", "CreatedAt", "UpdatedAt")
                SELECT "Id", "Email", "NormalizedEmail", "PasswordLoginEnabled", "PasswordHash", FALSE, "CreatedAt", "UpdatedAt"
                FROM users;
                """);
            migrationBuilder.CreateIndex(
                name: "IX_accounts_NormalizedEmail",
                table: "accounts",
                column: "NormalizedEmail",
                unique: true,
                filter: "\"PasswordLoginEnabled\"");

            // Clients: bound to their account and to the platform tenant.
            migrationBuilder.AddColumn<Guid>(name: "AccountId", table: "users", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "WhiteLabelId", table: "users", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "WhiteLabelId", table: "user_profiles", type: "uuid", nullable: true);
            migrationBuilder.Sql($"""
                UPDATE users SET "AccountId" = "Id", "WhiteLabelId" = '{PlatformId}'::uuid;
                UPDATE user_profiles p SET "WhiteLabelId" = u."WhiteLabelId" FROM users u WHERE u."Id" = p."UserId";
                """);
            migrationBuilder.AlterColumn<Guid>(name: "AccountId", table: "users", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "WhiteLabelId", table: "users", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "WhiteLabelId", table: "user_profiles", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            // Credentials now live on accounts. The legacy column is no longer written, so its pairing check goes.
            migrationBuilder.DropCheckConstraint(name: "ck_users_password_credential", table: "users");
            migrationBuilder.DropIndex(name: "IX_users_NormalizedEmail", table: "users");
            migrationBuilder.CreateIndex(name: "IX_users_NormalizedEmail", table: "users", column: "NormalizedEmail");
            migrationBuilder.CreateIndex(name: "IX_users_AccountId_WhiteLabelId", table: "users", columns: new[] { "AccountId", "WhiteLabelId" }, unique: true);
            migrationBuilder.CreateIndex(name: "IX_users_WhiteLabelId_CreatedAt", table: "users", columns: new[] { "WhiteLabelId", "CreatedAt" });
            migrationBuilder.DropIndex(name: "IX_user_profiles_Handle", table: "user_profiles");
            migrationBuilder.CreateIndex(name: "IX_user_profiles_WhiteLabelId_Handle", table: "user_profiles", columns: new[] { "WhiteLabelId", "Handle" }, unique: true);
            migrationBuilder.AddForeignKey(name: "FK_users_accounts_AccountId", table: "users", column: "AccountId",
                principalTable: "accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_users_whitelabels_WhiteLabelId", table: "users", column: "WhiteLabelId",
                principalTable: "whitelabels", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

            // Roles: the system roles are shared rows; their permissions come from the application catalog.
            migrationBuilder.CreateTable(
                name: "admin_roles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WhiteLabelId = table.Column<Guid>(type: "uuid", nullable: true),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    IsSystem = table.Column<bool>(type: "boolean", nullable: false),
                    Permissions = table.Column<List<string>>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_admin_roles", x => x.Id);
                    table.CheckConstraint("ck_admin_roles_scope", "(\"IsSystem\" AND \"WhiteLabelId\" IS NULL AND \"Key\" IS NOT NULL) OR (NOT \"IsSystem\" AND \"WhiteLabelId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_admin_roles_whitelabels_WhiteLabelId",
                        column: x => x.WhiteLabelId,
                        principalTable: "whitelabels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
            migrationBuilder.CreateIndex(name: "IX_admin_roles_Key", table: "admin_roles", column: "Key", unique: true, filter: "\"Key\" IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_admin_roles_WhiteLabelId_Name", table: "admin_roles", columns: new[] { "WhiteLabelId", "Name" }, unique: true, filter: "\"WhiteLabelId\" IS NOT NULL");
            foreach (var (id, key, name) in SystemRoles)
                migrationBuilder.Sql($$"""
                    INSERT INTO admin_roles ("Id", "WhiteLabelId", "Key", "Name", "IsSystem", "Permissions", "CreatedAt", "UpdatedAt")
                    VALUES ('{{id}}'::uuid, NULL, '{{key}}', '{{name}}', TRUE, '{}'::text[], now(), now())
                    ON CONFLICT ("Id") DO NOTHING;
                    """);

            // Administrators: separate staff accounts. Existing administrators keep their IDs and credentials as
            // platform administrators; the super-admin flag is preserved.
            migrationBuilder.CreateTable(
                name: "admin_accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    WhiteLabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsSuperAdmin = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedByAdminId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_admin_accounts", x => x.Id);
                    table.CheckConstraint("ck_admin_accounts_status", "\"Status\" IN ('Active', 'Disabled')");
                    table.ForeignKey(
                        name: "FK_admin_accounts_admin_roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "admin_roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_admin_accounts_whitelabels_WhiteLabelId",
                        column: x => x.WhiteLabelId,
                        principalTable: "whitelabels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
            migrationBuilder.CreateIndex(name: "IX_admin_accounts_NormalizedEmail", table: "admin_accounts", column: "NormalizedEmail", unique: true);
            migrationBuilder.CreateIndex(name: "IX_admin_accounts_RoleId", table: "admin_accounts", column: "RoleId");
            migrationBuilder.CreateIndex(name: "IX_admin_accounts_WhiteLabelId_CreatedAt", table: "admin_accounts", columns: new[] { "WhiteLabelId", "CreatedAt" });
            migrationBuilder.Sql($"""
                INSERT INTO admin_accounts ("Id", "Email", "NormalizedEmail", "DisplayName", "PasswordHash", "WhiteLabelId", "RoleId",
                    "IsSuperAdmin", "Status", "CreatedByAdminId", "CreatedAt", "UpdatedAt")
                SELECT u."Id", u."Email", u."NormalizedEmail", COALESCE(p."DisplayName", 'Administrator'), u."PasswordHash",
                       '{PlatformId}'::uuid, '{PlatformAdminRoleId}'::uuid, u."IsSuperAdmin",
                       CASE WHEN u."IsBlocked" THEN 'Disabled' ELSE 'Active' END, NULL, u."CreatedAt", u."UpdatedAt"
                FROM users u LEFT JOIN user_profiles p ON p."UserId" = u."Id"
                WHERE u."Role" = 'Admin'
                ORDER BY u."CreatedAt", u."Id"
                ON CONFLICT ("NormalizedEmail") DO NOTHING;
                """);
            // Any other identity an actor column references (it was an administrator when it acted) is kept as a
            // disabled, credential-less administrator, so the re-pointed foreign keys hold for every historical row.
            migrationBuilder.Sql($"""
                WITH actors AS (
                    SELECT "AdminUserId" AS id FROM dispute_decisions
                    UNION SELECT "ProposedBy" FROM market_maker_capital_proposals
                    UNION SELECT "ConfirmedBy" FROM market_maker_capital_proposals WHERE "ConfirmedBy" IS NOT NULL
                    UNION SELECT "ActorId" FROM market_making_settings_history
                    UNION SELECT "ProposedByUserId" FROM resolution_corrections
                    UNION SELECT "ConfirmedByUserId" FROM resolution_corrections WHERE "ConfirmedByUserId" IS NOT NULL
                    UNION SELECT "RejectedByUserId" FROM resolution_corrections WHERE "RejectedByUserId" IS NOT NULL
                    UNION SELECT "OpenedByUserId" FROM resolution_incidents WHERE "OpenedByUserId" IS NOT NULL
                    UNION SELECT "CreatedBy" FROM risk_profiles)
                INSERT INTO admin_accounts ("Id", "Email", "NormalizedEmail", "DisplayName", "PasswordHash", "WhiteLabelId", "RoleId",
                    "IsSuperAdmin", "Status", "CreatedByAdminId", "CreatedAt", "UpdatedAt")
                SELECT u."Id", 'legacy-actor-' || replace(u."Id"::text, '-', '') || '@admin.invalid',
                       upper('legacy-actor-' || replace(u."Id"::text, '-', '') || '@admin.invalid'),
                       COALESCE(p."DisplayName", 'Legacy actor'), NULL, '{PlatformId}'::uuid, '{PlatformAdminRoleId}'::uuid, FALSE,
                       'Disabled', NULL, u."CreatedAt", u."UpdatedAt"
                FROM users u JOIN actors a ON a.id = u."Id" LEFT JOIN user_profiles p ON p."UserId" = u."Id"
                WHERE NOT EXISTS (SELECT 1 FROM admin_accounts x WHERE x."Id" = u."Id");
                """);

            migrationBuilder.AddForeignKey(name: "FK_dispute_decisions_admin_accounts_AdminUserId", table: "dispute_decisions", column: "AdminUserId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_maker_capital_proposals_admin_accounts_ConfirmedBy", table: "market_maker_capital_proposals", column: "ConfirmedBy",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_maker_capital_proposals_admin_accounts_ProposedBy", table: "market_maker_capital_proposals", column: "ProposedBy",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_making_settings_history_admin_accounts_ActorId", table: "market_making_settings_history", column: "ActorId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_admin_accounts_ConfirmedByUserId", table: "resolution_corrections", column: "ConfirmedByUserId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_admin_accounts_ProposedByUserId", table: "resolution_corrections", column: "ProposedByUserId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_admin_accounts_RejectedByUserId", table: "resolution_corrections", column: "RejectedByUserId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_incidents_admin_accounts_OpenedByUserId", table: "resolution_incidents", column: "OpenedByUserId",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_risk_profiles_admin_accounts_CreatedBy", table: "risk_profiles", column: "CreatedBy",
                principalTable: "admin_accounts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

            // Catalog visibility per white label. A missing row means allowed and enabled.
            migrationBuilder.CreateTable(
                name: "whitelabel_category_access",
                columns: table => new
                {
                    WhiteLabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    AllowedByPlatform = table.Column<bool>(type: "boolean", nullable: false),
                    EnabledByTenant = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_whitelabel_category_access", x => new { x.WhiteLabelId, x.CategoryId });
                    table.ForeignKey(
                        name: "FK_whitelabel_category_access_categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_whitelabel_category_access_whitelabels_WhiteLabelId",
                        column: x => x.WhiteLabelId,
                        principalTable: "whitelabels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
            migrationBuilder.CreateTable(
                name: "whitelabel_event_access",
                columns: table => new
                {
                    WhiteLabelId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    AllowedByPlatform = table.Column<bool>(type: "boolean", nullable: false),
                    EnabledByTenant = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_whitelabel_event_access", x => new { x.WhiteLabelId, x.EventId });
                    table.ForeignKey(
                        name: "FK_whitelabel_event_access_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_whitelabel_event_access_whitelabels_WhiteLabelId",
                        column: x => x.WhiteLabelId,
                        principalTable: "whitelabels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
            migrationBuilder.CreateIndex(name: "IX_whitelabel_category_access_CategoryId", table: "whitelabel_category_access", column: "CategoryId");
            migrationBuilder.CreateIndex(name: "IX_whitelabel_event_access_EventId", table: "whitelabel_event_access", column: "EventId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fail closed: a white-label client, a second client of one account, or an administrator that has no
            // client row cannot be represented by the previous schema without deleting or merging history.
            migrationBuilder.Sql($"""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM users WHERE "AccountId" <> "Id" OR "WhiteLabelId" <> '{PlatformId}'::uuid) THEN
                        RAISE EXCEPTION 'WhiteLabelTenancy cannot be rolled back: white-label clients or multi-white-label accounts exist. Use a forward repair.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM admin_accounts a WHERE NOT EXISTS (SELECT 1 FROM users u WHERE u."Id" = a."Id")) THEN
                        RAISE EXCEPTION 'WhiteLabelTenancy cannot be rolled back: administrators created after the upgrade have no client row. Use a forward repair.';
                    END IF;
                END $$;
                UPDATE users u SET "PasswordHash" = a."PasswordHash", "IsBlocked" = u."IsBlocked" OR a."IsBlocked"
                FROM accounts a WHERE a."Id" = u."Id";
                UPDATE users u SET "IsSuperAdmin" = a."IsSuperAdmin" FROM admin_accounts a WHERE a."Id" = u."Id" AND u."Role" = 'Admin';
                """);

            migrationBuilder.DropForeignKey(name: "FK_dispute_decisions_admin_accounts_AdminUserId", table: "dispute_decisions");
            migrationBuilder.DropForeignKey(name: "FK_market_maker_capital_proposals_admin_accounts_ConfirmedBy", table: "market_maker_capital_proposals");
            migrationBuilder.DropForeignKey(name: "FK_market_maker_capital_proposals_admin_accounts_ProposedBy", table: "market_maker_capital_proposals");
            migrationBuilder.DropForeignKey(name: "FK_market_making_settings_history_admin_accounts_ActorId", table: "market_making_settings_history");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_admin_accounts_ConfirmedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_admin_accounts_ProposedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_corrections_admin_accounts_RejectedByUserId", table: "resolution_corrections");
            migrationBuilder.DropForeignKey(name: "FK_resolution_incidents_admin_accounts_OpenedByUserId", table: "resolution_incidents");
            migrationBuilder.DropForeignKey(name: "FK_risk_profiles_admin_accounts_CreatedBy", table: "risk_profiles");
            migrationBuilder.DropForeignKey(name: "FK_users_accounts_AccountId", table: "users");
            migrationBuilder.DropForeignKey(name: "FK_users_whitelabels_WhiteLabelId", table: "users");

            migrationBuilder.DropTable(name: "whitelabel_category_access");
            migrationBuilder.DropTable(name: "whitelabel_event_access");
            migrationBuilder.DropTable(name: "admin_accounts");
            migrationBuilder.DropTable(name: "admin_roles");
            migrationBuilder.DropTable(name: "accounts");

            migrationBuilder.DropIndex(name: "IX_users_AccountId_WhiteLabelId", table: "users");
            migrationBuilder.DropIndex(name: "IX_users_NormalizedEmail", table: "users");
            migrationBuilder.DropIndex(name: "IX_users_WhiteLabelId_CreatedAt", table: "users");
            migrationBuilder.DropIndex(name: "IX_user_profiles_WhiteLabelId_Handle", table: "user_profiles");
            migrationBuilder.DropColumn(name: "AccountId", table: "users");
            migrationBuilder.DropColumn(name: "WhiteLabelId", table: "users");
            migrationBuilder.DropColumn(name: "WhiteLabelId", table: "user_profiles");
            migrationBuilder.CreateIndex(name: "IX_users_NormalizedEmail", table: "users", column: "NormalizedEmail", unique: true, filter: "\"PasswordLoginEnabled\"");
            migrationBuilder.AddCheckConstraint(name: "ck_users_password_credential", table: "users", sql: "\"PasswordLoginEnabled\" = (\"PasswordHash\" IS NOT NULL)");
            migrationBuilder.CreateIndex(name: "IX_user_profiles_Handle", table: "user_profiles", column: "Handle", unique: true);

            migrationBuilder.DropCheckConstraint(name: "ck_whitelabels_platform_served", table: "whitelabels");
            migrationBuilder.Sql($"""DELETE FROM whitelabels WHERE "Id" = '{PlatformId}'::uuid;""");
            migrationBuilder.DropCheckConstraint(name: "ck_whitelabels_serving_host", table: "whitelabels");
            migrationBuilder.AddCheckConstraint(name: "ck_whitelabels_serving_host", table: "whitelabels", sql: "\"Status\" = 'Draft' OR \"Host\" IS NOT NULL");
            migrationBuilder.DropColumn(name: "MarketsEnabled", table: "whitelabels");

            migrationBuilder.AddForeignKey(name: "FK_dispute_decisions_users_AdminUserId", table: "dispute_decisions", column: "AdminUserId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_maker_capital_proposals_users_ConfirmedBy", table: "market_maker_capital_proposals", column: "ConfirmedBy",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_maker_capital_proposals_users_ProposedBy", table: "market_maker_capital_proposals", column: "ProposedBy",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_market_making_settings_history_users_ActorId", table: "market_making_settings_history", column: "ActorId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_users_ConfirmedByUserId", table: "resolution_corrections", column: "ConfirmedByUserId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_users_ProposedByUserId", table: "resolution_corrections", column: "ProposedByUserId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_corrections_users_RejectedByUserId", table: "resolution_corrections", column: "RejectedByUserId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_resolution_incidents_users_OpenedByUserId", table: "resolution_incidents", column: "OpenedByUserId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_risk_profiles_users_CreatedBy", table: "risk_profiles", column: "CreatedBy",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_support_messages_users_AuthorId", table: "support_messages", column: "AuthorId",
                principalTable: "users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        }
    }
}
