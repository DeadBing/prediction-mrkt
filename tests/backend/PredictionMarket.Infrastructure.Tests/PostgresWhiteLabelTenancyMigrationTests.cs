using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL upgrade and rollback of <c>20261018121120_WhiteLabelTenancy</c> (ADR 0004) with rows an older
/// binary wrote. Without <c>ConnectionStrings__Postgres</c> it returns without asserting and is not migration coverage.
/// </summary>
public sealed class PostgresWhiteLabelTenancyMigrationTests
{
    private const string Previous = "20261017121002_WhiteLabelVisibility";
    private const string Tenancy = "20261018121120_WhiteLabelTenancy";
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid GoogleClientId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly Guid SuperAdminId = Guid.NewGuid();
    private static readonly Guid FormerAdminId = Guid.NewGuid();
    private static readonly Guid ChatId = Guid.NewGuid();

    [Fact]
    public async Task Upgrade_adopts_clients_accounts_and_administrators_with_their_identifiers_and_rollback_fails_closed()
    {
        await using var database = await Database.TryCreateAsync();
        if (database is null) return;
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Previous);
        await SeedLegacyRowsAsync(database);

        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Tenancy);
        await using (var db = database.Context())
        {
            var platform = await db.WhiteLabels.AsNoTracking().SingleAsync(x => x.Id == WhiteLabel.PlatformId);
            Assert.Equal(WhiteLabelStatus.Active, platform.Status);
            Assert.Null(platform.Host);
            Assert.Equal("premarex", platform.Slug);

            var clients = await db.Users.AsNoTracking().ToListAsync();
            Assert.All(clients, client => Assert.Equal(WhiteLabel.PlatformId, client.WhiteLabelId));
            Assert.All(clients, client => Assert.Equal(client.Id, client.AccountId));
            var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == ClientId);
            Assert.Equal("legacy-client-hash", account.PasswordHash);
            Assert.False((await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == GoogleClientId)).PasswordLoginEnabled);
            Assert.All(await db.UserProfiles.AsNoTracking().ToListAsync(), profile => Assert.Equal(WhiteLabel.PlatformId, profile.WhiteLabelId));

            var admin = await db.AdminAccounts.AsNoTracking().SingleAsync(x => x.Id == AdminId);
            Assert.Equal("legacy-admin-hash", admin.PasswordHash);
            Assert.Equal(AdminAccountStatus.Active, admin.Status);
            Assert.Equal(AdminPermissions.PlatformAdminRoleId, admin.RoleId);
            Assert.False(admin.IsSuperAdmin);
            Assert.True((await db.AdminAccounts.AsNoTracking().SingleAsync(x => x.Id == SuperAdminId)).IsSuperAdmin);
            // An actor that is no longer an administrator is kept, disabled and without credentials, so its history holds.
            var former = await db.AdminAccounts.AsNoTracking().SingleAsync(x => x.Id == FormerAdminId);
            Assert.Equal(AdminAccountStatus.Disabled, former.Status);
            Assert.Null(former.PasswordHash);
            Assert.False(await db.AdminAccounts.AnyAsync(x => x.Id == ClientId));
            Assert.Equal(AdminPermissions.SystemRoles.Count, await db.AdminRoles.CountAsync(x => x.IsSystem));
            Assert.Equal(2, await db.SupportMessages.CountAsync(x => x.ConversationId == ChatId));
        }

        // Before any tenant data exists the rollback restores the previous shape and its credentials.
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(Previous);
        Assert.Equal("legacy-client-hash", await database.ScalarAsync<string>($"SELECT \"PasswordHash\" FROM users WHERE \"Id\" = '{ClientId}'"));
        Assert.Equal(0L, await database.ScalarAsync<long>($"SELECT count(*) FROM whitelabels WHERE \"Id\" = '{WhiteLabel.PlatformId}'"));

        // Once a white-label client exists the rollback refuses instead of deleting or merging history.
        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context())
        {
            var brand = WhiteLabel.Create("rollback-brand", "Rollback brand", null, "ru", DateTimeOffset.UtcNow);
            var account = await db.Accounts.SingleAsync(x => x.Id == ClientId);
            db.WhiteLabels.Add(brand);
            db.Users.Add(PredictionMarket.Domain.Identity.User.JoinWhiteLabel(account, brand.Id, "rollback_client", "Rollback", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        await using (var db = database.Context())
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous));
            Assert.Contains("cannot be rolled back", error.MessageText);
            Assert.Equal(2, await db.Users.CountAsync(x => x.AccountId == ClientId));
        }
    }

    private static async Task SeedLegacyRowsAsync(Database database)
    {
        var now = new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
        await database.ExecuteAsync($$"""
            INSERT INTO users ("Id", "Email", "NormalizedEmail", "PasswordLoginEnabled", "PasswordHash", "Role", "IsSuperAdmin", "IsBlocked", "CreatedAt", "UpdatedAt") VALUES
              ('{{ClientId}}', 'client@example.test', 'CLIENT@EXAMPLE.TEST', TRUE, 'legacy-client-hash', 'User', FALSE, FALSE, @now, @now),
              ('{{GoogleClientId}}', 'client@example.test', 'CLIENT@EXAMPLE.TEST', FALSE, NULL, 'User', FALSE, FALSE, @now, @now),
              ('{{AdminId}}', 'admin@example.test', 'ADMIN@EXAMPLE.TEST', TRUE, 'legacy-admin-hash', 'Admin', FALSE, FALSE, @now, @now),
              ('{{SuperAdminId}}', 'super@example.test', 'SUPER@EXAMPLE.TEST', TRUE, 'legacy-super-hash', 'Admin', TRUE, FALSE, @now, @now),
              ('{{FormerAdminId}}', 'former@example.test', 'FORMER@EXAMPLE.TEST', TRUE, 'legacy-former-hash', 'User', FALSE, FALSE, @now, @now);
            INSERT INTO user_profiles ("UserId", "Handle", "DisplayName", "IsPublic", "CreatedAt", "UpdatedAt") VALUES
              ('{{ClientId}}', 'legacy_client', 'Legacy client', TRUE, @now, @now),
              ('{{GoogleClientId}}', 'legacy_google', 'Legacy Google', TRUE, @now, @now),
              ('{{AdminId}}', 'legacy_admin', 'Legacy admin', TRUE, @now, @now),
              ('{{SuperAdminId}}', 'legacy_super', 'Legacy super', TRUE, @now, @now),
              ('{{FormerAdminId}}', 'legacy_former', 'Legacy former', TRUE, @now, @now);
            INSERT INTO support_conversations ("Id", "UserId", "ManagerId", "Subject", "Status", "StartedAt", "AnsweredAt", "LastMessageAt", "FinishedAt", "Revision")
              VALUES ('{{ChatId}}', '{{ClientId}}', '{{AdminId}}', 'Legacy chat', 'Answered', @now, @now, @now, NULL, 1);
            INSERT INTO support_messages ("Id", "ConversationId", "AuthorId", "IsOperator", "Text", "CreatedAt", "IdempotencyKey") VALUES
              ('{{Guid.NewGuid()}}', '{{ChatId}}', '{{ClientId}}', FALSE, 'Question', @now, 'legacy-client-message'),
              ('{{Guid.NewGuid()}}', '{{ChatId}}', '{{AdminId}}', TRUE, 'Answer', @now, 'legacy-operator-message');
            INSERT INTO risk_profiles ("Id", "CategoryId", "Version", "CapitalAtoms", "GlobalRiskLimitAtoms", "EventRiskLimitAtoms",
                "DailyVolumeLimitAtoms", "MonthlyVolumeLimitAtoms", "MaxOrderSizeAtoms", "DailyStopLossAtoms", "MonthlyStopLossAtoms", "CreatedBy", "CreatedAt")
              VALUES ('{{Guid.NewGuid()}}', NULL, 1, 0, 0, 0, 0, 0, 0, 0, 0, '{{FormerAdminId}}', @now);
            """, command => command.Parameters.AddWithValue("now", now));
    }

    private sealed class Database(string adminConnectionString, string connectionString, string name) : IAsyncDisposable
    {
        public static async Task<Database?> TryCreateAsync()
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;
            var name = $"prediction_market_tenancy_{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString;
            await using (var connection = new NpgsqlConnection(admin))
            {
                await connection.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
                await create.ExecuteNonQueryAsync();
            }
            return new Database(admin, new NpgsqlConnectionStringBuilder(configured) { Database = name }.ConnectionString, name);
        }

        public PredictionMarketDbContext Context() =>
            new(new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);

        public async Task ExecuteAsync(string sql, Action<NpgsqlCommand>? configure = null)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            configure?.Invoke(command);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await using var connection = new NpgsqlConnection(adminConnectionString);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
