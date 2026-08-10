"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useEffect, useState, type ReactNode } from "react";
import { AuthRequestError, getCurrentAdmin, type AdminSession } from "@/lib/auth-api";
import { Icon, type IconName } from "./icon";

const navigation: Array<{ label?: string; items: Array<{ href: string; label: string; icon: IconName }> }> = [
  {
    items: [{ href: "/", label: "Обзор", icon: "home" }],
  },
  {
    label: "Управление рынком",
    items: [
      { href: "/events", label: "События и рынки", icon: "layers" },
      { href: "/resolution", label: "Решения", icon: "flag" },
      { href: "/users", label: "Пользователи", icon: "users" },
    ],
  },
  {
    label: "Операции",
    items: [
      { href: "/jobs", label: "Фоновые задачи", icon: "terminal" },
      { href: "/audit", label: "Системный журнал", icon: "shield" },
    ],
  },
];

const titles: Record<string, string> = {
  events: "События и рынки",
  markets: "Мониторинг рынка",
  resolution: "Центр решений",
  users: "Пользователи",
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
  const [mobileOpen, setMobileOpen] = useState(false);
  const [authAttempt, setAuthAttempt] = useState(0);
  const [auth, setAuth] = useState<
    | { state: "checking" }
    | { state: "authenticated"; session: AdminSession }
    | { state: "unauthorized" | "forbidden" | "unavailable"; message: string }
  >(mockMode ? { state: "authenticated", session: mockSession } : { state: "checking" });
  const isLoginPage = pathname === "/login" || pathname === "/admin/login" || pathname.endsWith("/login");
  const segment = pathname.split("/").filter(Boolean)[0];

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
    .toUpperCase() || "АД";

  return (
    <div className="admin-shell">
      <aside className={`sidebar ${mobileOpen ? "sidebar--open" : ""}`}>
        <div className="sidebar__brand">
          <Link href="/" className="brand" onClick={() => setMobileOpen(false)}>
            <span className="brand__mark" aria-hidden="true">
              <i />
              <i />
              <i />
            </span>
            <span>
              <strong>ПУЛЬС</strong>
              <small>market operations</small>
            </span>
          </Link>
          <button className="sidebar__close" type="button" onClick={() => setMobileOpen(false)} aria-label="Закрыть меню">
            <Icon name="x" width={20} height={20} />
          </button>
        </div>

        <div className="environment-chip">
          <span className="environment-chip__pulse" />
          <span>
            <small>Окружение</small>
            <strong>{mockMode ? "MVP · Mock data" : "MVP · API live"}</strong>
          </span>
          <Icon name="chevron-down" width={15} height={15} />
        </div>

        <nav className="sidebar__nav" aria-label="Основная навигация">
          {navigation.map((group, index) => (
            <div className="nav-group" key={group.label ?? index}>
              {group.label ? <div className="nav-group__label">{group.label}</div> : null}
              {group.items.map((item) => {
                const active = item.href === "/" ? pathname === "/" : pathname.startsWith(item.href);
                return (
                  <Link href={item.href} className={`nav-item ${active ? "nav-item--active" : ""}`} key={item.href} onClick={() => setMobileOpen(false)}>
                    <Icon name={item.icon} width={19} height={19} />
                    <span>{item.label}</span>
                  </Link>
                );
              })}
            </div>
          ))}
        </nav>

        <div className="sidebar__integrity">
          <div className="integrity-orbit"><span /></div>
          <div>
            <small>Контур доступа</small>
            <strong>Cookie + CSRF</strong>
            <span>{session ? `Роль · ${session.role}` : "Проверка сессии"}</span>
          </div>
        </div>

        <div className="sidebar__profile">
          <span className="avatar avatar--admin">{initials}</span>
          <span>
            <strong>{session?.displayName ?? "Нет активной сессии"}</strong>
            <small>{session?.email ?? "Требуется вход"}</small>
          </span>
        </div>
      </aside>

      {mobileOpen ? <button className="sidebar-backdrop" type="button" aria-label="Закрыть меню" onClick={() => setMobileOpen(false)} /> : null}

      <div className="workspace">
        <header className="topbar">
          <div className="topbar__context">
            <button className="mobile-menu" type="button" onClick={() => setMobileOpen(true)} aria-label="Открыть меню">
              <Icon name="menu" width={21} height={21} />
            </button>
            <span className="topbar__section">{segment ? titles[segment] ?? "Администрирование" : "Операционный обзор"}</span>
          </div>

          <div className="topbar__actions">
            <div className="live-indicator"><span /> {auth.state === "authenticated" ? "Сессия API подтверждена" : "Проверка доступа"}</div>
          </div>
        </header>

        <main className="main-content">
          {auth.state === "authenticated" ? children : (
            <section className="auth-gate">
              <span className={`auth-gate__icon auth-gate__icon--${auth.state}`}>
                <Icon name={auth.state === "checking" ? "refresh" : auth.state === "unavailable" ? "activity" : "lock"} width={25} height={25} />
              </span>
              <div>
                <span className="eyebrow">Контроль доступа</span>
                <h1>{auth.state === "checking" ? "Проверяем сессию…" : auth.state === "unauthorized" ? "Войдите в панель" : auth.state === "forbidden" ? "Недостаточно прав" : "API авторизации недоступен"}</h1>
                <p>{auth.state === "checking" ? "Запрашиваем текущего пользователя через защищённую cookie." : auth.message}</p>
              </div>
              {auth.state === "unauthorized" ? <Link href="/login" className="button button--primary"><Icon name="arrow-right" width={16} height={16} /> Перейти ко входу</Link> : null}
              {auth.state === "forbidden" ? <Link href="/login" className="button button--secondary">Войти другим аккаунтом</Link> : null}
              {auth.state === "unavailable" ? <button className="button button--secondary" type="button" onClick={() => { setAuth({ state: "checking" }); setAuthAttempt((current) => current + 1); }}><Icon name="refresh" width={16} height={16} /> Повторить</button> : null}
            </section>
          )}
        </main>
      </div>
    </div>
  );
}
