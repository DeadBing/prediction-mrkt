import type { IconName } from "../components/icon";

export type NavigationItem = { href: string; label: string; icon: IconName; permission: string };

/**
 * Sections follow the administrator's permissions (ADR 0004). Platform operations carry platform-only permissions,
 * so a white-label administrator never sees them; the API enforces the same rule on every request.
 */
export const navigation: Array<{ label?: string; items: NavigationItem[] }> = [
  { items: [{ href: "/", label: "Панель управления", icon: "home", permission: "dashboard.read" }] },
  {
    label: "Пользователи",
    items: [
      { href: "/users", label: "Пользователи", icon: "users", permission: "users.read" },
      { href: "/users/documents", label: "Документы", icon: "document", permission: "documents.read" },
      { href: "/users/support/active", label: "Активные чаты", icon: "help", permission: "support.read" },
      { href: "/users/support/history", label: "История чатов", icon: "archive", permission: "support.read" },
      { href: "/users/online", label: "Пользователи онлайн", icon: "activity", permission: "sessions.read" },
      { href: "/users/sessions", label: "Сессии пользователей", icon: "clock", permission: "sessions.read" },
      { href: "/users/logins", label: "История входов", icon: "lock", permission: "sessions.read" },
      { href: "/users/crosses", label: "Пересечения аккаунтов", icon: "layers", permission: "crosses.read" }
    ]
  },
  {
    label: "Платежи",
    items: [
      { href: "/payments/deposits", label: "Депозиты", icon: "arrow-down", permission: "payments.read" },
      { href: "/payments/withdrawals", label: "Выводы", icon: "arrow-up", permission: "payments.read" }
    ]
  },
  { label: "Риски", items: [{ href: "/risk", label: "Мониторинг рисков", icon: "shield", permission: "risk.read" }] },
  {
    label: "Статистика",
    items: [
      { href: "/statistics/general", label: "Общая статистика", icon: "activity", permission: "statistics.read" },
      { href: "/statistics/pnl", label: "Прибыль и убытки", icon: "activity", permission: "statistics.read" },
      { href: "/statistics/payments", label: "Депозиты и выводы", icon: "activity", permission: "statistics.read" },
      { href: "/statistics/users", label: "Статистика пользователей", icon: "activity", permission: "statistics.read" }
    ]
  },
  {
    label: "Операции",
    items: [
      { href: "/natural", label: "Природа", icon: "zap", permission: "platform.operations" },
      { href: "/jobs", label: "Фоновые задачи", icon: "terminal", permission: "platform.operations" },
      { href: "/trading-pilot", label: "Торговые роботы", icon: "activity", permission: "platform.operations" },
      { href: "/audit", label: "Системный журнал", icon: "shield", permission: "platform.operations" }
    ]
  },
  {
    label: "Управление рынком",
    items: [
      { href: "/market-making", label: "Market Making", icon: "activity", permission: "platform.market-making" },
      { href: "/trading-fees", label: "Trading Fees", icon: "wallet", permission: "platform.market-making" },
      { href: "/events", label: "События и рынки", icon: "layers", permission: "markets.read" },
      { href: "/resolution", label: "Решения", icon: "flag", permission: "markets.read" },
      { href: "/disputes", label: "Споры", icon: "shield", permission: "markets.read" }
    ]
  },
  {
    label: "White Label",
    items: [
      { href: "/white-labels", label: "White label", icon: "layers", permission: "platform.white-labels" },
      { href: "/trading-settings", label: "Настройки торговли", icon: "settings", permission: "markets.read" },
      { href: "/administrators", label: "Администраторы", icon: "users", permission: "admins.read" }
    ]
  }
];

const destinations = new Map(navigation.flatMap(section => section.items.map(item => [item.href, item.permission] as const)));

export function permissionForMetricRoute(href: string): string | undefined {
  return destinations.get(href.split(/[?#]/, 1)[0]);
}
