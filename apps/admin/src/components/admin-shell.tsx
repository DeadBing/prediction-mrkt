"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState, type ReactNode } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { AuthRequestError, getCurrentAdmin, logoutAdmin, type AdminSession } from "@/lib/auth-api";
import { BrandMark, BrandWord } from "./brand-logo";
import { Icon, type IconName } from "./icon";
import { LocaleSwitch } from "./locale-switch";
import { operationModules, statisticViews } from "@/lib/client-operations";

const navigation: Array<{ label?: string; items: Array<{ href: string; label: string; icon: IconName }> }> = [
  {
    "items": [
      {
        "href": "/",
        "label": "Панель управления",
        "icon": "home"
      }
    ]
  },
  {
    "label": "Пользователи",
    "items": [
      {
        "href": "/users",
        "label": "Пользователи",
        "icon": "users"
      },
      {
        "href": "/users/documents",
        "label": "Документы",
        "icon": "document"
      },
      {
        "href": "/users/support/active",
        "label": "Активные чаты",
        "icon": "help"
      },
      {
        "href": "/users/support/history",
        "label": "История чатов",
        "icon": "archive"
      },
      {
        "href": "/users/online",
        "label": "Пользователи онлайн",
        "icon": "activity"
      },
      {
        "href": "/users/sessions",
        "label": "Сессии пользователей",
        "icon": "clock"
      },
      {
        "href": "/users/logins",
        "label": "История входов",
        "icon": "lock"
      },
      {
        "href": "/users/crosses",
        "label": "Пересечения аккаунтов",
        "icon": "layers"
      }
    ]
  },
  {
    "label": "Платежи",
    "items": [
      {
        "href": "/payments/deposits",
        "label": "Депозиты",
        "icon": "arrow-down"
      },
      {
        "href": "/payments/withdrawals",
        "label": "Выводы",
        "icon": "arrow-up"
      }
    ]
  },
  {
    "label": "Риски",
    "items": [
      {
        "href": "/risk",
        "label": "Мониторинг рисков",
        "icon": "shield"
      }
    ]
  },
  {
    "label": "Статистика",
    "items": [
      {
        "href": "/statistics/general",
        "label": "Общая статистика",
        "icon": "activity"
      },
      {
        "href": "/statistics/pnl",
        "label": "Прибыль и убытки",
        "icon": "activity"
      },
      {
        "href": "/statistics/payments",
        "label": "Депозиты и выводы",
        "icon": "activity"
      },
      {
        "href": "/statistics/users",
        "label": "Статистика пользователей",
        "icon": "activity"
      }
    ]
  },
  {
    "label": "Операции",
    "items": [
      {
        "href": "/natural",
        "label": "Природа",
        "icon": "zap"
      },
      {
        "href": "/jobs",
        "label": "Фоновые задачи",
        "icon": "terminal"
      },
      {
        "href": "/audit",
        "label": "Системный журнал",
        "icon": "shield"
      }
    ]
  },
  {
    "label": "Управление рынком",
    "items": [
      {
        "href": "/market-making",
        "label": "Market Making",
        "icon": "activity"
      },
      {
        "href": "/trading-fees",
        "label": "Trading Fees",
        "icon": "wallet"
      },
      {
        "href": "/events",
        "label": "События и рынки",
        "icon": "layers"
      },
      {
        "href": "/resolution",
        "label": "Решения",
        "icon": "flag"
      },
      {
        "href": "/disputes",
        "label": "Споры",
        "icon": "shield"
      },
      {
        "href": "/white-labels",
        "label": "White label",
        "icon": "layers"
      }
    ]
  }
];

const titles: Record<string, string> = {
  "market-making": "Market Making",
  events: "События и рынки",
  markets: "Мониторинг рынка",
  resolution: "Центр решений",
  disputes: "Споры по решениям",
  users: "Пользователи",
  "white-labels": "White label",
  natural: "Природа",
  jobs: "Фоновые задачи",
  audit: "Системный журнал",
};

const mockSession: AdminSession = {
  id: "mock-admin",
  email: "mock@puls.local",
  displayName: "Mock Admin",
  role: "Admin",
  walletId: "mock-wallet",
  availableAtoms: 0,
  reservedAtoms: 0,
};

export function AdminShell({ children, mockMode }: { children: ReactNode; mockMode: boolean }) {
  const pathname = usePathname();
  const router = useRouter();
  const { t } = useAdminI18n();
  const [mobileOpen, setMobileOpen] = useState(false);
  const [logoutPending, setLogoutPending] = useState(false);
  const [authAttempt, setAuthAttempt] = useState(0);
  const [auth, setAuth] = useState<
    | { state: "checking" }
    | { state: "authenticated"; session: AdminSession }
    | { state: "unauthorized" | "forbidden" | "unavailable"; message: string }
  >(mockMode ? { state: "authenticated", session: mockSession } : { state: "checking" });
  const isLoginPage = pathname === "/login" || pathname === "/admin/login" || pathname.endsWith("/login");
  const segment = pathname.split("/").filter(Boolean)[0];
  const navigationPath = pathname.startsWith("/markets/") ? "/events" : pathname;
  const activeHref = navigation.flatMap((group) => group.items)
    .filter((item) => navigationPath === item.href || navigationPath.startsWith(item.href + "/"))
    .sort((left, right) => right.href.length - left.href.length)[0]?.href;
  const openGroup = navigation.find((group) => group.label && group.items.some((item) => item.href === activeHref))
    ?? navigation.find((group) => group.label);

  const signOut = async () => {
    if (logoutPending) return;
    setLogoutPending(true);
    try {
      if (!mockMode) await logoutAdmin();
      router.replace("/login");
      router.refresh();
    } catch {
      setAuth({ state: "unavailable", message: "Не удалось выйти из панели" });
      setLogoutPending(false);
    }
  };

  useEffect(() => {
    if (isLoginPage || mockMode) return;
    let cancelled = false;
    void getCurrentAdmin()
      .then((session) => { if (!cancelled) setAuth({ state: "authenticated", session }); })
      .catch((error: unknown) => {
        if (cancelled) return;
        if (error instanceof AuthRequestError && error.status === 401) {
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
    if (mockMode || isLoginPage) return;
    const handleAuthError = (event: Event) => {
      const status = (event as CustomEvent<{ status?: number }>).detail?.status;
      setAuth(status === 403
        ? { state: "forbidden", message: "Аккаунт не имеет доступа к административным операциям" }
        : { state: "unauthorized", message: "Сессия истекла. Войдите снова." });
    };
    window.addEventListener("puls:admin-auth-error", handleAuthError);
    return () => window.removeEventListener("puls:admin-auth-error", handleAuthError);
  }, [isLoginPage, mockMode]);

  if (isLoginPage) return <>{children}</>;

  const session = auth.state === "authenticated" ? auth.session : null;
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
          {navigation.map((group, index) => {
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
            <span>{session ? t("Роль · {role}", { role: session.role }) : t("Проверка сессии")}</span>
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
          {auth.state === "authenticated" ? children : (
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
