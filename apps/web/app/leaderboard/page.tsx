import type { Metadata } from "next";
import Link from "next/link";
import { CalendarDays, Crown, Flame, Medal, Trophy } from "lucide-react";
import { LocalDateTime } from "@/components/local-date-time";
import { UserAvatar } from "@/components/user-avatar";
import { formatSignedPoints } from "@/lib/format";
import { predictionMarketApi } from "@/lib/api";
import type { LeaderboardPeriod } from "@/lib/types";

export const metadata: Metadata = { title: "Рейтинг трейдеров" };
export const dynamic = "force-dynamic";

interface LeaderboardPageProps {
  searchParams: Promise<{ period?: string }>;
}

const periods: Array<{ value: LeaderboardPeriod; label: string }> = [
  { value: "week", label: "Неделя" },
  { value: "month", label: "Месяц" },
  { value: "all", label: "Всё время" },
];

export default async function LeaderboardPage({ searchParams }: LeaderboardPageProps) {
  const requestedPeriod = (await searchParams).period;
  const period: LeaderboardPeriod = requestedPeriod === "week" || requestedPeriod === "all" ? requestedPeriod : "month";
  const { season, entries } = await predictionMarketApi.getLeaderboard(period);
  const podium = entries.length >= 3 ? [entries[1], entries[0], entries[2]] : [];
  const seasonProgress = season.status === "finished" ? 100 : 0;

  return (
    <div className="shell leaderboard-page">
      <header className="leaderboard-header">
        <div>
          <span className="section-kicker"><Trophy size={15} /> Соревнование прогнозистов</span>
          <h1>Таблица лидеров</h1>
          <p>Рейтинг строится по прибыли на завершённых рынках. Один сезон — один шанс доказать точность.</p>
        </div>
        <nav className="leaderboard-periods" aria-label="Период рейтинга">
          {periods.map((item) => <Link key={item.value} href={`/leaderboard?period=${item.value}`} className={period === item.value ? "active" : undefined}>{item.label}</Link>)}
        </nav>
      </header>

      <section className="season-strip" aria-label="Информация о сезоне">
        <div><CalendarDays size={18} /><span>Сезон · {season.label}<strong><LocalDateTime value={season.startsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> — {season.endsAt ? <LocalDateTime value={season.endsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> : "без даты окончания"}</strong></span></div>
        <div><Medal size={18} /><span>Награда<strong>{season.prizeLabel}</strong></span></div>
        <div className="season-progress-wrap"><span>Окончание<strong>{season.endsAt ? <LocalDateTime value={season.endsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /> : "без срока"}</strong></span><div className="season-progress"><i style={{ width: `${seasonProgress}%` }} /></div></div>
      </section>

      {podium.length > 0 ? <section className="podium" aria-label="Три лидера сезона">
        {podium.map((entry, index) => {
          const place = index === 0 ? 2 : index === 1 ? 1 : 3;
          return (
            <article key={entry.handle} className={`podium-card place-${place}`}>
              <span className="podium-place">{place === 1 ? <Crown size={19} /> : place}</span>
              <UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="xl" accent={place === 2 ? "blue" : place === 3 ? "orange" : "lime"} />
              <Link href={`/u/${entry.handle}`}><h2>{entry.displayName}</h2><span>@{entry.handle}</span></Link>
              <strong>{formatSignedPoints(entry.score)}</strong>
              <div><span>Точность {entry.accuracy}%</span><span><Flame size={13} /> {entry.streak} подряд</span></div>
            </article>
          );
        })}
      </section> : <section className="empty-state leaderboard-empty"><strong>Рейтинг формируется</strong><p>Первые места появятся после расчёта завершённых рынков.</p></section>}

      <section className="leaderboard-table-section">
        <div className="table-section-heading"><div><span className="section-kicker">Полный рейтинг</span><h2>Топ прогнозистов</h2></div><span>Актуально на момент загрузки</span></div>
        {entries.length > 0 ? <div className="data-table-wrap">
          <table className="data-table leaderboard-table">
            <thead><tr><th>Место</th><th>Участник</th><th>Счёт</th><th>Рынков</th><th>Точность</th><th>Серия</th></tr></thead>
            <tbody>
              {entries.map((entry) => (
                <tr key={entry.handle} className={entry.isCurrentUser ? "current-user-row" : undefined}>
                  <td><strong className="table-rank">{entry.rank.toString().padStart(2, "0")}</strong></td>
                  <td><div className="leader-user"><UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="sm" /><Link href={`/u/${entry.handle}`}><strong>{entry.displayName}</strong><span>@{entry.handle}</span></Link>{entry.isCurrentUser && <em>вы</em>}</div></td>
                  <td data-label="Счёт"><strong className="positive">{formatSignedPoints(entry.score)}</strong></td>
                  <td data-label="Рынков">{entry.settledMarkets ?? Math.max(1, Math.round(entry.volume / 10_000))}</td>
                  <td data-label="Точность"><span className="accuracy-cell"><i style={{ width: `${entry.accuracy}%` }} />{entry.accuracy}%</span></td>
                  <td data-label="Серия"><span className="streak-cell"><Flame size={15} />{entry.streak}</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div> : <div className="leaderboard-table-empty">Пока нет рассчитанных результатов.</div>}
      </section>

      <aside className="leaderboard-explainer">
        <span>Как считается рейтинг?</span>
        <p>Мы суммируем покупки, продажи и выплаты только по завершённым рынкам сезона. Пополнения и открытые позиции не влияют на результат.</p>
        <Link href="/register">Войти в сезон</Link>
      </aside>
    </div>
  );
}
