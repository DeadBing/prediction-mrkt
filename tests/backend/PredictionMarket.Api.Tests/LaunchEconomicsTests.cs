using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class LaunchEconomicsTests
{
    [Fact]
    public void Default_welcome_grant_is_exactly_ten_thousand_vusd()
    {
        var atoms = DemoDataSeeder.GetWelcomeGrantAtoms(new ConfigurationBuilder().Build());

        Assert.Equal(10_000, DemoDataSeeder.DefaultWelcomeGrantVusd);
        Assert.Equal(100_000_000, atoms);
        Assert.Equal(10_000m, MarketConstants.AtomsToVusd(atoms));
    }

    [Fact]
    public void Welcome_grant_setting_is_expressed_in_vusd_and_converted_once()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:WelcomeGrantVusd"] = "25"
        }).Build();

        Assert.Equal(250_000, DemoDataSeeder.GetWelcomeGrantAtoms(configuration));
    }

    [Fact]
    public void Registration_grant_idempotency_key_is_stable_per_user()
    {
        var userId = Guid.NewGuid();

        Assert.Equal($"registration:{userId}", AuthEndpoints.WelcomeGrantIdempotencyKey(userId));
        Assert.Equal(AuthEndpoints.WelcomeGrantIdempotencyKey(userId), AuthEndpoints.WelcomeGrantIdempotencyKey(userId));
        Assert.NotEqual(AuthEndpoints.WelcomeGrantIdempotencyKey(userId), AuthEndpoints.WelcomeGrantIdempotencyKey(Guid.NewGuid()));
    }

    [Fact]
    public void Fresh_treasury_bootstrap_has_headroom_for_more_than_seven_registrations()
    {
        var configuration = new ConfigurationBuilder().Build();
        var treasuryAtoms = DemoDataSeeder.GetTreasuryBootstrapAtoms(configuration);
        var bootstrapGrants = checked(DemoDataSeeder.GetSystemCollateralBootstrapAtoms(configuration) +
                                      2 * DemoDataSeeder.GetWelcomeGrantAtoms(configuration));
        var remainingRegistrationCapacity = (treasuryAtoms - bootstrapGrants) / DemoDataSeeder.GetWelcomeGrantAtoms(configuration);

        Assert.Equal(1_000_000, DemoDataSeeder.DefaultTreasuryBootstrapVusd);
        Assert.True(remainingRegistrationCapacity > 7);
    }

    [Fact]
    public async Task Enabled_seed_bootstraps_only_infrastructure_and_is_idempotent()
    {
        await using var db = CreateDb();
        var seeder = CreateSeeder(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true"
        }).Build());

        await seeder.SeedAsync();
        await seeder.SeedAsync();

        Assert.Equal(2, await db.Users.CountAsync());
        Assert.Equal(4, await db.WalletAccounts.CountAsync());
        Assert.Equal(3, await db.LedgerJournals.CountAsync());
        var category = Assert.Single(await db.Categories.ToListAsync());
        Assert.Equal("crypto", category.Slug);
        Assert.Empty(await db.Events.ToListAsync());
        Assert.Empty(await db.Markets.ToListAsync());
        Assert.Empty(await db.MarketMakerConfigs.ToListAsync());
        Assert.Empty(await db.MarketMakerStates.ToListAsync());

        var treasury = await db.WalletAccounts.SingleAsync(x => x.Kind == WalletAccountKind.Treasury);
        Assert.Equal(9_700_000_000, treasury.AvailableAtoms);
    }

    [Fact]
    public async Task Disabled_seed_is_a_noop_even_when_called_directly()
    {
        await using var db = CreateDb();
        var seeder = CreateSeeder(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "false"
        }).Build());

        await seeder.SeedAsync();

        Assert.Empty(await db.Users.ToListAsync());
        Assert.Empty(await db.WalletAccounts.ToListAsync());
        Assert.Empty(await db.Categories.ToListAsync());
    }

    [Fact]
    public void Disabled_seed_validation_does_not_require_identity_passwords()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "false"
        }).Build();

        DemoDataSeeder.ValidateConfiguration(configuration);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ChangeMe123!")]
    [InlineData("lowercase-only-password")]
    public void Enabled_seed_validation_rejects_missing_public_or_weak_admin_password(string? password)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminPassword"] = password,
            ["Seed:DemoPassword"] = "Demo-Test-Secret-581!"
        }).Build();

        Assert.Throws<InvalidOperationException>(() => DemoDataSeeder.ValidateConfiguration(configuration));
    }

    [Fact]
    public void Enabled_seed_validation_rejects_a_shared_admin_and_demo_password()
    {
        var sharedPassword = "Shared-Seed-Secret-947!";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminPassword"] = sharedPassword,
            ["Seed:DemoPassword"] = sharedPassword
        }).Build();

        Assert.Throws<InvalidOperationException>(() => DemoDataSeeder.ValidateConfiguration(configuration));
    }

    [Fact]
    public async Task Seeder_rejects_matching_admin_and_demo_emails_before_mutating_the_database()
    {
        await using var db = CreateDb();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminEmail"] = "same@example.test",
            ["Seed:DemoEmail"] = " SAME@example.test "
        }).Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateSeeder(db, configuration).SeedAsync());
        Assert.Empty(await db.Users.ToListAsync());
        Assert.Empty(await db.WalletAccounts.ToListAsync());
        Assert.Empty(await db.LedgerJournals.ToListAsync());
    }

    [Fact]
    public async Task Password_seed_account_can_coexist_with_an_external_identity_using_the_same_email()
    {
        await using var db = CreateDb();
        db.Users.Add(User.RegisterExternal("demo@prediction.local", "External Demo", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var seeder = CreateSeeder(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true"
        }).Build());

        await seeder.SeedAsync();

        var sameEmailUsers = await db.Users
            .Where(user => user.NormalizedEmail == "DEMO@PREDICTION.LOCAL")
            .ToListAsync();
        Assert.Equal(2, sameEmailUsers.Count);
        Assert.Single(sameEmailUsers, user => user.PasswordLoginEnabled);
        Assert.Single(sameEmailUsers, user => !user.PasswordLoginEnabled);
    }

    [Fact]
    public async Task Seeder_refuses_to_promote_an_admin_email_already_used_by_an_external_identity()
    {
        await using var db = CreateDb();
        db.Users.Add(User.RegisterExternal("admin@prediction.local", "External Admin", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var seeder = CreateSeeder(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true"
        }).Build());

        await Assert.ThrowsAsync<InvalidOperationException>(() => seeder.SeedAsync());
    }

    [Fact]
    public async Task Seeder_refuses_to_take_over_a_non_admin_password_account_by_email()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var user = User.Register("admin@prediction.local", "not_admin", "Not Admin", now);
        user.SetPasswordHash("existing-password-hash", now);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var seeder = CreateSeeder(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true"
        }).Build());

        await Assert.ThrowsAsync<InvalidOperationException>(() => seeder.SeedAsync());
        Assert.Equal(UserRole.User, user.Role);
    }

    [Fact]
    public async Task Seeder_rotates_an_existing_admin_password_when_the_configured_secret_changes()
    {
        await using var db = CreateDb();
        var firstConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminPassword"] = "First-Admin-Secret-947!"
        }).Build();
        await CreateSeeder(db, firstConfiguration).SeedAsync();
        var admin = await db.Users.SingleAsync(user => user.Role == UserRole.Admin);
        var hasher = new PasswordHasher<User>();
        Assert.Equal(PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(admin, admin.PasswordHash!, "First-Admin-Secret-947!"));

        var rotatedConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminPassword"] = "Rotated-Admin-Secret-581!"
        }).Build();
        await CreateSeeder(db, rotatedConfiguration).SeedAsync();

        Assert.Equal(PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(admin, admin.PasswordHash!, "First-Admin-Secret-947!"));
        Assert.Equal(PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(admin, admin.PasswordHash!, "Rotated-Admin-Secret-581!"));
    }

    [Fact]
    public async Task Demo_seed_path_never_replaces_an_existing_admin_password()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var existingAdmin = User.Register("existing-admin@example.test", "existing_admin", "Existing Admin", now);
        existingAdmin.PromoteToAdmin(now);
        var hasher = new PasswordHasher<User>();
        existingAdmin.SetPasswordHash(hasher.HashPassword(existingAdmin, "Existing-Admin-Secret-947!"), now);
        db.Users.Add(existingAdmin);
        await db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:AdminEmail"] = "new-seed-admin@example.test",
            ["Seed:DemoEmail"] = "existing-admin@example.test"
        }).Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateSeeder(db, configuration).SeedAsync());

        Assert.Equal(UserRole.Admin, existingAdmin.Role);
        Assert.Equal(PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(existingAdmin, existingAdmin.PasswordHash!, "Existing-Admin-Secret-947!"));
        Assert.Equal(PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(existingAdmin, existingAdmin.PasswordHash!, "Demo-Test-Secret-581!"));
    }

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"launch-economics-{Guid.NewGuid():N}").Options);

    private static DemoDataSeeder CreateSeeder(PredictionMarketDbContext db, IConfiguration configuration)
    {
        var testConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:AdminPassword"] = "Admin-Test-Secret-947!",
                ["Seed:DemoPassword"] = "Demo-Test-Secret-581!"
            })
            .AddConfiguration(configuration)
            .Build();
        return new DemoDataSeeder(db, testConfiguration, new PasswordHasher<User>(), TimeProvider.System,
            NullLogger<DemoDataSeeder>.Instance);
    }
}
