using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public sealed class DemoDataSeeder(
    PredictionMarketDbContext db,
    IConfiguration configuration,
    IPasswordHasher<User> passwordHasher,
    TimeProvider clock,
    ILogger<DemoDataSeeder> logger)
{
    public const long DefaultWelcomeGrantVusd = 10_000;
    public const long DefaultTreasuryBootstrapVusd = 1_000_000;
    public const long DefaultSystemCollateralBootstrapVusd = 10_000;

    public static long GetWelcomeGrantAtoms(IConfiguration configuration) =>
        ReadPositiveVusdAsAtoms(configuration, "Seed:WelcomeGrantVusd", DefaultWelcomeGrantVusd);

    public static long GetTreasuryBootstrapAtoms(IConfiguration configuration) =>
        ReadPositiveVusdAsAtoms(configuration, "Seed:TreasuryBootstrapVusd", DefaultTreasuryBootstrapVusd);

    public static long GetSystemCollateralBootstrapAtoms(IConfiguration configuration) =>
        ReadPositiveVusdAsAtoms(configuration, "Seed:SystemCollateralBootstrapVusd", DefaultSystemCollateralBootstrapVusd);

    public static void ValidateConfiguration(IConfiguration configuration)
    {
        if (!configuration.GetValue("Seed:Enabled", true)) return;

        var adminEmail = (configuration["Seed:AdminEmail"] ?? "admin@prediction.local").Trim();
        var demoEmail = (configuration["Seed:DemoEmail"] ?? "demo@prediction.local").Trim();
        if (string.Equals(adminEmail, demoEmail, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Seed:AdminEmail and Seed:DemoEmail must identify different accounts.");

        var adminPassword = ReadRequiredSeedPassword(configuration, "Seed:AdminPassword");
        var demoPassword = ReadRequiredSeedPassword(configuration, "Seed:DemoPassword");
        if (string.Equals(adminPassword, demoPassword, StringComparison.Ordinal))
            throw new InvalidOperationException("Seed admin and demo accounts must use different passwords.");
        _ = GetWelcomeGrantAtoms(configuration);
        _ = GetTreasuryBootstrapAtoms(configuration);
        _ = GetSystemCollateralBootstrapAtoms(configuration);
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        ValidateConfiguration(configuration);
        if (!configuration.GetValue("Seed:Enabled", true))
        {
            logger.LogInformation("Seed is disabled; no bootstrap identities, wallets or catalog rows were created.");
            return;
        }

        var now = clock.GetUtcNow();
        var welcomeGrantAtoms = GetWelcomeGrantAtoms(configuration);
        var treasuryBootstrapAtoms = GetTreasuryBootstrapAtoms(configuration);
        var systemCollateralBootstrapAtoms = GetSystemCollateralBootstrapAtoms(configuration);
        var treasury = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Kind == WalletAccountKind.Treasury, cancellationToken);
        if (treasury is null)
        {
            treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Launch treasury", now);
            treasury.Credit(treasuryBootstrapAtoms, now); db.WalletAccounts.Add(treasury);
        }
        var marketMaker = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Kind == WalletAccountKind.SystemMarketMaker, cancellationToken);
        if (marketMaker is null)
        {
            marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System collateral account", now);
            db.WalletAccounts.Add(marketMaker);
            Grant(treasury, marketMaker, systemCollateralBootstrapAtoms, "seed:system-collateral", now);
        }

        var adminEmail = configuration["Seed:AdminEmail"] ?? "admin@prediction.local";
        var demoEmail = configuration["Seed:DemoEmail"] ?? "demo@prediction.local";
        await EnsureUserAsync(adminEmail, ReadRequiredSeedPassword(configuration, "Seed:AdminPassword"),
            configuration["Seed:AdminUsername"] ?? "admin", "Администратор", true, treasury, welcomeGrantAtoms, now, cancellationToken);
        await EnsureUserAsync(demoEmail, ReadRequiredSeedPassword(configuration, "Seed:DemoPassword"),
            configuration["Seed:DemoUsername"] ?? "demo_trader", "Демо-трейдер", false, treasury, welcomeGrantAtoms, now, cancellationToken);
        await EnsureCategoryAsync("crypto", "Криптовалюты", 0, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Launch infrastructure bootstrap is ready. Admin: {AdminEmail}; demo user: {DemoEmail}. Hourly automation owns launch market creation.",
            adminEmail, demoEmail);
    }

    private async Task EnsureUserAsync(string email, string password, string handle, string displayName, bool admin, WalletAccount treasury, long welcomeGrantAtoms, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        if (admin && await db.Users.AnyAsync(
                x => x.NormalizedEmail == normalized && !x.PasswordLoginEnabled, ct))
            throw new InvalidOperationException("The configured admin email is already used by an external-only account.");
        var user = await db.Users.SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, ct);
        if (admin && user is not null && user.Role != UserRole.Admin)
            throw new InvalidOperationException("The configured admin email is already used by a non-admin password account.");
        if (!admin && user is not null && user.Role == UserRole.Admin)
            throw new InvalidOperationException("The configured demo email is already used by an admin password account.");
        if (user is null)
        {
            user = User.Register(email, handle, displayName, now); user.SetPasswordHash(passwordHasher.HashPassword(user, password), now);
            if (admin) user.PromoteToAdmin(now); db.Users.Add(user);
            var wallet = WalletAccount.CreateUser(user.Id, now); db.WalletAccounts.Add(wallet); Grant(treasury, wallet, welcomeGrantAtoms, $"seed:user:{user.Id}", now);
        }
        else
        {
            var verification = string.IsNullOrWhiteSpace(user.PasswordHash)
                ? PasswordVerificationResult.Failed
                : passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
            if (verification is PasswordVerificationResult.Failed or PasswordVerificationResult.SuccessRehashNeeded)
                user.SetPasswordHash(passwordHasher.HashPassword(user, password), now);
        }
        if (admin && configuration.GetValue("Seed:AdminIsSuperAdmin", false)) user.PromoteToSuperAdmin(now);
    }

    private async Task<Category> EnsureCategoryAsync(string slug, string title, int sort, CancellationToken ct)
    {
        var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == slug, ct);
        if (category is null) { category = Category.Create(slug, title); category.Update(title, sort, true); db.Categories.Add(category); }
        return category;
    }

    private void Grant(WalletAccount treasury, WalletAccount recipient, long amount, string key, DateTimeOffset now)
    {
        treasury.Debit(amount, now); recipient.Credit(amount, now);
        var journal = LedgerJournal.Create(LedgerJournalType.Grant, key, key, now)
            .Add(treasury.Id, LedgerBucket.Available, -amount).Add(recipient.Id, LedgerBucket.Available, amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }

    private static long ReadPositiveVusdAsAtoms(IConfiguration configuration, string key, long defaultVusd)
    {
        var vusd = configuration.GetValue<long?>(key) ?? defaultVusd;
        if (vusd <= 0) throw new DomainException($"{key} must be a positive whole VUSD amount.");
        return MarketConstants.VusdToAtoms(vusd);
    }

    private static string ReadRequiredSeedPassword(IConfiguration configuration, string key)
    {
        var password = configuration[key];
        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException($"{key} is required while Seed:Enabled=true.");
        if (password.StartsWith("replace-with-", StringComparison.OrdinalIgnoreCase) ||
            password is "ChangeMe123!" or "Admin123!ChangeMe" or "Demo123!ChangeMe")
            throw new InvalidOperationException($"{key} still contains a public example password; configure a unique secret.");
        if (password.Length < 16 || !password.Any(char.IsUpper) || !password.Any(char.IsLower) ||
            !password.Any(char.IsDigit) || !password.Any(ch => !char.IsLetterOrDigit(ch)))
            throw new InvalidOperationException($"{key} must contain at least 16 characters with upper/lower case, a number and a symbol.");
        return password;
    }

}
