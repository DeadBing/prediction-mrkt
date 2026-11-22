"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { AuthRequestError, getCurrentAdmin, canReadBrands, hasPermission, logoutAdmin, type AdminSession } from "@/lib/auth-api";
import { getWhiteLabelOptions, type WhiteLabelOption } from "@/lib/admin-client-api";
import { browserSelectedWhiteLabel, setBrowserSelectedWhiteLabel } from "@/lib/white-label-scope";
import { BrandMark, BrandWord } from "./brand-logo";
import { Icon, type IconName } from "./icon";
import { LocaleSwitch } from "./locale-switch";
import { operationModules, statisticViews } from "@/lib/client-operations";

type NavigationItem = { href: string; label: string; icon: IconName; permission: string };

/**
 * Sections follow the administrator's permissions (ADR 0004). Platform operations carry platform-only permissions,
 * so a white-label administrator never sees them; the API enforces the same rule on every request.
 */
const navigation: Array<{ label?: string; items: NavigationItem[] }> = [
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

const AdminSessionContext = createContext<AdminSession | null>(null);

/** The signed-in administrator, for components that adapt to its permissions and white label. */
export function useAdminSession(): AdminSession | null {
  return useContext(AdminSessionContext);
}

const titles: Record<string, string> = {
  "trading-fees": "Trading Fees",
  "market-making": "Market Making",
  events: "События и рынки",
  markets: "Мониторинг рынка",
  resolution: "Центр решений",
  disputes: "Споры по решениям",
  users: "Пользователи",
  "white-labels": "White label",
  administrators: "Администраторы",
  "trading-settings": "Настройки торговли",
  forbidden: "Недостаточно прав",
  natural: "Природа",
  jobs: "Фоновые задачи",
  audit: "Системный журнал",
};

const mockSession: AdminSession = {
  id: "mock-admin",
  email: "mock@puls.local",
  displayName: "Mock Admin",
  role: "Admin",
  isSuperAdmin: true,
  isPlatform: true,
  whiteLabelId: "6f1b8c9e-0000-4000-8000-000000000001",
  whiteLabelName: "Premarex",
  permissions: [],
};

export function AdminShell({ children, mockMode }: { children: ReactNode; mockMode: boolean }) {
  const pathname = usePathname();
  const router = useRouter();
  const { t } = useAdminI18n();
  const [mobileOpen, setMobileOpen] = useState(false);
  const [logoutPending, setLogoutPending] = useState(false);
  const authGeneration = useRef(0);
  const [authAttempt, setAuthAttempt] = useState(0);
  const [auth, setAuth] = useState<
    | { state: "checking" }
    | { state: "authenticated"; session: AdminSession }
    | { state: "unauthorized" | "forbidden" | "unavailable"; message: string }
  >(mockMode ? { state: "authenticated", session: mockSession } : { state: "checking" });
  const isLoginPage = pathname === "/login" || pathname === "/admin/login" || pathname.endsWith("/login");
  const segment = pathname.split("/").filter(Boolean)[0];
  const navigationPath = pathname.startsWith("/markets/") ? "/events" : pathname;
  const currentSession = auth.state === "authenticated" ? auth.session : null;
  // A white-label administrator edits its own brand; the catalog of every brand belongs to the platform.
  const ownBrandItem: NavigationItem | null = currentSession && !currentSession.isPlatform && canReadBrands(currentSession)
    ? { href: `/white-labels/${currentSession.whiteLabelId}`, label: "Настройки бренда", icon: "layers", permission: "wl-settings.manage" }
    : null;
  const visibleNavigation = navigation
    .map((group) => ({
      ...group,
      items: [...group.items, ...(group.label === "White Label" && ownBrandItem ? [ownBrandItem] : [])]
        .filter((item) => item.href === "/white-labels" ? !!currentSession?.isPlatform && canReadBrands(currentSession) : item === ownBrandItem || mockMode || hasPermission(currentSession, item.permission)),
    }))
    .filter((group) => group.items.length > 0);
  const [whiteLabels, setWhiteLabels] = useState<WhiteLabelOption[]>([]);
  const [selectedWhiteLabel, setSelectedWhiteLabel] = useState<string>("");
  const showWhiteLabelFilter = !mockMode && currentSession?.isPlatform === true && whiteLabels.length > 1;
  const activeHref = visibleNavigation.flatMap((group) => group.items)
    .filter((item) => navigationPath === item.href || navigationPath.startsWith(item.href + "/"))
    .sort((left, right) => right.href.length - left.href.length)[0]?.href;
  const openGroup = visibleNavigation.find((group) => group.label && group.items.some((item) => item.href === activeHref))
    ?? visibleNavigation.find((group) => group.label);

  const signOut = async () => {
    if (logoutPending) return;
    setLogoutPending(true);
    try {
      if (!mockMode) await logoutAdmin();
      authGeneration.current++;
      setAuth(mockMode ? { state: "authenticated", session: mockSession } : { state: "checking" });
      setWhiteLabels([]);
      setSelectedWhiteLabel("");
      setBrowserSelectedWhiteLabel(null);
      router.replace("/login");
      router.refresh();
    } catch {
      setAuth({ state: "unavailable", message: "Не удалось выйти из панели" });
    } finally {
      setLogoutPending(false);
    }
  };

  useEffect(() => {
    if (isLoginPage || mockMode) return;
    let cancelled = false;
    const generation = authGeneration.current;
    void getCurrentAdmin()
      .then((session) => { if (!cancelled && generation === authGeneration.current) setAuth({ state: "authenticated", session }); })
      .catch((error: unknown) => {
        if (cancelled || generation !== authGeneration.current) return;
        if (error instanceof AuthRequestError && error.status === 401) {
          setWhiteLabels([]); setSelectedWhiteLabel(""); setBrowserSelectedWhiteLabel(null);
          setAuth({ state: "unauthorized", message: "Сессия не найдена или истекла" });
        } else if (error instanceof AuthRequestError && error.status === 403) {
          setAuth({ state: "forbidden", message: error.message });
        } else {
          setAuth({ state: "unavailable", message: "Не удалось связаться с API авторизации" });
        }
      });
    return () => { cancelled = true; };
  }, [authAttempt, isLoginPage, mockMode]);

  useEffect(() => {
    if (mockMode || isLoginPage || currentSession?.isPlatform !== true) return;
    let cancelled = false;
    const generation = authGeneration.current;
    void getWhiteLabelOptions().then((options) => {
      if (cancelled || generation !== authGeneration.current) return;
      setWhiteLabels(options);
      setSelectedWhiteLabel(browserSelectedWhiteLabel() ?? "");
    }).catch(() => { if (!cancelled) setWhiteLabels([]); });
    return () => { cancelled = true; };
  }, [currentSession?.isPlatform, isLoginPage, mockMode]);

  const changeWhiteLabelFilter = (value: string) => {
    setSelectedWhiteLabel(value);
    setBrowserSelectedWhiteLabel(value || null);
    router.refresh();
  };

  useEffect(() => {
    if (mockMode || isLoginPage) return;
    const handleAuthError = (event: Event) => {
      const status = (event as CustomEvent<{ status?: number }>).detail?.status;
      authGeneration.current++;
      setWhiteLabels([]); setSelectedWhiteLabel(""); setBrowserSelectedWhiteLabel(null);
      setAuth(status === 403
        ? { state: "forbidden", message: "Аккаунт не имеет доступа к административным операциям" }
        : { state: "unauthorized", message: "Сессия истекла. Войдите снова." });
    };
    window.addEventListener("puls:admin-auth-error", handleAuthError);
    return () => window.removeEventListener("puls:admin-auth-error", handleAuthError);
  }, [isLoginPage, mockMode]);

  if (isLoginPage) return <>{children}</>;

  const session = currentSession;
  const initials = session?.displayName
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part.slice(0, 1))
    .join("")
    .toUpperCase() || (t("АД"));

  return (
    <div className="admin-shell">
      <aside id="admin-navigation" className={`sidebar ${mobileOpen ? "sidebar--open" : ""}`}>
        <div className="sidebar__brand">
          <Link href="/" className="brand" onClick={() => setMobileOpen(false)}>
            <BrandMark size={30} />
            <span>
              <BrandWord />
              <small>{t("Рыночные операции")}</small>
            </span>
          </Link>
          <button className="sidebar__close" type="button" onClick={() => setMobileOpen(false)} aria-label={t("Закрыть меню")}>
            <Icon name="x" width={20} height={20} />
          </button>
        </div>

        <div className="environment-chip">
          <span className="environment-chip__pulse" />
          <span>
            <small>{t("Окружение")}</small>
            <strong>{t(mockMode ? "MVP · демонстрационные данные" : "MVP · API подключён")}</strong>
          </span>
        </div>

        {/* Remount native disclosures on navigation, including browser back/forward. */}
        <nav className="sidebar__nav" aria-label={t("Основная навигация")} key={pathname}>
          {visibleNavigation.map((group, index) => {
            const items = group.items.map((item) => {
              const active = item.href === activeHref;
              return (
                <Link href={item.href} aria-current={active ? "page" : undefined} className={`nav-item ${active ? "nav-item--active" : ""}`} key={item.href} onClick={() => setMobileOpen(false)}>
                  <Icon name={item.icon} width={19} height={19} />
                  <span>{t(item.label)}</span>
                </Link>
              );
            });
            return group.label ? (
              <details className="nav-group" name="admin-navigation-groups" open={group === openGroup} key={group.label}>
                <summary className={`nav-group__label ${group.items.some((item) => item.href === activeHref) ? "nav-group__label--active" : ""}`}>
                  <span>{t(group.label)}</span>
                  <Icon name="chevron-down" width={16} height={16} />
                </summary>
                {items}
              </details>
            ) : <div className="nav-group" key={index}>{items}</div>;
          })}
        </nav>

        <div className="sidebar__integrity">
          <div className="integrity-orbit"><span /></div>
          <div>
            <small>{t("Контур доступа")}</small>
            <strong>Cookie + CSRF</strong>
            <span>{session ? t("Роль · {role}", { role: session.isSuperAdmin ? "SUPER_ADMIN" : session.adminRoleName ?? String(session.role) }) : t("Проверка сессии")}</span>
            {session?.whiteLabelName ? <span>{t("White Label · {name}", { name: session.whiteLabelName })}</span> : null}
          </div>
        </div>

        <div className="sidebar__profile">
          <span className="avatar avatar--admin">{initials}</span>
          <span>
            <strong>{session?.displayName ?? t("Нет активной сессии")}</strong>
            <small>{session?.email ?? t("Требуется вход")}</small>
          </span>
        </div>
      </aside>

      {mobileOpen ? <button className="sidebar-backdrop" type="button" aria-label={t("Закрыть меню")} onClick={() => setMobileOpen(false)} /> : null}

      <div className="workspace">
        <header className="topbar">
          <div className="topbar__context">
            <button className="mobile-menu" type="button" onClick={() => setMobileOpen(true)} aria-label={t("Открыть меню")} aria-expanded={mobileOpen} aria-controls="admin-navigation">
              <Icon name="menu" width={21} height={21} />
            </button>
            <span className="topbar__section">{t(operationModules[pathname.slice(1)]?.title ?? (segment === "statistics" ? statisticViews[pathname.split("/")[2]]?.title : titles[segment]) ?? "Панель управления")}</span>
          </div>

          <div className="topbar__actions">
            {showWhiteLabelFilter ? (
              <label className="white-label-filter">
                <span>{t("White Label")}</span>
                <select value={selectedWhiteLabel} onChange={(event) => changeWhiteLabelFilter(event.target.value)} aria-label={t("Фильтр по White Label")}>
                  <option value="">{t("Все White Label")}</option>
                  {whiteLabels.map((option) => <option key={option.id} value={option.id}>{option.name}{option.deactivated ? ` · ${t("отключён")}` : ""}</option>)}
                </select>
              </label>
            ) : null}
            <div className="live-indicator"><span /> {t(auth.state === "authenticated" ? "Сессия API подтверждена" : "Проверка доступа")}</div>
            <LocaleSwitch />
            {auth.state === "authenticated" ? (
              <button className="admin-logout" type="button" disabled={logoutPending} onClick={() => void signOut()} title={t("Выйти")} aria-label={t("Выйти")}>
                <Icon name="arrow-left" width={16} height={16} />
                <span>{t(logoutPending ? "Выход…" : "Выйти")}</span>
              </button>
            ) : null}
          </div>
        </header>

        <main className="main-content">
          {auth.state === "authenticated" ? <AdminSessionContext.Provider value={auth.session}>{children}</AdminSessionContext.Provider> : (
            <section className="auth-gate">
              <span className={`auth-gate__icon auth-gate__icon--${auth.state}`}>
                <Icon name={auth.state === "checking" ? "refresh" : auth.state === "unavailable" ? "activity" : "lock"} width={25} height={25} />
              </span>
              <div>
                <span className="eyebrow">{t("Контроль доступа")}</span>
                <h1>{t(auth.state === "checking" ? "Проверяем сессию…" : auth.state === "unauthorized" ? "Войдите в панель" : auth.state === "forbidden" ? "Недостаточно прав" : "API авторизации недоступен")}</h1>
                <p>{t(auth.state === "checking" ? "Запрашиваем текущего пользователя через защищённую cookie." : auth.message)}</p>
              </div>
              {auth.state === "unauthorized" ? <Link href="/login" className="button button--primary"><Icon name="arrow-right" width={16} height={16} /> {t("Перейти ко входу")}</Link> : null}
              {auth.state === "forbidden" ? <Link href="/login" className="button button--secondary">{t("Войти другим аккаунтом")}</Link> : null}
              {auth.state === "unavailable" ? <button className="button button--secondary" type="button" onClick={() => { setAuth({ state: "checking" }); setAuthAttempt((current) => current + 1); }}><Icon name="refresh" width={16} height={16} /> {t("Повторить")}</button> : null}
            </section>
          )}
        </main>
      </div>
    </div>
  );
}
