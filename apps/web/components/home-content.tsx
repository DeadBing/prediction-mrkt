import { SiteLink as Link } from "@/components/site-link";
import { Activity, ArrowRight } from "lucide-react";
import { NextBettingClose } from "@/components/countdown";
import { HomeDiscovery } from "@/components/home-discovery";
import { OnboardingHint } from "@/components/onboarding-hint";
import { OpenMarketsCount } from "@/components/market-trading-status";
import { UserAvatar } from "@/components/user-avatar";
import { formatCompactPoints, formatSignedPoints } from "@/lib/format";
import { localeTag, pick, type Locale } from "@/lib/locale";
import { formatPriceChange, priceChangeDirection, priceChangePeriodLabel } from "@/lib/price-change";
import type { HomePresentationHints } from "@/lib/server-home-hints";
import type { HomeSnapshot } from "@/lib/types";

/**
 * The whole body of the home page. It lives here, and not in `app/(platform)/page.tsx`, because a white-label brand page must
 * render the platform's home page rather than an imitation of it: the hero, the pulse strip, the onboarding hint, the
 * discovery filters and search, every card and every button. One component means the brand copy cannot drift from the
 * original — a block added here appears on both, and there is no second version to forget.
 *
 * <c>brandName</c> is the only thing that differs. It replaces the platform name in the copy that names the site,
 * so a brand page reads as its own product instead of advertising Premarex to that brand's visitors.
 *
 * <c>hints</c> come from first-party cookies read on the server: whether the visitor closed the onboarding hint, and
 * whether a session cookie is present (only to decide whether to offer "Create account"; the header still verifies the
 * session). Reading them on the server keeps the first paint stable — nothing pops in or out after hydration.
 */
export function HomeContent({
  data,
  locale,
  brandName,
  hints,
  liveMode,
}: {
  data: HomeSnapshot;
  locale: Locale;
  brandName: string;
  hints: HomePresentationHints;
  liveMode: boolean;
}) {
  return (
    <>
      <header className="shell home-hero">
        <div className="home-hero-copy">
          <h1>{pick(locale, `${brandName} — рынки прогнозов`, `${brandName} — prediction markets`)}</h1>
          <p>{pick(locale, "Криптовалюты, Forex, экономика и природа. Проверяйте свои прогнозы на виртуальный VUSD.",
            "Cryptocurrency, Forex, economy and nature. Test your predictions using virtual VUSD.")}</p>
          <div className="home-hero-actions">
            {hints.sessionCookiePresent ? null : (
              <Link className="button button-primary" href="/register">{pick(locale, "Создать аккаунт", "Create account")} <ArrowRight size={16} aria-hidden="true" /></Link>
            )}
            <Link className="button button-ghost" href="/how-it-works">{pick(locale, "Как это работает", "How it works")}</Link>
          </div>
        </div>
        <dl className="home-hero-stats" aria-label={pick(locale, `Сегодня в ${brandName}`, `Today on ${brandName}`)}>
          <div>
            <dt>{pick(locale, "Открытых рынков", "Open markets")}</dt>
            <dd><OpenMarketsCount markets={data.markets} /></dd>
          </div>
          <div>
            <dt>{pick(locale, "Ближайшее закрытие ставок", "Next betting close")}</dt>
            <dd><NextBettingClose markets={data.markets} /></dd>
          </div>
          <div>
            <dt>{pick(locale, "Объём за 24 часа", "24-hour volume")}</dt>
            <dd>{data.platformStats.volume24h === null ? pick(locale, "Нет данных", "No data") : formatCompactPoints(data.platformStats.volume24h, locale)}</dd>
          </div>
        </dl>
      </header>

      <section className="market-pulse" aria-label={pick(locale, `Текущие оценки ${brandName}`, `Current ${brandName} estimates`)}>
        <div className="shell pulse-inner">
          <span className="pulse-title"><Activity size={16} aria-hidden="true" /> {pick(locale, `Сейчас в ${brandName}`, `Now on ${brandName}`)}</span>
          <div className="pulse-items">
            {data.pulse.map((item) => {
              const direction = item.change !== null ? priceChangeDirection(item.change) : null;
              return (
                <Link href={`/markets/id/${item.id}`} key={item.id}>
                  <span>{item.label}</span>
                  <strong>{item.value.toLocaleString(localeTag(locale))}%</strong>
                  {item.change !== null && item.changePeriod ? (
                    <em className={direction === "flat" ? undefined : direction ?? undefined}>
                      {formatPriceChange(item.change, locale)} <small>{priceChangePeriodLabel(item.changePeriod, locale)}</small>
                    </em>
                  ) : null}
                </Link>
              );
            })}
          </div>
        </div>
      </section>

      {hints.onboardingHintDismissed ? null : <OnboardingHint />}

      <div className="shell home-layout">
        <HomeDiscovery categories={data.categories} markets={data.markets} events={data.events} liveMode={liveMode}>
          <aside className="home-sidebar" aria-label={pick(locale, "Сводка сообщества", "Community summary")}>
            <section className="sidebar-panel compact-leaderboard">
              <div className="sidebar-panel-heading">
                <div><span className="section-kicker">{pick(locale, "Демо-сезон", "Demo season")}</span><h2>{data.leaderboard.length ? pick(locale, "Лидеры недели", "Weekly leaders") : pick(locale, "Рейтинг формируется", "Leaderboard forming")}</h2></div>
                <Link href="/leaderboard">{pick(locale, "Все", "All")}</Link>
              </div>
              <ol>
                {data.leaderboard.map((entry) => (
                  <li key={entry.handle}>
                    <span className="rank-number">{entry.rank.toLocaleString(localeTag(locale))}</span>
                    <UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="sm" accent={entry.rank === 2 ? "blue" : entry.rank === 3 ? "orange" : "lime"} />
                    <Link href={`/u/${entry.handle}`}><strong>{entry.displayName}</strong><span>@{entry.handle}</span></Link>
                    <em>{formatSignedPoints(entry.score, locale)}</em>
                  </li>
                ))}
              </ol>
              {!data.leaderboard.length && <p className="compact-empty-copy">{pick(locale, "Первые участники появятся после расчёта рынков.", "The first participants will appear after markets settle.")}</p>}
            </section>

            <section className="sidebar-panel principle-panel">
              <h2>{pick(locale, "Цена — это мнение, которое можно проверить.", "A price is an opinion you can test.")}</h2>
              <p>{pick(locale, "Контракт по 0,64 VUSD означает рыночную оценку около 64%. Это мнение участников, а не гарантия результата.", "A contract at 0.64 VUSD implies a market estimate of about 64%. It is participants’ opinion, not a guaranteed outcome.")}</p>
              <Link href="/register">{pick(locale, "Как начать", "How to start")} <ArrowRight size={16} aria-hidden="true" /></Link>
            </section>
          </aside>
        </HomeDiscovery>
      </div>
    </>
  );
}
