"use client";

import { SiteLink as Link, useSitePath, useSitePathname } from "@/components/site-link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { LogOut, Menu, WalletCards, X } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { getCurrentUser, logout, type AuthenticatedUser } from "@/lib/browser-api";
import { usePrivateRealtime } from "@/lib/realtime";
import { formatPoints } from "@/lib/format";
import type { Theme } from "@/lib/theme";
import { brandName, notifyCredentialsChanged, sessionChangedEvent, subscribeSessionChanges } from "@/lib/brand";
import type { BrandChrome } from "@/lib/white-label-chrome";
import { BrandLogo, BrandWord } from "./brand-logo";
import { LanguageSwitch } from "./language-switch";
import { ThemeSwitch } from "./theme-switch";
import { useI18n } from "./i18n-provider";
import { UserAvatar } from "./user-avatar";

type SessionState =
  | { status: "loading"; user: null }
  | { status: "anonymous"; user: null }
  | { status: "authenticated"; user: AuthenticatedUser };

function initialsFor(displayName: string, localeTag: string): string {
  return displayName.trim().split(/\s+/).slice(0, 2).map((part) => part[0] ?? "").join("").toLocaleUpperCase(localeTag) || "?";
}

/**
 * The platform header, and the same header a white-label brand page shows. Passing a brand swaps the mark, the name
 * and the home link; every control below — navigation, language, theme, wallet, session — stays identical, because a
 * brand page is the platform with different paint, not a reduced copy of it.
 */
