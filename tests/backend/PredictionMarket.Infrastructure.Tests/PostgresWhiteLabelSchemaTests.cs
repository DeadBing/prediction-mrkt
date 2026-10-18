using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for the white-label schema. EF InMemory cannot validate unique indexes, filtered indexes,
/// check constraints or migration SQL, so these scenarios only run when a connection string is supplied. Without
/// <c>ConnectionStrings__Postgres</c> every test returns without asserting anything, and the suite must not then be
/// reported as migration or uniqueness coverage.
/// </summary>
public sealed class PostgresWhiteLabelSchemaTests
{
    private const string PreviousMigration = "20260814101051_NaturalMarkets";
    private const string PreviousVisibilityMigration = "20261009135225_TradingFees";
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private static ColorPalette Palette() => new(
        Background: "#080b0d",
        BackgroundSoft: "#0d1114",
        Surface: "#111619",
        SurfaceRaised: "#151b1f",
        Border: "#263036",
        TextPrimary: "#f1f4ed",
        TextMuted: "#8d9a9f",
        Accent: "#c9ff65",
        AccentHover: "#d7ff8b",
        AccentContrast: "#0a1005",
        Positive: "#bbd78e",
        Negative: "#ff7474",
        Warning: "#ffb86b",
        Info: "#6ee7ff");

    private static WhiteLabel ActiveTenant(string slug, string host)
    {
        var whiteLabel = WhiteLabel.Create(slug, slug, host, "ru", Now);
        whiteLabel.Activate(Now);
        return whiteLabel;
    }

    // ---------------------------------------------------------------- migration

