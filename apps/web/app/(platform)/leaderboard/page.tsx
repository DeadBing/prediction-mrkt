import type { Metadata } from "next";
import { SiteLink as Link } from "@/components/site-link";
import { CalendarDays, Crown, Flame, Medal, Trophy } from "lucide-react";
import { LocalDateTime } from "@/components/local-date-time";
import { UserAvatar } from "@/components/user-avatar";
import { formatSignedPoints } from "@/lib/format";
import { predictionMarketApi } from "@/lib/api";
import { localeTag, pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import type { LeaderboardPeriod } from "@/lib/types";
import { sitePageMetadata as pageMetadata } from "@/lib/server-page-metadata";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  return pageMetadata("/leaderboard", pick(locale, "Рейтинг трейдеров", "Trader leaderboard"),
    pick(locale, "Рейтинг участников Premarex по результатам завершённых рынков прогнозов на виртуальный VUSD.",
      "Premarex participant rankings based on settled prediction markets using virtual VUSD."), locale);
}
export const dynamic = "force-dynamic";

interface LeaderboardPageProps {
  searchParams: Promise<{ period?: string }>;
}

export default async function LeaderboardPage({ searchParams }: LeaderboardPageProps) {
  const locale = await getServerLocale();
  const requestedPeriod = (await searchParams).period;
  const period: LeaderboardPeriod = requestedPeriod === "week" || requestedPeriod === "all" ? requestedPeriod : "month";
  const { season, entries } = await predictionMarketApi.getLeaderboard(period);
  const podium = entries.length >= 3 ? [entries[1], entries[0], entries[2]] : [];
  const seasonProgress = season.status === "finished" ? 100 : 0;
  const periods: Array<{ value: LeaderboardPeriod; label: string }> = [
    { value: "week", label: pick(locale, "Неделя", "Week") },
    { value: "month", label: pick(locale, "Месяц", "Month") },
    { value: "all", label: pick(locale, "Всё время", "All time") },
  ];

  return (
    <div className="shell leaderboard-page">
      <header className="leaderboard-header">
        <div>
          <span className="section-kicker"><Trophy size={15} /> {pick(locale, "Соревнование прогнозистов", "Forecaster competition")}</span>
          <h1>{pick(locale, "Таблица лидеров", "Leaderboard")}</h1>
          <p>{pick(locale, "Рейтинг строится по прибыли на завершённых рынках. Один сезон — один шанс доказать точность.", "Rankings are based on profit from settled markets. Each season is a new chance to prove your accuracy.")}</p>
        </div>
        <nav className="leaderboard-periods" aria-label={pick(locale, "Период рейтинга", "Leaderboard period")}>
          {periods.map((item) => <Link key={item.value} href={`/leaderboard?period=${item.value}`} className={period === item.value ? "active" : undefined}>{item.label}</Link>)}
        </nav>
      </header>

      <section className="season-strip" aria-label={pick(locale, "Информация о сезоне", "Season information")}>
        <div><CalendarDays size={18} /><span>{pick(locale, "Сезон", "Season")} · {season.label}<strong><LocalDateTime value={season.startsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> — {season.endsAt ? <LocalDateTime value={season.endsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> : pick(locale, "без даты окончания", "no end date")}</strong></span></div>
        <div><Medal size={18} /><span>{pick(locale, "Награда", "Reward")}<strong>{season.prizeLabel}</strong></span></div>
        <div className="season-progress-wrap"><span>{pick(locale, "Окончание", "Ends")}<strong>{season.endsAt ? <LocalDateTime value={season.endsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> : pick(locale, "без срока", "no deadline")}</strong></span><div className="season-progress"><i style={{ width: `${seasonProgress}%` }} /></div></div>
      </section>

      {podium.length > 0 ? <section className="podium" aria-label={pick(locale, "Три лидера сезона", "Top three this season")}>
        {podium.map((entry, index) => {
          const place = index === 0 ? 2 : index === 1 ? 1 : 3;
          return (
            <article key={entry.handle} className={`podium-card place-${place}`}>
              <span className="podium-place">{place === 1 ? <Crown size={19} /> : place}</span>
              <UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="xl" accent={place === 2 ? "blue" : place === 3 ? "orange" : "lime"} />
              <Link href={`/u/${entry.handle}`}><h2>{entry.displayName}</h2><span>@{entry.handle}</span></Link>
              <strong>{formatSignedPoints(entry.score, locale)}</strong>
              <div><span>{pick(locale, "Точность", "Accuracy")} {new Intl.NumberFormat(localeTag(locale), { maximumFractionDigits: 1 }).format(entry.accuracy)}%</span><span><Flame size={13} /> {entry.streak.toLocaleString(localeTag(locale))} {pick(locale, "подряд", "streak")}</span></div>
            </article>
          );
        })}
      </section> : <section className="empty-state leaderboard-empty"><strong>{pick(locale, "Рейтинг формируется", "Leaderboard forming")}</strong><p>{pick(locale, "Первые места появятся после расчёта завершённых рынков.", "Rankings will appear after the first markets settle.")}</p></section>}

      <section className="leaderboard-table-section">
        <div className="table-section-heading"><div><span className="section-kicker">{pick(locale, "Полный рейтинг", "Full ranking")}</span><h2>{pick(locale, "Топ прогнозистов", "Top forecasters")}</h2></div><span>{pick(locale, "Актуально на момент загрузки", "Current at load time")}</span></div>
        {entries.length > 0 ? <div className="data-table-wrap">
          <table className="data-table leaderboard-table">
            <thead><tr><th>{pick(locale, "Место", "Rank")}</th><th>{pick(locale, "Участник", "Participant")}</th><th>{pick(locale, "Счёт", "Score")}</th><th>{pick(locale, "Рынков", "Markets")}</th><th>{pick(locale, "Точность", "Accuracy")}</th><th>{pick(locale, "Серия", "Streak")}</th></tr></thead>
            <tbody>
              {entries.map((entry) => (
                <tr key={entry.handle} className={entry.isCurrentUser ? "current-user-row" : undefined}>
                  <td><strong className="table-rank">{entry.rank.toString().padStart(2, "0")}</strong></td>
                  <td><div className="leader-user"><UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="sm" /><Link href={`/u/${entry.handle}`}><strong>{entry.displayName}</strong><span>@{entry.handle}</span></Link>{entry.isCurrentUser && <em>{pick(locale, "вы", "you")}</em>}</div></td>
                  <td data-label={pick(locale, "Счёт", "Score")}><strong className={entry.score < 0 ? "negative" : "positive"}>{formatSignedPoints(entry.score, locale)}</strong></td>
                  <td data-label={pick(locale, "Рынков", "Markets")}>{(entry.settledMarkets ?? Math.max(1, Math.round(entry.volume / 10_000))).toLocaleString(localeTag(locale))}</td>
                  <td data-label={pick(locale, "Точность", "Accuracy")}><span className="accuracy-cell"><i style={{ width: `${entry.accuracy}%` }} />{new Intl.NumberFormat(localeTag(locale), { maximumFractionDigits: 1 }).format(entry.accuracy)}%</span></td>
                  <td data-label={pick(locale, "Серия", "Streak")}><span className="streak-cell"><Flame size={15} />{entry.streak.toLocaleString(localeTag(locale))}</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div> : <div className="leaderboard-table-empty">{pick(locale, "Пока нет рассчитанных результатов.", "No settled results yet.")}</div>}
      </section>

      <aside className="leaderboard-explainer">
        <span>{pick(locale, "Как считается рейтинг?", "How is the ranking calculated?")}</span>
        <p>{pick(locale, "Мы суммируем покупки, продажи и выплаты только по завершённым рынкам сезона. Пополнения и открытые позиции не влияют на результат.", "We total purchases, sales, and payouts only from settled markets in the season. Grants and open positions do not affect the score.")}</p>
        <Link href="/register">{pick(locale, "Войти в сезон", "Join the season")}</Link>
      </aside>
    </div>
  );
}
