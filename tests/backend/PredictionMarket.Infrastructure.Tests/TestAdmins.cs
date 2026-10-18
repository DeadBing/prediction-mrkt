using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Branding;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>Administrators are separate accounts since ADR 0004; tests create them the way the platform does.</summary>
internal static class TestAdmins
{
    public static AdminAccount Platform(string email, string displayName, DateTimeOffset now, bool superAdmin = false)
    {
        var name = displayName.Trim().Length >= 2 ? displayName.Trim() : "Administrator";
        if (name.Length > AdminAccount.MaximumDisplayNameLength) name = name[..AdminAccount.MaximumDisplayNameLength];
        return superAdmin
            ? AdminAccount.CreateSuperAdmin(email, name, WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, now)
            : AdminAccount.Create(email, name, WhiteLabel.PlatformId, AdminPermissions.PlatformAdminRoleId, null, now);
    }
}
