import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { ArrowUpRight, CalendarDays, CheckCircle2, Layers3, Share2, TrendingUp } from "lucide-react";
import { LocalDateTime } from "@/components/local-date-time";
import { MiniLine } from "@/components/mini-line";
import { UserAvatar } from "@/components/user-avatar";
import { formatSignedPoints } from "@/lib/format";
import { predictionMarketApi } from "@/lib/api";

interface ProfilePageProps { params: Promise<{ handle: string }> }

export const dynamic = "force-dynamic";

export async function generateMetadata({ params }: ProfilePageProps): Promise<Metadata> {
  const { handle } = await params;
  const profile = await predictionMarketApi.getPublicProfile(handle);
  return { title: profile ? `${profile.displayName} (@${profile.handle})` : "Профиль не найден" };
}

export default async function PublicProfilePage({ params }: ProfilePageProps) {
  const { handle } = await params;
  const profile = await predictionMarketApi.getPublicProfile(handle);
  if (!profile) notFound();

  return (
    <div className="shell public-profile-page">
      <header className="profile-hero">
        <div className="profile-identity">
          <UserAvatar initials={profile.initials} imageUrl={profile.avatarUrl} size="xl" />
          <div><span className="profile-handle">@{profile.handle}<CheckCircle2 size={15} /></span><h1>{profile.displayName}</h1><p>{profile.bio}</p></div>
        </div>
        <button className="button button-ghost" type="button"><Share2 size={17} /> Поделиться</button>
      </header>

      <div className="profile-context-row">
        <span><CalendarDays size={15} /> В Qanta с <LocalDateTime value={profile.joinedAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span>
        <span><Layers3 size={15} /> Завершено рынков: {profile.marketsTraded}</span>
      </div>

      <section className="profile-stats" aria-label="Публичная статистика">
        <article className="profile-rank-card"><span>Место в сезоне</span><strong>{profile.rank > 0 ? `#${profile.rank}` : "—"}</strong><Link href="/leaderboard">Весь рейтинг <ArrowUpRight size={15} /></Link></article>
        <article><span>Счёт</span><strong className="positive">{formatSignedPoints(profile.score)}</strong><em>по формуле сезона</em></article>
        <article><span>Реализованный результат</span><strong className={profile.settledPnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(profile.settledPnl)}</strong><em>только рассчитанные рынки</em></article>
        <article><span>Точность</span><strong>{profile.accuracy.toFixed(1).replace(".", ",")}%</strong><em>{profile.marketsTraded} завершённых рынков</em></article>
      </section>

      <div className="profile-grid">
        <section className="profile-chart-panel">
          <div className="profile-panel-heading"><div><span className="section-kicker">Динамика</span><h2>Счёт профиля</h2></div><span className="positive"><TrendingUp size={15} /> {formatSignedPoints(profile.score)}</span></div>
          {profile.equityCurve.length > 1 ? (
            <>
              <MiniLine points={profile.equityCurve.map((point) => point.value)} label={`Динамика результата пользователя ${profile.displayName}`} className="profile-equity-line" />
              <div className="profile-chart-axis"><span><LocalDateTime value={profile.joinedAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span><span>Сейчас</span></div>
            </>
          ) : <div className="profile-history-unavailable">Временной ряд счёта пока не предоставляется API. Текущий результат показан выше.</div>}
        </section>

        <section className="recent-calls-panel">
          <div className="profile-panel-heading"><div><span className="section-kicker">История</span><h2>Последние прогнозы</h2></div></div>
          <div className="recent-calls">
            {profile.recentCalls.map((call) => (
              <article key={call.id}>
                <span className={`call-result ${call.result}`}>{call.result === "won" ? "Верно" : "Мимо"}</span>
                <div><strong>{call.title}</strong><span>Исход: {call.outcome} · <LocalDateTime value={call.resolvedAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span></div>
                <em className={call.pnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(call.pnl)}</em>
              </article>
            ))}
            {!profile.recentCalls.length && <div className="recent-calls-empty">Завершённых рынков пока нет.</div>}
          </div>
        </section>
      </div>

      <aside className="privacy-note">Публичная статистика не показывает баланс, открытые заявки и текущие позиции пользователя.</aside>
    </div>
  );
}
