using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Administration;

public enum AdminAccountStatus { Active, Disabled }

/// <summary>
/// A staff login of the admin panel. Administrators are not trading clients: they have no wallet and sign in through
/// their own endpoint and cookie. Each belongs to one white label, and a role gives the permissions inside it.
/// The platform white label's administrators may see every white label; a super admin holds every permission.
/// </summary>
public sealed class AdminAccount
{
    public const int MaximumEmailLength = 320;
    public const int MaximumDisplayNameLength = 80;

    private AdminAccount() { }

    private AdminAccount(Guid id, string email, string displayName, Guid whiteLabelId, Guid roleId, bool isSuperAdmin,
        Guid? createdByAdminId, DateTimeOffset now)
    {
        if (whiteLabelId == Guid.Empty) throw new DomainException("admin_white_label_required");
        if (roleId == Guid.Empty) throw new DomainException("admin_role_required");
        Id = id;
        SetEmail(email);
        Rename(displayName, now);
        WhiteLabelId = whiteLabelId;
        RoleId = roleId;
        IsSuperAdmin = isSuperAdmin;
        Status = AdminAccountStatus.Active;
        CreatedByAdminId = createdByAdminId;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? PasswordHash { get; private set; }
    public Guid WhiteLabelId { get; private set; }
    public Guid RoleId { get; private set; }
    public bool IsSuperAdmin { get; private set; }
    public AdminAccountStatus Status { get; private set; }
    public Guid? CreatedByAdminId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static AdminAccount Create(string email, string displayName, Guid whiteLabelId, Guid roleId,
        Guid? createdByAdminId, DateTimeOffset now) =>
        new(Guid.NewGuid(), email, displayName, whiteLabelId, roleId, false, createdByAdminId, now);

    public static AdminAccount CreateSuperAdmin(string email, string displayName, Guid platformWhiteLabelId, Guid roleId,
        DateTimeOffset now) =>
        new(Guid.NewGuid(), email, displayName, platformWhiteLabelId, roleId, true, null, now);

    public void SetPasswordHash(string passwordHash, DateTimeOffset now)
    {
        var trimmed = passwordHash?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 512) throw new DomainException("admin_password_hash_invalid");
        PasswordHash = trimmed;
        UpdatedAt = now;
    }

    public void Rename(string displayName, DateTimeOffset now)
    {
        var trimmed = displayName?.Trim() ?? string.Empty;
        if (trimmed.Length is < 2 or > MaximumDisplayNameLength) throw new DomainException("admin_display_name_invalid");
        DisplayName = trimmed;
        UpdatedAt = now;
    }

    public void ChangeRole(Guid roleId, DateTimeOffset now)
    {
        if (roleId == Guid.Empty) throw new DomainException("admin_role_required");
        RoleId = roleId;
        UpdatedAt = now;
    }

    public void PromoteToSuperAdmin(DateTimeOffset now) { IsSuperAdmin = true; UpdatedAt = now; }
    public void Disable(DateTimeOffset now) { Status = AdminAccountStatus.Disabled; UpdatedAt = now; }
    public void Enable(DateTimeOffset now) { Status = AdminAccountStatus.Active; UpdatedAt = now; }

    private void SetEmail(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumEmailLength || trimmed.IndexOf('@') <= 0 ||
            trimmed.EndsWith("@admin.invalid", StringComparison.OrdinalIgnoreCase))
            throw new DomainException("admin_email_invalid");
        Email = trimmed;
        NormalizedEmail = trimmed.ToUpperInvariant();
    }
}

/// <summary>
/// A named set of permissions. System roles are shared by every white label and their permissions come from
/// <see cref="AdminPermissions.SystemRoles"/>, so a catalog change applies without rewriting rows. A custom role
/// belongs to one white label and stores its own permission list.
/// </summary>
public sealed class AdminRole
{
    public const int MaximumNameLength = 80;

    private AdminRole() { }

    public Guid Id { get; private set; }
    public Guid? WhiteLabelId { get; private set; }
    public string? Key { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public bool IsSystem { get; private set; }
    public List<string> Permissions { get; private set; } = [];
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static AdminRole CreateSystem(AdminSystemRoleDefinition definition, DateTimeOffset now) => new()
    {
        Id = definition.Id, WhiteLabelId = null, Key = definition.Key, Name = definition.NameRu, IsSystem = true,
        Permissions = [], CreatedAt = now, UpdatedAt = now
    };

    public static AdminRole CreateCustom(Guid whiteLabelId, string name, IEnumerable<string> permissions, DateTimeOffset now)
    {
        var role = new AdminRole { Id = Guid.NewGuid(), WhiteLabelId = whiteLabelId, IsSystem = false, CreatedAt = now };
        role.Update(name, permissions, now);
        return role;
    }

    public void Update(string name, IEnumerable<string> permissions, DateTimeOffset now)
    {
        if (IsSystem) throw new DomainException("admin_system_role_immutable");
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is < 2 or > MaximumNameLength) throw new DomainException("admin_role_name_invalid");
        Name = trimmed;
        Permissions = [.. AdminPermissions.NormalizeCustom(permissions, WhiteLabelId!.Value)];
        UpdatedAt = now;
    }

    /// <summary>The permissions this role grants before the administrator's white-label scope is applied.</summary>
    public IReadOnlyList<string> GrantedPermissions =>
        IsSystem ? AdminPermissions.SystemRole(Id)?.Permissions ?? [] : Permissions;
}
