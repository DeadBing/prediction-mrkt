using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Administration;

public sealed record AdminPermissionDefinition(string Key, string Section, string NameRu, string NameEn, bool PlatformOnly);

public sealed record AdminSystemRoleDefinition(Guid Id, string Key, string NameRu, string NameEn, bool PlatformOnly,
    IReadOnlyList<string> Permissions);

/// <summary>
/// The closed catalog of administrator permissions (ADR 0004). A permission is either scoped to one white label or
/// platform-only. A platform-only permission is effective only for an administrator of the platform white label;
/// it is never granted to a white-label role, whatever a stored row says.
/// </summary>
public static class AdminPermissions
{
    public const string DashboardRead = "dashboard.read";
    public const string UsersRead = "users.read";
    public const string UsersManage = "users.manage";
    public const string DocumentsRead = "documents.read";
    public const string DocumentsManage = "documents.manage";
    public const string SupportRead = "support.read";
    public const string SupportManage = "support.manage";
    public const string SessionsRead = "sessions.read";
    public const string SessionsManage = "sessions.manage";
    public const string CrossesRead = "crosses.read";
    public const string PaymentsRead = "payments.read";
    public const string PaymentsManage = "payments.manage";
    public const string RiskRead = "risk.read";
    public const string RiskManage = "risk.manage";
    public const string StatisticsRead = "statistics.read";
    public const string MarketsRead = "markets.read";
    public const string MarketVisibilityManage = "market-visibility.manage";
    public const string WhiteLabelSettingsManage = "wl-settings.manage";
    public const string AdminsRead = "admins.read";
    public const string AdminsManage = "admins.manage";

    public const string PlatformMarkets = "platform.markets";
    public const string PlatformOperations = "platform.operations";
    public const string PlatformMarketMaking = "platform.market-making";
    public const string PlatformWhiteLabels = "platform.white-labels";
    public const string PlatformRiskRules = "platform.risk-rules";

    public static readonly IReadOnlyList<AdminPermissionDefinition> Catalog =
    [
        new(DashboardRead, "control-panel", "Панель управления", "Control panel", false),
        new(UsersRead, "users", "Просмотр пользователей", "View users", false),
        new(UsersManage, "users", "Управление пользователями", "Manage users", false),
        new(DocumentsRead, "users", "Просмотр документов", "View documents", false),
        new(DocumentsManage, "users", "Проверка документов", "Review documents", false),
        new(SupportRead, "users", "Просмотр чатов", "View chats", false),
        new(SupportManage, "users", "Ответы в чатах", "Answer chats", false),
        new(SessionsRead, "users", "Онлайн, сессии и входы", "Online, sessions and logins", false),
        new(SessionsManage, "users", "Завершение сессий", "Revoke sessions", false),
        new(CrossesRead, "users", "Пересечения пользователей", "User crosses", false),
        new(PaymentsRead, "payments", "Просмотр платежей", "View payments", false),
        new(PaymentsManage, "payments", "Обработка платежей", "Process payments", false),
        new(RiskRead, "risk", "Мониторинг рисков", "Risk monitoring", false),
        new(RiskManage, "risk", "Разбор риск-сигналов", "Review risk alerts", false),
        new(StatisticsRead, "statistics", "Статистика", "Statistics", false),
        new(MarketsRead, "markets", "События, рынки, резолюции и споры", "Events, markets, resolutions and disputes", false),
        new(MarketVisibilityManage, "markets", "Доступные категории и события", "Available categories and events", false),
        new(WhiteLabelSettingsManage, "white-label", "Настройки бренда", "Brand settings", false),
        new(AdminsRead, "administrators", "Просмотр администраторов", "View administrators", false),
        new(AdminsManage, "administrators", "Управление администраторами", "Manage administrators", false),
        new(PlatformMarkets, "platform", "Управление рынками и резолюциями", "Manage markets and resolutions", true),
        new(PlatformOperations, "platform", "Операции платформы", "Platform operations", true),
        new(PlatformMarketMaking, "platform", "Маркет-мейкинг и комиссии", "Market making and fees", true),
        new(PlatformWhiteLabels, "platform", "Управление White Label", "Manage white labels", true),
        new(PlatformRiskRules, "platform", "Правила риск-мониторинга", "Risk monitoring rules", true)
    ];

