"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { LogOut, Menu, Search, WalletCards, X } from "lucide-react";
import { useEffect, useState } from "react";
import { getCurrentUser, logout, type AuthenticatedUser } from "@/lib/browser-api";
import { formatPoints } from "@/lib/format";
import { UserAvatar } from "./user-avatar";

const navigation = [
  { href: "/", label: "Рынки" },
  { href: "/portfolio", label: "Портфель" },
  { href: "/leaderboard", label: "Рейтинг" },
];

type SessionState =
  | { status: "loading"; user: null }
  | { status: "anonymous"; user: null }
  | { status: "authenticated"; user: AuthenticatedUser };

function initialsFor(displayName: string): string {
  return displayName.trim().split(/\s+/).slice(0, 2).map((part) => part[0] ?? "").join("").toLocaleUpperCase("ru") || "?";
}

export function SiteHeader() {
  const pathname = usePathname();
  const router = useRouter();
  const [menuOpen, setMenuOpen] = useState(false);
  const [session, setSession] = useState<SessionState>({ status: "loading", user: null });
  const [logoutPending, setLogoutPending] = useState(false);

  useEffect(() => {
    let cancelled = false;
    const refreshSession = () => {
      void getCurrentUser()
        .then((user) => {
          if (!cancelled) setSession({ status: "authenticated", user });
        })
        .catch(() => {
          // A missing mock API and an anonymous live session both render the honest signed-out state.
          if (!cancelled) setSession({ status: "anonymous", user: null });
        });
    };

    refreshSession();
    window.addEventListener("puls:session-changed", refreshSession);
    return () => {
      cancelled = true;
      window.removeEventListener("puls:session-changed", refreshSession);
    };
  }, [pathname]);

  async function signOut() {
    if (logoutPending) return;
    setLogoutPending(true);
    try {
      await logout();
      setSession({ status: "anonymous", user: null });
      setMenuOpen(false);
      window.dispatchEvent(new Event("puls:session-changed"));
      router.replace("/");
      router.refresh();
    } catch {
      // Keep the authenticated state when the server could not complete logout.
    } finally {
      setLogoutPending(false);
    }
  }

  const user = session.user;
  const profileHref = user ? `/u/${encodeURIComponent(user.handle)}` : "/login";

  return (
    <header className="site-header">
      <div className="shell header-inner">
        <Link href="/" className="brand" aria-label="Пульс — на главную">
          <span className="brand-mark"><span /></span>
          <span className="brand-word">ПУЛЬС</span>
          <span className="beta-tag">beta</span>
        </Link>

        <nav className="desktop-nav" aria-label="Основная навигация">
          {navigation.map((item) => {
            const active = item.href === "/" ? pathname === "/" : pathname.startsWith(item.href);
            return <Link key={item.href} href={item.href} className={active ? "active" : undefined}>{item.label}</Link>;
          })}
        </nav>

        <div className="header-actions">
          <button className="icon-button header-search" type="button" aria-label="Открыть поиск">
            <Search size={19} strokeWidth={1.8} />
          </button>
          {session.status === "loading" ? <span className="header-session-loading" aria-label="Проверяем сессию" /> : null}
          {user ? (
            <>
              <Link className="balance-pill" href="/portfolio" aria-label={`Доступный баланс: ${formatPoints(user.availableAtoms / 100)}`}>
                <WalletCards size={17} />
                <span>{formatPoints(user.availableAtoms / 100)}</span>
              </Link>
              <Link className="profile-link" href={profileHref} aria-label={`Профиль ${user.displayName}`}>
                <UserAvatar initials={initialsFor(user.displayName)} imageUrl={user.avatarUrl} size="sm" />
              </Link>
              <button className="icon-button header-logout" type="button" aria-label="Выйти из аккаунта" disabled={logoutPending} onClick={() => void signOut()}>
                <LogOut size={17} />
              </button>
            </>
          ) : session.status === "anonymous" ? (
            <div className="header-auth-links">
              <Link href="/login">Войти</Link>
              <Link className="header-register-link" href="/register">Регистрация</Link>
            </div>
          ) : null}
          <button
            className="icon-button mobile-menu-button"
            type="button"
            aria-label={menuOpen ? "Закрыть меню" : "Открыть меню"}
            aria-expanded={menuOpen}
            onClick={() => setMenuOpen((value) => !value)}
          >
            {menuOpen ? <X size={21} /> : <Menu size={21} />}
          </button>
        </div>
      </div>

      {menuOpen && (
        <nav className="mobile-nav shell" aria-label="Мобильная навигация">
          {navigation.map((item) => <Link key={item.href} href={item.href} onClick={() => setMenuOpen(false)}>{item.label}</Link>)}
          {user ? (
            <>
              <Link href={profileHref} onClick={() => setMenuOpen(false)}>Профиль @{user.handle}</Link>
              <button type="button" disabled={logoutPending} onClick={() => void signOut()}>Выйти</button>
            </>
          ) : (
            <>
              <Link href="/login" onClick={() => setMenuOpen(false)}>Войти</Link>
              <Link href="/register" onClick={() => setMenuOpen(false)}>Регистрация</Link>
            </>
          )}
        </nav>
      )}
    </header>
  );
}
