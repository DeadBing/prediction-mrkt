using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Administration;

/// <summary>
/// Administrator identities used as actors of platform operations. Since ADR 0004 administrators are
/// <c>admin_accounts</c> rows, never client <c>users</c> rows; every immutable actor column references them.
/// </summary>
public static class AdminActors
{
    internal const string LockAdminSql = "SELECT * FROM admin_accounts WHERE \"Id\" = {0} FOR UPDATE";

    /// <summary>
    /// The deterministic actor recorded on automated resolutions: the earliest active administrator of the platform
    /// white label. A white-label administrator is never an automation actor.
    /// </summary>
    public static Task<Guid?> FindAutomationActorAsync(PredictionMarketDbContext db, CancellationToken cancellationToken) =>
        db.AdminAccounts.AsNoTracking()
            .Where(x => x.Status == AdminAccountStatus.Active && x.WhiteLabelId == WhiteLabel.PlatformId)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);

    public static async Task<bool> IsActivePlatformAdminAsync(PredictionMarketDbContext db, Guid? id, CancellationToken cancellationToken) =>
        id is { } value && await db.AdminAccounts.AnyAsync(x => x.Id == value && x.Status == AdminAccountStatus.Active &&
            x.WhiteLabelId == WhiteLabel.PlatformId, cancellationToken);

    public static Task<bool> IsActiveSuperAdminAsync(PredictionMarketDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.AdminAccounts.AsNoTracking().AnyAsync(x => x.Id == id && x.Status == AdminAccountStatus.Active && x.IsSuperAdmin &&
            x.WhiteLabelId == WhiteLabel.PlatformId, cancellationToken);

    /// <summary>
    /// Locks an administrator row inside the caller's transaction. It takes the position the actor's former
    /// <c>users</c> row lock had in each protocol, so no acquisition order is reversed.
    /// </summary>
    public static async Task<AdminAccount?> LockAsync(PredictionMarketDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? await db.AdminAccounts.FromSqlRaw(LockAdminSql, id).SingleOrDefaultAsync(cancellationToken)
            : await db.AdminAccounts.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

    public static bool IsActivePlatformAdmin(AdminAccount? admin) =>
        admin is { Status: AdminAccountStatus.Active } && admin.WhiteLabelId == WhiteLabel.PlatformId;

    public static bool IsActiveSuperAdmin(AdminAccount? admin) => IsActivePlatformAdmin(admin) && admin!.IsSuperAdmin;
}
