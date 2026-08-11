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

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"launch-economics-{Guid.NewGuid():N}").Options);

    private static DemoDataSeeder CreateSeeder(PredictionMarketDbContext db, IConfiguration configuration) =>
        new(db, configuration, new PasswordHasher<User>(), TimeProvider.System, NullLogger<DemoDataSeeder>.Instance);
}