    /// <summary>
    /// The upgrade adds presentation tables only. Catalog rows an earlier release already wrote must survive it
    /// untouched, and the new tables must start empty rather than inventing a default tenant.
    /// </summary>
    [Fact]
    public async Task Upgrading_from_the_previous_schema_preserves_existing_rows()
    {
        await using var database = await BrandingDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        // Seeded with raw SQL on purpose: the EF model already knows tables the old schema does not have, so an ORM
        // insert would exercise the new schema instead of the upgrade path.
        var categoryId = Guid.NewGuid();
        await database.ExecuteAsync(
            "INSERT INTO categories (\"Id\", \"Slug\", \"Title\", \"IsActive\", \"SortOrder\") " +
            "VALUES (@id, 'crypto', 'Crypto', TRUE, 1)",
            command => command.Parameters.AddWithValue("id", categoryId));

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        var preserved = await db.Categories.AsNoTracking().SingleAsync(x => x.Id == categoryId);
        Assert.Equal("crypto", preserved.Slug);
        Assert.Empty(await db.WhiteLabels.AsNoTracking().Where(x => x.Id != WhiteLabel.PlatformId).ToListAsync());
        Assert.Empty(await db.ColorSchemes.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Rolling_the_branding_migration_back_and_forward_leaves_no_pending_change()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousMigration);
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());

        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>
    /// The site switch upgrades existing brands as shown, holds the fallback rule in SQL, and rolls back without
    /// losing a brand: only the switch itself disappears, so a switched-off brand becomes visible again.
    /// </summary>
    [Fact]
    public async Task The_site_switch_upgrades_existing_brands_as_shown_and_rolls_back_without_losing_them()
    {
        await using var database = await BrandingDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync(PreviousVisibilityMigration);
        var fallbackId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        // Raw SQL, as an older binary writes these rows: it knows nothing about DisabledAt.
        await database.ExecuteAsync(
            "INSERT INTO whitelabels (\"Id\", \"Slug\", \"Name\", \"Host\", \"Status\", \"IsDefault\", \"DefaultLocale\", \"CreatedAt\", \"UpdatedAt\") VALUES " +
            "(@fallback, 'partner-one', 'Partner one', 'one.example.com', 'Active', TRUE, 'ru', @now, @now), " +
            "(@draft, 'partner-draft', 'Partner draft', NULL, 'Draft', FALSE, 'en', @now, @now)",
            command =>
            {
                command.Parameters.AddWithValue("fallback", fallbackId);
                command.Parameters.AddWithValue("draft", draftId);
                command.Parameters.AddWithValue("now", Now);
            });

        await db.Database.MigrateAsync();

        db.ChangeTracker.Clear();
        var upgraded = await db.WhiteLabels.AsNoTracking().Where(x => x.Id != WhiteLabel.PlatformId).OrderBy(x => x.Slug).ToListAsync();
        Assert.Equal(["partner-draft", "partner-one"], upgraded.Select(x => x.Slug));
        Assert.All(upgraded, brand => Assert.Null(brand.DisabledAt));

        var violation = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE whitelabels SET \"DisabledAt\" = @now WHERE \"Id\" = @id",
            command =>
            {
                command.Parameters.AddWithValue("now", Now);
                command.Parameters.AddWithValue("id", fallbackId);
            }));
        Assert.Equal("ck_whitelabels_default_enabled", violation.ConstraintName);

        var draft = await db.WhiteLabels.SingleAsync(x => x.Id == draftId);
        draft.Disable(Now.AddMinutes(1));
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync(PreviousVisibilityMigration);
        await db.Database.MigrateAsync();

        db.ChangeTracker.Clear();
        var restored = await db.WhiteLabels.AsNoTracking().Where(x => x.Id != WhiteLabel.PlatformId).OrderBy(x => x.Slug).ToListAsync();
        Assert.Equal(2, restored.Count);
        Assert.All(restored, brand => Assert.Null(brand.DisabledAt));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    // ---------------------------------------------------------------- identity and binding

    [Fact]
    public async Task Two_tenants_cannot_share_a_slug()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        db.WhiteLabels.Add(ActiveTenant("partner-one", "one.example.com"));
        await db.SaveChangesAsync();

        await using var conflicting = database.CreateDbContext();
        conflicting.WhiteLabels.Add(ActiveTenant("partner-one", "other.example.com"));

        await Assert.ThrowsAsync<DbUpdateException>(() => conflicting.SaveChangesAsync());
    }

    [Fact]
    public async Task Two_tenants_cannot_share_a_host_while_several_drafts_may_have_none()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        db.WhiteLabels.Add(ActiveTenant("partner-one", "brand.example.com"));
        db.WhiteLabels.Add(WhiteLabel.Create("draft-one", "Draft one", null, "ru", Now));
        db.WhiteLabels.Add(WhiteLabel.Create("draft-two", "Draft two", null, "ru", Now));
        await db.SaveChangesAsync();

        await using var conflicting = database.CreateDbContext();
        conflicting.WhiteLabels.Add(ActiveTenant("partner-two", "brand.example.com"));

        await Assert.ThrowsAsync<DbUpdateException>(() => conflicting.SaveChangesAsync());
    }

    [Fact]
    public async Task Only_one_tenant_can_be_the_fallback_at_a_time()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var first = ActiveTenant("partner-one", "one.example.com");
        first.MarkDefault(Now);
        db.WhiteLabels.Add(first);
        await db.SaveChangesAsync();

        await using var conflicting = database.CreateDbContext();
        var second = ActiveTenant("partner-two", "two.example.com");
        second.MarkDefault(Now);
        conflicting.WhiteLabels.Add(second);

        await Assert.ThrowsAsync<DbUpdateException>(() => conflicting.SaveChangesAsync());
    }

    /// <summary>
    /// Handing the fallback over is clear-then-set inside one transaction, flushed in that order: the filtered unique
    /// index is checked per row, so the release must be visible before the claim is written.
    /// </summary>
    [Fact]
    public async Task The_fallback_can_be_handed_over_inside_one_transaction()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var first = ActiveTenant("partner-one", "one.example.com");
        first.MarkDefault(Now);
        var second = ActiveTenant("partner-two", "two.example.com");
        db.WhiteLabels.AddRange(first, second);
        await db.SaveChangesAsync();

        await using var transaction = await db.Database.BeginTransactionAsync();
        first.ClearDefault(Now);
        await db.SaveChangesAsync();
        second.MarkDefault(Now);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        db.ChangeTracker.Clear();
        var fallback = await db.WhiteLabels.AsNoTracking().SingleAsync(x => x.IsDefault);
        Assert.Equal("partner-two", fallback.Slug);
    }

    [Fact]
    public async Task The_documented_sql_handover_works_in_both_directions_and_preserves_the_fallback_for_invalid_targets()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();
        var first = ActiveTenant("partner-one", "one.example.com");
        first.MarkDefault(Now);
        var second = ActiveTenant("partner-two", "two.example.com");
        var draft = WhiteLabel.Create("partner-draft", "Draft", null, "ru", Now);
        db.WhiteLabels.AddRange(first, second, draft);
        await db.SaveChangesAsync();

        foreach (var targetId in new[] { second.Id, first.Id, draft.Id, Guid.NewGuid() })
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE whitelabels IN SHARE ROW EXCLUSIVE MODE");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE whitelabels SET "IsDefault" = FALSE
                WHERE "IsDefault" AND EXISTS (
                    SELECT 1 FROM whitelabels WHERE "Id" = {targetId} AND "Status" = 'Active')
                """);
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE whitelabels SET "IsDefault" = TRUE WHERE "Id" = {targetId} AND "Status" = 'Active'
                """);
            await transaction.CommitAsync();

            var valid = targetId == first.Id || targetId == second.Id;
            Assert.Equal(valid ? 1 : 0, claimed);
            Assert.Equal(valid ? targetId : first.Id,
                (await db.WhiteLabels.AsNoTracking().SingleAsync(x => x.IsDefault)).Id);
        }
    }

    // ---------------------------------------------------------------- database-side invariants

    [Fact]
    public async Task A_served_tenant_row_cannot_be_written_without_a_host()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        // Written with raw SQL because the aggregate refuses this state; the point is that the database refuses it too.
        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "INSERT INTO whitelabels (\"Id\", \"Slug\", \"Name\", \"Host\", \"Status\", \"IsDefault\", \"DefaultLocale\", " +
            "\"CreatedAt\", \"UpdatedAt\") VALUES (@id, 'partner-one', 'Partner one', NULL, 'Active', FALSE, 'ru', now(), now())",
            command => command.Parameters.AddWithValue("id", Guid.NewGuid())));

        Assert.Equal("ck_whitelabels_serving_host", failure.ConstraintName);
    }

    [Fact]
    public async Task A_draft_tenant_cannot_be_written_as_the_fallback()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "INSERT INTO whitelabels (\"Id\", \"Slug\", \"Name\", \"Host\", \"Status\", \"IsDefault\", \"DefaultLocale\", " +
            "\"CreatedAt\", \"UpdatedAt\") VALUES (@id, 'partner-one', 'Partner one', NULL, 'Draft', TRUE, 'ru', now(), now())",
            command => command.Parameters.AddWithValue("id", Guid.NewGuid())));

        Assert.Equal("ck_whitelabels_default_active", failure.ConstraintName);
    }

    [Theory]
    [InlineData("localhost", "ck_whitelabels_host")]
    [InlineData("brand.example.com:8080", "ck_whitelabels_host")]
    [InlineData("Brand.Example.com", "ck_whitelabels_host")]
    public async Task A_host_column_only_accepts_a_bare_lowercase_domain(string host, string expectedConstraint)
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "INSERT INTO whitelabels (\"Id\", \"Slug\", \"Name\", \"Host\", \"Status\", \"IsDefault\", \"DefaultLocale\", " +
            "\"CreatedAt\", \"UpdatedAt\") VALUES (@id, 'partner-one', 'Partner one', @host, 'Active', FALSE, 'ru', now(), now())",
            command =>
            {
                command.Parameters.AddWithValue("id", Guid.NewGuid());
                command.Parameters.AddWithValue("host", host);
            }));

        Assert.Equal(expectedConstraint, failure.ConstraintName);
    }

    [Fact]
    public async Task A_colour_token_column_rejects_a_value_that_is_not_lowercase_hex()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var tenant = ActiveTenant("partner-one", "brand.example.com");
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        db.WhiteLabels.Add(tenant);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE colorschemes SET \"Accent\" = 'lime'"));

        Assert.Equal("ck_colorschemes_tokens", failure.ConstraintName);
    }

    [Fact]
    public async Task Token_overrides_must_be_a_json_object_in_the_database_too()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var tenant = ActiveTenant("partner-one", "brand.example.com");
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), "{\"--track\": \"#273034\"}", Now);
        db.WhiteLabels.Add(tenant);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE colorschemes SET \"ExtraTokensJson\" = '[\"--track\"]'::jsonb"));

        Assert.Equal("ck_colorschemes_extra_tokens", failure.ConstraintName);
    }

    // ---------------------------------------------------------------- ownership

    [Fact]
    public async Task A_tenant_holds_one_palette_per_mode()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var tenant = ActiveTenant("partner-one", "brand.example.com");
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        tenant.SetColorScheme(ColorSchemeMode.Light, "Partner light", Palette(), null, Now);
        db.WhiteLabels.Add(tenant);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsync(
            "INSERT INTO colorschemes (\"Id\", \"WhiteLabelId\", \"Mode\", \"Name\", \"Background\", \"BackgroundSoft\", " +
            "\"Surface\", \"SurfaceRaised\", \"Border\", \"TextPrimary\", \"TextMuted\", \"Accent\", \"AccentHover\", " +
            "\"AccentContrast\", \"Positive\", \"Negative\", \"Warning\", \"Info\", \"CreatedAt\", \"UpdatedAt\") " +
            "SELECT @id, \"WhiteLabelId\", 'Dark', 'Duplicate', \"Background\", \"BackgroundSoft\", \"Surface\", " +
            "\"SurfaceRaised\", \"Border\", \"TextPrimary\", \"TextMuted\", \"Accent\", \"AccentHover\", \"AccentContrast\", " +
            "\"Positive\", \"Negative\", \"Warning\", \"Info\", now(), now() FROM colorschemes WHERE \"Mode\" = 'Dark'",
            command => command.Parameters.AddWithValue("id", Guid.NewGuid())));

        Assert.Equal("IX_colorschemes_WhiteLabelId_Mode", failure.ConstraintName);
    }

    /// <summary>
    /// The production path for the first palette of an existing tenant: a separate request loads the tenant and
    /// writes a scheme. The aggregate assigns the identifier, so the scheme has to be added to the set explicitly.
    /// </summary>
    [Fact]
    public async Task Adding_a_palette_to_an_already_saved_tenant_inserts_it()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        await using (var seedDb = database.CreateDbContext())
        {
            seedDb.WhiteLabels.Add(ActiveTenant("partner-one", "brand.example.com"));
            await seedDb.SaveChangesAsync();
        }

        await using (var writeDb = database.CreateDbContext())
        {
            var tenant = await writeDb.WhiteLabels.Include(x => x.ColorSchemes).SingleAsync(x => x.Id != WhiteLabel.PlatformId);
            var (scheme, created) = tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
            Assert.True(created);
            writeDb.ColorSchemes.Add(scheme);
            await writeDb.SaveChangesAsync();
        }

        await using var readDb = database.CreateDbContext();
        var stored = Assert.Single(await readDb.ColorSchemes.AsNoTracking().ToListAsync());
        Assert.Equal(ColorSchemeMode.Dark, stored.Mode);
        Assert.Equal("#c9ff65", stored.Accent);
    }

    /// <summary>
    /// Why the endpoint must add a created scheme itself: a tracker that meets the child only through the tenant's
    /// navigation reads its populated key as an existing row and issues an update for a row that was never inserted.
    /// This test exists so the explicit add is never "simplified" away.
    /// </summary>
    [Fact]
    public async Task A_palette_reached_only_through_the_tenant_navigation_is_never_inserted()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        await using (var seedDb = database.CreateDbContext())
        {
            seedDb.WhiteLabels.Add(ActiveTenant("partner-one", "brand.example.com"));
            await seedDb.SaveChangesAsync();
        }

        await using var writeDb = database.CreateDbContext();
        var tenant = await writeDb.WhiteLabels.Include(x => x.ColorSchemes).SingleAsync(x => x.Id != WhiteLabel.PlatformId);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => writeDb.SaveChangesAsync());
        await using var readDb = database.CreateDbContext();
        Assert.Empty(await readDb.ColorSchemes.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Replacing_a_palette_updates_the_stored_row_instead_of_inserting_a_second()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;

        Guid schemeId;
        await using (var seedDb = database.CreateDbContext())
        {
            var tenant = ActiveTenant("partner-one", "brand.example.com");
            var (scheme, _) = tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
            schemeId = scheme.Id;
            seedDb.WhiteLabels.Add(tenant);
            await seedDb.SaveChangesAsync();
        }

        var later = Now.AddHours(1);
        await using (var writeDb = database.CreateDbContext())
        {
            var tenant = await writeDb.WhiteLabels.Include(x => x.ColorSchemes).SingleAsync(x => x.Id != WhiteLabel.PlatformId);
            var (scheme, created) = tenant.SetColorScheme(
                ColorSchemeMode.Dark, "Partner dark v2", Palette() with { Accent = "#00ff00" }, null, later);
            Assert.False(created);
            Assert.Equal(schemeId, scheme.Id);
            await writeDb.SaveChangesAsync();
        }

        await using var readDb = database.CreateDbContext();
        var stored = Assert.Single(await readDb.ColorSchemes.AsNoTracking().ToListAsync());
        Assert.Equal(schemeId, stored.Id);
        Assert.Equal("Partner dark v2", stored.Name);
        Assert.Equal("#00ff00", stored.Accent);
        Assert.Equal(Now, stored.CreatedAt);
        Assert.Equal(later, stored.UpdatedAt);
    }

    [Fact]
    public async Task Deleting_a_tenant_removes_its_palettes()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var tenant = ActiveTenant("partner-one", "brand.example.com");
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        tenant.SetColorScheme(ColorSchemeMode.Light, "Partner light", Palette(), null, Now);
        db.WhiteLabels.Add(tenant);
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.ColorSchemes.CountAsync());

        db.WhiteLabels.Remove(tenant);
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        Assert.Empty(await db.ColorSchemes.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_stored_palette_round_trips_through_postgres()
    {
        await using var database = await BrandingDatabase.TryCreateAsync();
        if (database is null) return;
        await using var db = database.CreateDbContext();

        var tenant = ActiveTenant("partner-one", "brand.example.com");
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), "{\"--track\": \"#273034\"}", Now);
        db.WhiteLabels.Add(tenant);
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var reloaded = await db.WhiteLabels.AsNoTracking().Include(x => x.ColorSchemes).SingleAsync(x => x.Id != WhiteLabel.PlatformId);
        var scheme = Assert.Single(reloaded.ColorSchemes);

        Assert.Equal(WhiteLabelStatus.Active, reloaded.Status);
        Assert.Equal("brand.example.com", reloaded.Host);
        Assert.Equal(ColorSchemeMode.Dark, scheme.Mode);
        Assert.Equal(Palette(), scheme.ToPalette());
        Assert.Contains("--track", scheme.ExtraTokensJson!);
    }

    private sealed class BrandingDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<BrandingDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_branding_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new BrandingDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }

            return result;
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public async Task ExecuteAsync(string sql, Action<NpgsqlCommand>? configure = null)
        {
            await using var connection = new NpgsqlConnection(testConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            configure?.Invoke(command);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_branding_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }

            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