export function SiteHeader({ theme, liveMode, brand = null }: { theme: Theme; liveMode: boolean; brand?: BrandChrome | null }) {
  const { locale, localeTag, t } = useI18n();
  const siteName = brand?.name ?? brandName;
  const pathname = usePathname();
  // Active links compare platform-relative paths, so a brand page highlights the same item as the platform.
  const sitePathname = useSitePathname();
  const sitePath = useSitePath();
  const chosenOutcome = useSearchParams().get("outcome");
  const returnToMarket = sitePathname.startsWith("/markets/")
    ? `?returnUrl=${encodeURIComponent(pathname + (chosenOutcome ? `?outcome=${encodeURIComponent(chosenOutcome)}` : ""))}` : "";
  const router = useRouter();
  const [menuOpen, setMenuOpen] = useState(false);
  const [session, setSession] = useState<SessionState>({ status: "loading", user: null });
  const [logoutPending, setLogoutPending] = useState(false);

  const scheduleWalletRefresh = useCallback(() => window.dispatchEvent(new Event(sessionChangedEvent)), []);
  usePrivateRealtime(liveMode && session.status === "authenticated", scheduleWalletRefresh);

  useEffect(() => {
    let cancelled = false;
    let version = 0;
    const refreshSession = () => {
      const current = ++version;
      void getCurrentUser()
        .then((user) => {
          if (!cancelled && current === version) setSession({ status: "authenticated", user });
        })
        .catch(() => {
          // A missing mock API and an anonymous live session both render the honest signed-out state.
          if (!cancelled && current === version) setSession({ status: "anonymous", user: null });
        });
    };

    refreshSession();
    const unsubscribe = subscribeSessionChanges(refreshSession);
    return () => {
      cancelled = true;
      unsubscribe();
    };
  }, [pathname]);

  async function signOut() {
    if (logoutPending) return;
    setLogoutPending(true);
    try {
      await logout();
      setSession({ status: "anonymous", user: null });
      setMenuOpen(false);
      notifyCredentialsChanged();
      router.replace(sitePath("/"));
      router.refresh();
    } catch {
      // Keep the authenticated state when the server could not complete logout.
    } finally {
      setLogoutPending(false);
    }
  }

  const user = session.user;
  const profileHref = user ? `/u/${encodeURIComponent(user.handle)}` : "/login";
  const navigation = [
    { href: "/", label: t("Рынки", "Markets") },
    { href: "/portfolio", label: t("Портфель", "Portfolio") },
    { href: "/leaderboard", label: t("Рейтинг", "Leaderboard") },
  ];

  return (
    <header className="site-header">
      <div className="shell header-inner">
        <Link href={brand?.homeHref ?? "/"} className="brand" aria-label={t(`${siteName} — на главную`, `${siteName} — home`)}>
          <BrandLogo brand={brand} size={28} />
          {brand ? <span className="brand-word">{brand.name}</span> : <BrandWord />}
          {brand ? null : <span className="beta-tag">{t("пилот", "pilot")}</span>}
        </Link>

        <nav className="desktop-nav" aria-label={t("Основная навигация", "Main navigation")}>
          {navigation.map((item) => {
            const active = item.href === "/" ? sitePathname === "/" : sitePathname.startsWith(item.href);
            return <Link key={item.href} href={item.href} className={active ? "active" : undefined}>{item.label}</Link>;
          })}
        </nav>

        <div className="header-actions">
          <LanguageSwitch />
          {/* A brand ships the palette it designed, so there is nothing for a visitor to switch between. */}
          {brand ? null : <ThemeSwitch theme={theme} />}
          {session.status === "loading" ? <span className="header-session-loading" aria-label={t("Проверяем сессию", "Checking session")} /> : null}
          {user ? (
            <>
              <Link className="balance-pill" href="/portfolio" aria-label={t(
                `Доступный виртуальный баланс: ${formatPoints(user.availableAtoms / 10_000, locale)}. Денежной стоимости нет.`,
                `Available virtual balance: ${formatPoints(user.availableAtoms / 10_000, locale)}. No cash value.`,
              )}>
                <WalletCards size={17} />
                <span>{formatPoints(user.availableAtoms / 10_000, locale)}</span>
              </Link>
              <Link className="profile-link" href={profileHref} aria-label={t(`Профиль ${user.displayName}`, `${user.displayName}'s profile`)}>
                <UserAvatar initials={initialsFor(user.displayName, localeTag)} imageUrl={user.avatarUrl} size="sm" />
              </Link>
              <button className="icon-button header-logout" type="button" aria-label={t("Выйти из аккаунта", "Sign out")} disabled={logoutPending} onClick={() => void signOut()}>
                <LogOut size={17} />
              </button>
            </>
          ) : session.status === "anonymous" ? (
            <div className="header-auth-links">
              <Link href={`/login${returnToMarket}`}>{t("Войти", "Sign in")}</Link>
              <Link className="header-register-link" href={`/register${returnToMarket}`}>{t("Регистрация", "Register")}</Link>
            </div>
          ) : null}
          <button
            className="icon-button mobile-menu-button"
            type="button"
            aria-label={menuOpen ? t("Закрыть меню", "Close menu") : t("Открыть меню", "Open menu")}
            aria-expanded={menuOpen}
            onClick={() => setMenuOpen((value) => !value)}
          >
            {menuOpen ? <X size={21} /> : <Menu size={21} />}
          </button>
        </div>
      </div>

      {menuOpen && (
        <nav className="mobile-nav shell" aria-label={t("Мобильная навигация", "Mobile navigation")}>
          <div className="mobile-nav-tools">
            <LanguageSwitch mobile />
            {brand ? null : <ThemeSwitch theme={theme} mobile />}
          </div>
          {navigation.map((item) => <Link key={item.href} href={item.href} onClick={() => setMenuOpen(false)}>{item.label}</Link>)}
          {user ? (
            <>
              <Link href={profileHref} onClick={() => setMenuOpen(false)}>{t("Профиль", "Profile")} @{user.handle}</Link>
              <button type="button" disabled={logoutPending} onClick={() => void signOut()}>{t("Выйти", "Sign out")}</button>
            </>
          ) : (
            <>
              <Link href={`/login${returnToMarket}`} onClick={() => setMenuOpen(false)}>{t("Войти", "Sign in")}</Link>
              <Link href={`/register${returnToMarket}`} onClick={() => setMenuOpen(false)}>{t("Регистрация", "Register")}</Link>
            </>
          )}
        </nav>
      )}
    </header>
  );
}
