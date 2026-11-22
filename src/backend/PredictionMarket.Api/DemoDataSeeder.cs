using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public sealed class DemoDataSeeder(
    PredictionMarketDbContext db,
    IConfiguration configuration,
    IPasswordHasher<Account> passwordHasher,
    IPasswordHasher<AdminAccount> adminPasswordHasher,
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
        if (GetTreasuryBootstrapAtoms(configuration) - GetSystemCollateralBootstrapAtoms(configuration) < GetWelcomeGrantAtoms(configuration))
            throw new InvalidOperationException("Seed Treasury cannot fund the system collateral and welcome grants.");
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        ValidateConfiguration(configuration);
        if (!configuration.GetValue("Seed:Enabled", true))
        {
            logger.LogInformation("Seed is disabled; no bootstrap identities, wallets or catalog rows were created.");
            return;
        }

        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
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
        await EnsureAdminAsync(adminEmail, ReadRequiredSeedPassword(configuration, "Seed:AdminPassword"), now, cancellationToken);
        await EnsureUserAsync(demoEmail, ReadRequiredSeedPassword(configuration, "Seed:DemoPassword"),
            configuration["Seed:DemoUsername"] ?? "demo_trader", "Демо-трейдер", treasury, welcomeGrantAtoms, now, cancellationToken);
        await EnsureCategoryAsync("crypto", "Криптовалюты", 0, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Launch infrastructure bootstrap is ready. Admin: {AdminEmail}; demo user: {DemoEmail}. Hourly automation owns launch market creation.",
            adminEmail, demoEmail);
    }

    /// <summary>
    /// The bootstrap administrator is a platform administrator in <c>admin_accounts</c> (ADR 0004), never a client.
    /// An upgraded administrator keeps the role the migration gave it; the super-admin flag is only ever added.
    /// </summary>
    private async Task EnsureAdminAsync(string email, string password, DateTimeOffset now, CancellationToken ct)
    {
        await EnsureSystemRolesAsync(now, ct);
        var normalized = email.Trim().ToUpperInvariant();
        var admin = await db.AdminAccounts.SingleOrDefaultAsync(x => x.NormalizedEmail == normalized, ct);
        var superAdmin = configuration.GetValue("Seed:AdminIsSuperAdmin", false);
        if (admin is null)
        {
            admin = superAdmin
                ? AdminAccount.CreateSuperAdmin(email, "Администратор", WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, now)
                : AdminAccount.Create(email, "Администратор", WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, null, now);
            admin.SetPasswordHash(adminPasswordHasher.HashPassword(admin, password), now);
            db.AdminAccounts.Add(admin);
            return;
        }
        if (admin.WhiteLabelId != WhiteLabel.PlatformId)
            throw new InvalidOperationException("The configured admin email belongs to a white-label administrator.");
        var verification = string.IsNullOrWhiteSpace(admin.PasswordHash)
            ? PasswordVerificationResult.Failed
            : adminPasswordHasher.VerifyHashedPassword(admin, admin.PasswordHash, password);
        if (verification is PasswordVerificationResult.Failed or PasswordVerificationResult.SuccessRehashNeeded)
            admin.SetPasswordHash(adminPasswordHasher.HashPassword(admin, password), now);
        if (superAdmin) admin.PromoteToSuperAdmin(now);
    }

    private async Task EnsureSystemRolesAsync(DateTimeOffset now, CancellationToken ct)
    {
        foreach (var definition in AdminPermissions.SystemRoles)
            if (!await db.AdminRoles.AnyAsync(x => x.Id == definition.Id, ct))
                db.AdminRoles.Add(AdminRole.CreateSystem(definition, now));

    }

    private async Task EnsureUserAsync(string email, string password, string handle, string displayName, WalletAccount treasury,
        long welcomeGrantAtoms, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        var account = await db.Accounts.SingleOrDefaultAsync(x => x.NormalizedEmail == normalized && x.PasswordLoginEnabled, ct);
        var user = account is null ? null
            : await db.Users.SingleOrDefaultAsync(x => x.AccountId == account.Id && x.WhiteLabelId == WhiteLabel.PlatformId, ct);
        if (user is not null && user.Role == UserRole.Admin)
            throw new InvalidOperationException("The configured demo email is already used by an admin password account.");
        if (account is null)
        {
            user = User.Register(email, handle, displayName, now); user.SetPasswordHash(passwordHasher.HashPassword(user.Account!, password), now);
            db.Users.Add(user);
            var wallet = WalletAccount.CreateUser(user.Id, now); db.WalletAccounts.Add(wallet); Grant(treasury, wallet, welcomeGrantAtoms, $"seed:user:{user.Id}", now);
        }
        else
        {
            if (user is null || !await db.LedgerJournals.AnyAsync(x => x.IdempotencyKey == $"seed:user:{user.Id}", ct))
                throw new InvalidOperationException("The configured demo email belongs to an existing participant.");
            var verification = string.IsNullOrWhiteSpace(account.PasswordHash)
                ? PasswordVerificationResult.Failed
                : passwordHasher.VerifyHashedPassword(account, account.PasswordHash, password);
            if (verification is PasswordVerificationResult.Failed or PasswordVerificationResult.SuccessRehashNeeded)
                account.SetPasswordHash(passwordHasher.HashPassword(account, password), now);
        }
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
