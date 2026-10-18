import { SiteLink as Link } from "@/components/site-link";
import { ArrowRight, Clock3, Flame } from "lucide-react";
import { HomeDiscovery } from "@/components/home-discovery";
import { OpenMarketsCount } from "@/components/market-trading-status";
import { UserAvatar } from "@/components/user-avatar";
import { formatCompactPoints, formatSignedPoints } from "@/lib/format";
import { localeTag, pick, type Locale } from "@/lib/locale";
import type { HomeSnapshot } from "@/lib/types";

/**
 * The whole body of the home page. It lives here, and not in `app/(platform)/page.tsx`, because a white-label brand page must
 * render the platform's home page rather than an imitation of it: the pulse strip, the onboarding steps, the
 * discovery filters and search, the sidebar, every card and every button. One component means the brand copy cannot
 * drift from the original — a block added here appears on both, and there is no second version to forget.
 *
 * <c>brandName</c> is the only thing that differs. It replaces the platform name in the copy that names the site,
 * so a brand page reads as its own product instead of advertising Premarex to that brand's visitors.
 */
export function HomeContent({
  data,
  locale,
  brandName,
}: {
  data: HomeSnapshot;
  locale: Locale;
  brandName: string;
}) {
  return (
    <>
      <section className="market-pulse" aria-label={pick(locale, `Текущие оценки ${brandName}`, `Current ${brandName} estimates`)}>
        <div className="shell pulse-inner">
          <span className="pulse-title"><Flame size={17} /> {pick(locale, `Сейчас в ${brandName}`, `Now on ${brandName}`)}</span>
          <div className="pulse-items">
            {data.pulse.map((item) => (
              <Link href={`/markets/id/${item.id}`} key={item.id}>
                <span>{item.label}</span>
                <strong>{item.value.toLocaleString(localeTag(locale))}%</strong>
                {item.change !== null && <em className={item.change >= 0 ? "positive" : "negative"}>{item.change > 0 ? "+" : ""}{new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(item.change)}</em>}
              </Link>
            ))}
          </div>
        </div>
      </section>

      <section className="shell onboarding-strip" aria-labelledby="onboarding-title">
        <div><span className="section-kicker">{pick(locale, "Как это работает", "How it works")}</span><h2 id="onboarding-title">{pick(locale, "Заявка — ещё не сделка", "An order is not a trade yet")}</h2></div>
        <ol>
          <li><span>01</span><div><strong>{pick(locale, "Выберите исход", "Choose an outcome")}</strong><p>{pick(locale, "«Да» выигрывает, только если итоговая цена строго выше зафиксированной цены открытия; равенство означает «Нет».", "Yes wins only when the final price is strictly above the frozen opening price; a tie means No.")}</p></div></li>
          <li><span>02</span><div><strong>{pick(locale, "Подтвердите цену", "Confirm the price")}</strong><p>{pick(locale, "Покупка идёт от лучшей заявки. Защита цены ограничивает максимальное списание.", "A purchase uses the best available order. Price protection caps the maximum debit.")}</p></div></li>
          <li><span>03</span><div><strong>{pick(locale, "Дождитесь исполнения", "Wait for execution")}</strong><p>{pick(locale, "Заявка может исполниться полностью, частично или не исполниться. Позиция появляется только после сделки.", "An order may fill fully, partially, or not at all. A position appears only after a trade.")}</p></div></li>
        </ol>
        <div className="onboarding-payout"><Clock3 size={18} /><span><strong>{pick(locale, "1 контракт → 1 VUSD при победе", "1 winning contract → 1 VUSD")}</strong><small>{pick(locale, "Торговая комиссия видна до подтверждения", "Trading fees are shown before confirmation")}</small></span></div>
      </section>

      <div className="shell home-layout">
        <HomeDiscovery categories={data.categories} markets={data.markets} events={data.events}>
          <aside className="home-sidebar" aria-label={pick(locale, "Сводка сообщества", "Community summary")}>
            <section className="sidebar-panel stats-panel">
              <span className="section-kicker">{pick(locale, `Сегодня в ${brandName}`, `Today on ${brandName}`)}</span>
              <div className="platform-stat"><span>{pick(locale, "Объём за 24 часа", "24-hour volume")}</span><strong>{data.platformStats.volume24h === null ? pick(locale, "Нет данных", "No data") : formatCompactPoints(data.platformStats.volume24h, locale)}</strong></div>
              <div className="platform-stat"><span>{pick(locale, "Открытых рынков", "Open markets")}</span><strong><OpenMarketsCount markets={data.markets} /></strong></div>
              <div className="platform-stat"><span>{pick(locale, "Сейчас онлайн", "Online now")}</span><strong className={data.platformStats.tradersOnline === null ? undefined : "online-stat"}>{data.platformStats.tradersOnline === null ? pick(locale, "Нет данных", "No data") : <><i />{data.platformStats.tradersOnline.toLocaleString(localeTag(locale))}</>}</strong></div>
            </section>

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
              <span className="principle-number">01</span>
              <h2>{pick(locale, "Цена — это мнение, которое можно проверить.", "A price is an opinion you can test.")}</h2>
              <p>{pick(locale, "Контракт по 0,64 VUSD означает рыночную оценку около 64%. Это мнение участников, а не гарантия результата.", "A contract at 0.64 VUSD implies a market estimate of about 64%. It is participants’ opinion, not a guaranteed outcome.")}</p>
              <Link href="/register">{pick(locale, "Как начать", "How to start")} <ArrowRight size={16} /></Link>
            </section>
          </aside>
        </HomeDiscovery>
      </div>
    </>
  );
}
