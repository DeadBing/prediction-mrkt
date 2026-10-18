import type { Metadata } from "next";
import { SiteLink as Link } from "@/components/site-link";
import { notFound } from "next/navigation";
import { ArrowUpRight, CalendarDays, CheckCircle2, Layers3, Share2, TrendingUp } from "lucide-react";
import { LocalDateTime } from "@/components/local-date-time";
import { UserAvatar } from "@/components/user-avatar";
import { formatSignedPoints } from "@/lib/format";
import { predictionMarketApi } from "@/lib/api";
import { localeTag, pick } from "@/lib/locale";
import { plotProfileEquity, profileEquityNowMs } from "@/lib/profile-equity";
import { getServerLocale } from "@/lib/server-locale";

interface ProfilePageProps { params: Promise<{ handle: string }> }

export const dynamic = "force-dynamic";

export async function generateMetadata({ params }: ProfilePageProps): Promise<Metadata> {
  const locale = await getServerLocale();
  const { handle } = await params;
  const profile = await predictionMarketApi.getPublicProfile(handle);
  return { title: profile ? `${profile.displayName} (@${profile.handle})` : pick(locale, "Профиль не найден", "Profile not found") };
}

export default async function PublicProfilePage({ params }: ProfilePageProps) {
  const locale = await getServerLocale();
  const { handle } = await params;
  const [profile, equityCurve] = await Promise.all([
    predictionMarketApi.getPublicProfile(handle),
    predictionMarketApi.getPublicProfileEquity(handle),
  ]);
  if (!profile) notFound();
  const equityPositive = profile.score >= 0;
  const equityPlot = plotProfileEquity(equityCurve, profileEquityNowMs());

  return (
    <div className="shell public-profile-page">
      <header className="profile-hero">
        <div className="profile-identity">
          <UserAvatar initials={profile.initials} imageUrl={profile.avatarUrl} size="xl" />
          <div><span className="profile-handle">@{profile.handle}<CheckCircle2 size={15} /></span><h1>{profile.displayName}</h1><p>{profile.bio}</p></div>
        </div>
        <button className="button button-ghost" type="button"><Share2 size={17} /> {pick(locale, "Поделиться", "Share")}</button>
      </header>

      <div className="profile-context-row">
        <span><CalendarDays size={15} /> {pick(locale, "В Premarex с", "On Premarex since")} <LocalDateTime value={profile.joinedAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span>
        <span><Layers3 size={15} /> {pick(locale, "Завершено рынков", "Markets settled")}: {profile.marketsTraded.toLocaleString(localeTag(locale))}</span>
      </div>

      <section className="profile-stats" aria-label={pick(locale, "Публичная статистика", "Public statistics")}>
        <article className="profile-rank-card"><span>{pick(locale, "Место в сезоне", "Season rank")}</span><strong>{profile.rank > 0 ? `#${profile.rank.toLocaleString(localeTag(locale))}` : "—"}</strong><Link href="/leaderboard">{pick(locale, "Весь рейтинг", "Full leaderboard")} <ArrowUpRight size={15} /></Link></article>
        <article><span>{pick(locale, "Счёт", "Score")}</span><strong className="positive">{formatSignedPoints(profile.score, locale)}</strong><em>{pick(locale, "по формуле сезона", "using the season formula")}</em></article>
        <article><span>{pick(locale, "Реализованный результат", "Realized result")}</span><strong className={profile.settledPnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(profile.settledPnl, locale)}</strong><em>{pick(locale, "только рассчитанные рынки", "settled markets only")}</em></article>
        <article><span>{pick(locale, "Точность", "Accuracy")}</span><strong>{new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(profile.accuracy)}%</strong><em>{profile.marketsTraded.toLocaleString(localeTag(locale))} {pick(locale, "завершённых рынков", "settled markets")}</em></article>
      </section>

      <div className="profile-grid">
        <section className="profile-chart-panel">
          <div className="profile-panel-heading"><div><span className="section-kicker">{pick(locale, "Динамика", "Trend")}</span><h2>{pick(locale, "Счёт профиля", "Profile score")}</h2></div><span className={equityPositive ? "positive" : "negative"}><TrendingUp size={15} /> {formatSignedPoints(profile.score, locale)}</span></div>
          {equityPlot ? (
            <>
              <svg className={`mini-line ${equityPositive ? "is-positive" : "is-negative"} profile-equity-line`} viewBox="0 0 100 40" role="img" aria-label={pick(locale, `Динамика результата пользователя ${profile.displayName}`, `Score history for ${profile.displayName}`)} preserveAspectRatio="none">
                <polyline points={equityPlot.points.map((point) => `${point.x},${point.y}`).join(" ")} fill="none" vectorEffect="non-scaling-stroke" />
              </svg>
              <div className="profile-chart-axis"><span><LocalDateTime value={equityPlot.startsAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span><span>{equityPlot.endsNow ? pick(locale, "Сейчас", "Now") : <LocalDateTime value={equityPlot.endsAt} options={{ day: "numeric", month: "short", year: "numeric" }} />}</span></div>
            </>
          ) : <div className="profile-history-unavailable">{pick(locale, "Завершённых рынков пока нет. Динамика счёта появится после первого расчёта.", "No settled markets yet. The score line appears after the first settlement.")}</div>}
        </section>

        <section className="recent-calls-panel">
          <div className="profile-panel-heading"><div><span className="section-kicker">{pick(locale, "История", "History")}</span><h2>{pick(locale, "Последние прогнозы", "Recent forecasts")}</h2></div></div>
          <div className="recent-calls">
            {profile.recentCalls.map((call) => {
              const href = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(call.id)
                ? `/markets/id/${call.id}`
                : call.marketSlug
                  ? `/markets/${call.marketSlug}`
                  : null;
              return (
                <article key={call.id}>
                  <span className={`call-result ${call.result}`}>{call.result === "won" ? pick(locale, "Верно", "Correct") : pick(locale, "Мимо", "Missed")}</span>
                  <div>{href ? <Link href={href}><strong>{call.title}</strong></Link> : <strong>{call.title}</strong>}<span>{pick(locale, "Исход", "Outcome")}: {call.outcome} · <LocalDateTime value={call.resolvedAt} options={{ day: "numeric", month: "short", year: "numeric" }} /></span></div>
                  <em className={call.pnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(call.pnl, locale)}</em>
                </article>
              );
            })}
            {!profile.recentCalls.length && <div className="recent-calls-empty">{pick(locale, "Завершённых рынков пока нет.", "No settled markets yet.")}</div>}
          </div>
        </section>
      </div>

      <aside className="privacy-note">{pick(locale, "Публичная статистика не показывает баланс, открытые заявки и текущие позиции пользователя.", "Public statistics do not reveal the user’s balance, open orders, or current positions.")}</aside>
    </div>
  );
}