    public static readonly IReadOnlySet<string> All = Catalog.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
    public static readonly IReadOnlySet<string> Tenant = Catalog.Where(x => !x.PlatformOnly).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
    public static readonly IReadOnlySet<string> PlatformOnly = Catalog.Where(x => x.PlatformOnly).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);

    public static readonly Guid OwnerRoleId = new("7a000000-0000-4000-8000-000000000001");
    public static readonly Guid WhiteLabelAdminRoleId = new("7a000000-0000-4000-8000-000000000002");
    public static readonly Guid SupportRoleId = new("7a000000-0000-4000-8000-000000000003");
    public static readonly Guid FinanceRoleId = new("7a000000-0000-4000-8000-000000000004");
    public static readonly Guid RiskManagerRoleId = new("7a000000-0000-4000-8000-000000000005");
    public static readonly Guid MarketManagerRoleId = new("7a000000-0000-4000-8000-000000000006");
    public static readonly Guid ViewerRoleId = new("7a000000-0000-4000-8000-000000000007");
    public static readonly Guid PlatformAdminRoleId = new("7a000000-0000-4000-8000-000000000008");

    private static readonly string[] Reads =
        Catalog.Where(x => !x.PlatformOnly && (x.Key.EndsWith(".read", StringComparison.Ordinal))).Select(x => x.Key).ToArray();

    public static readonly IReadOnlyList<AdminSystemRoleDefinition> SystemRoles =
    [
        new(OwnerRoleId, "owner", "Владелец WL", "WL Owner", false, Tenant.ToArray()),
        new(WhiteLabelAdminRoleId, "wl_admin", "Администратор WL", "WL Admin", false,
            Tenant.Where(x => x != WhiteLabelSettingsManage).ToArray()),
        new(SupportRoleId, "support", "Поддержка", "Support", false,
            [DashboardRead, UsersRead, DocumentsRead, DocumentsManage, SupportRead, SupportManage, SessionsRead]),
        new(FinanceRoleId, "finance", "Финансы", "Finance", false,
            [DashboardRead, UsersRead, PaymentsRead, PaymentsManage, StatisticsRead]),
        new(RiskManagerRoleId, "risk_manager", "Риск-менеджер", "Risk Manager", false,
            [DashboardRead, UsersRead, SessionsRead, CrossesRead, RiskRead, RiskManage, MarketsRead, StatisticsRead]),
        new(MarketManagerRoleId, "market_manager", "Менеджер рынков", "Market Manager", false,
            [DashboardRead, MarketsRead, MarketVisibilityManage]),
        new(ViewerRoleId, "viewer", "Наблюдатель / аналитик", "Viewer / Analyst", false, [.. Reads]),
        new(PlatformAdminRoleId, "platform_admin", "Администратор платформы", "Platform administrator", true, All.ToArray())
    ];

    public static AdminSystemRoleDefinition? SystemRole(Guid roleId) => SystemRoles.SingleOrDefault(x => x.Id == roleId);

    /// <summary>
    /// The permissions an administrator actually holds. A super admin holds every permission. A white-label
    /// administrator never holds a platform-only permission, even if a role row lists one.
    /// </summary>
    public static IReadOnlySet<string> Effective(bool isSuperAdmin, Guid whiteLabelId, IEnumerable<string> rolePermissions)
    {
        if (isSuperAdmin) return All;
        var platform = whiteLabelId == Branding.WhiteLabel.PlatformId;
        return rolePermissions.Where(x => All.Contains(x) && (platform || !PlatformOnly.Contains(x)))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Validates and normalises a custom role's permission list.</summary>
    public static string[] NormalizeCustom(IEnumerable<string>? permissions, Guid whiteLabelId)
    {
        var normalized = (permissions ?? []).Select(x => x?.Trim() ?? string.Empty).Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (normalized.Length == 0) throw new DomainException("admin_role_permissions_required");
        if (normalized.Any(x => !All.Contains(x))) throw new DomainException("admin_permission_unknown");
        if (whiteLabelId != Branding.WhiteLabel.PlatformId && normalized.Any(PlatformOnly.Contains))
            throw new DomainException("admin_permission_platform_only");
        return normalized;
    }
}
