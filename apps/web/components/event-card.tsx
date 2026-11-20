"use client";

import { memo, type CSSProperties } from "react";
import { SiteLink as Link } from "@/components/site-link";
import { ArrowUpRight, CalendarDays, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice, formatContractPriceNumber } from "@/lib/format";
import { groupTotals } from "@/lib/discovery-grouping";
import { economicReleaseEventTitle } from "@/lib/economic-release-copy";
import { footballVariantLabel, type FootballMatchWinner } from "@/lib/football-copy";
import { discoveryMarketRowLabel, groupedEventEyebrow, marketOutcomeHref } from "@/lib/grouped-market-copy";
import { windowElapsedPercent } from "@/lib/market-trading";
import { localizedNaturalEventTitle, naturalConditionMetBadge } from "@/lib/natural-copy";
import { binaryYesNoOutcomes } from "@/lib/outcome-copy";
import { shouldShowConfirmedOutcomePresentation } from "@/lib/settled-display";
import type { DiscoveryEvent, MarketSummary } from "@/lib/types";
import { MarketCountdown, useSharedClock } from "./countdown";
import { EventMarketBets } from "./event-market-bets";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";
import { MarketChanceRow } from "./market-chance-row";
import { useMarketAcceptsOrders } from "./market-trading-status";

/** Palette tokens only, so a white-label brand recolours the bars and chips with its own scheme. */
const SEGMENT_COLORS = ["var(--lime-text)", "var(--cyan)", "var(--orange)", "var(--muted-bright)"];
const FOOTBALL_ORDER: Record<FootballMatchWinner, number> = { Home: 0, Draw: 1, Away: 2 };

function yesChance(market: MarketSummary): number {
  return binaryYesNoOutcomes(market.outcomes).yes?.probability ?? 0;
}

function initials(name: string): string {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((part) => part[0]).join("").toLocaleUpperCase();
}

function marketsLabel(count: number, locale: "ru" | "en"): string {
  if (locale === "en") return `${count} ${count === 1 ? "market" : "markets"}`;
  const tens = count % 100;
  const ones = count % 10;
  const word = tens >= 11 && tens <= 14 ? "рынков" : ones === 1 ? "рынок" : ones >= 2 && ones <= 4 ? "рынка" : "рынков";
  return `${count} ${word}`;
}

/**
 * One stacked bar for mutually exclusive options. Each market has its own order book, so the Yes prices need not sum
 * to exactly 100; the bar shows their shares, and the accessible name keeps every quoted percent as it is.
 */
function DistributionBar({ markets, labels }: { markets: MarketSummary[]; labels: string[] }) {
  const total = markets.reduce((sum, market) => sum + yesChance(market), 0);
  if (total <= 0) return null;
  return (
    <div className="distribution-bar" role="img" aria-label={markets.map((market, index) => `${labels[index]}: ${yesChance(market)}%`).join(", ")}>
      {markets.map((market, index) => (
        <i key={market.id} style={{ width: `${(yesChance(market) / total) * 100}%`, background: SEGMENT_COLORS[index % SEGMENT_COLORS.length] }} />
      ))}
    </div>
  );
}

/** A football 1/X/2 button. It buys Yes on that variant's market; No stays on the event and market pages. */
function FootballPick({ market, label, color }: { market: MarketSummary; label: string; color: string }) {
  const { locale, localeTag, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  if (!yes) return null;
  const winnerId = market.resolution?.winningOutcomeId ?? null;
  const resolved = shouldShowConfirmedOutcomePresentation(market.status, market.resolution) && winnerId !== null;
  const result = !resolved ? "" : winnerId === yes.id ? " is-winner" : " is-loser";
  const action = tradeable ? t("Купить", "Buy") : t("Открыть", "Open");
  return (
    <Link
      href={marketOutcomeHref(market.id, yes.id)}
      className={`football-pick${tradeable ? "" : " is-closed"}${result}`}
      style={{ "--pick": color } as CSSProperties}
      aria-label={`${action} «${t("Да", "Yes")}» · ${label} · ${formatContractPrice(yes.probability / 100, locale)}`}
    >
      <span>{label}</span>
      <strong>{yes.probability.toLocaleString(localeTag)}%</strong>
      <small>{t("Да", "Yes")} {formatContractPriceNumber(yes.probability / 100, locale)}</small>
    </Link>
  );
}

/** How far a monthly earthquake window has run. Day granularity: the payout still waits for the final check. */
function PeriodProgress({ start, end }: { start: string; end: string }) {
  const { locale, t } = useI18n();
  const now = useSharedClock();
  const startMs = Date.parse(start);
  const endMs = Date.parse(end);
  if (!Number.isFinite(startMs) || !Number.isFinite(endMs) || endMs <= startMs) return null;
  const totalDays = Math.max(1, Math.round((endMs - startMs) / 86_400_000));
  const day = now === null ? null : Math.min(totalDays, Math.floor((now - startMs) / 86_400_000) + 1);
  const percent = now === null ? 0 : windowElapsedPercent(startMs, endMs, now);
  return (
    <div className="period-progress">
      <div>
        <span>{t("Период наблюдения", "Observation period")}</span>
        <span>{day === null
          ? "—"
          : day < 1
            ? <>{t("начнётся ", "starts ")}<LocalDateTime value={start} options={{ day: "numeric", month: "short" }} /></>
            : locale === "ru" ? `день ${day} из ${totalDays}` : `day ${day} of ${totalDays}`}</span>
      </div>
      <div className="period-progress-track" aria-hidden="true"><i style={{ width: `${percent}%` }} /></div>
    </div>
  );
}

function ExclusiveRow({ market, label, color, leader }: { market: MarketSummary; label: string; color: string; leader: boolean }) {
  const { localeTag, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const marketHref = `/markets/id/${encodeURIComponent(market.id)}`;
  return (
    <div className={`event-outcome-row exclusive-row${leader ? " is-leader" : ""}`}>
      <Link href={marketHref} className="event-outcome-main" title={market.title}>
        <span className="event-outcome-copy">
          <b className="exclusive-dot" style={{ background: color }} aria-hidden="true" />
          <span className="event-outcome-label">{label}</span>
        </span>
      </Link>
      <Link href={marketHref} className="event-outcome-chance" aria-label={t(`Открыть рынок: ${market.title}`, `Open market: ${market.title}`)}>
        {yesChance(market).toLocaleString(localeTag)}%
      </Link>
      <EventMarketBets market={market} rowLabel={label} tradeable={tradeable} />
    </div>
  );
}

/**
 * One grid card for an event that owns several markets, in the shape that suits the question:
 * - a football fixture: both teams, kick-off, the 1/X/2 distribution and three pick buttons;
 * - other mutually exclusive options: the distribution bar, release facts and rows ordered by chance;
 * - independent questions: one row per question, with the observation period's progress for earthquakes.
 * Every variant carries the betting countdown from the shared market-phase helper.
 */
export const EventCard = memo(function EventCard({
  event,
  markets,
  featured = false,
}: {
  event: DiscoveryEvent;
  markets: MarketSummary[];
  featured?: boolean;
}) {
  const { locale, localeTag, t } = useI18n();
  const totals = groupTotals(markets);
  const mutuallyExclusive = event.grouping === "mutually_exclusive";
  const first = markets[0];
  const football = mutuallyExclusive && markets.every((market) => market.footballMatch) ? first.footballMatch ?? null : null;
  const release = first.economicRelease ?? null;
  const earthquake = first.naturalEarthquake ?? null;
  // The backend authors the event title in Russian. Where the markets carry structured facts, the heading is
  // composed in the reader's language instead, which also keeps the live and mock adapters identical.
  const heading = release
    ? economicReleaseEventTitle(release, locale)
    : localizedNaturalEventTitle(first.naturalEarthquake, first.naturalWeather, event.title, locale);
  const ordered = football
    ? [...markets].sort((a, b) => FOOTBALL_ORDER[a.footballMatch!.variant] - FOOTBALL_ORDER[b.footballMatch!.variant])
    : mutuallyExclusive ? [...markets].sort((a, b) => yesChance(b) - yesChance(a)) : markets;
  const labels = ordered.map((market) => football && market.footballMatch
    ? footballVariantLabel(market.footballMatch.variant, locale)
    : discoveryMarketRowLabel(market, locale));
  const leaderId = mutuallyExclusive && ordered.length > 0 && yesChance(ordered[0]) > 0 ? ordered[0].id : null;
  const eventHref = `/events/id/${event.id}`;

  return (
    <article className={`market-card event-card ${football ? "event-card-football" : ""} ${featured ? "market-card-featured" : ""}`}>
      <div className="market-card-topline">
        <span className="eyebrow">{groupedEventEyebrow(first, locale)}</span>
        <MarketCountdown market={first} />
      </div>

      {football ? (
        <Link href={eventHref} className="football-teams" aria-label={t(`Открыть событие: ${football.homeTeam} — ${football.awayTeam}`, `Open event: ${football.homeTeam} vs ${football.awayTeam}`)}>
          <span className="football-team"><i aria-hidden="true">{initials(football.homeTeam)}</i><strong>{football.homeTeam}</strong></span>
          <span className="football-kickoff">
            <small>{t("Начало", "Kick-off")}</small>
            <LocalDateTime value={football.commenceTime} options={{ day: "numeric", month: "short" }} />
            <strong><LocalDateTime value={football.commenceTime} options={{ hour: "2-digit", minute: "2-digit" }} /></strong>
          </span>
          <span className="football-team is-away"><i aria-hidden="true">{initials(football.awayTeam)}</i><strong>{football.awayTeam}</strong></span>
        </Link>
      ) : (
        <Link href={eventHref} className="market-title-link"><h3>{heading}</h3></Link>
      )}

      {release && (
        <div className="event-facts">
          <span>{t("Прогноз", "Forecast")} <strong>{release.forecastValueRaw}</strong></span>
          <span>{t("Прошлое", "Previous")} <strong>{release.previousValueRaw}</strong></span>
          <span><CalendarDays size={13} aria-hidden="true" />{t("Публикация", "Release")} <LocalDateTime value={release.publishTime} options={{ hour: "2-digit", minute: "2-digit" }} /></span>
        </div>
      )}
      {earthquake && !mutuallyExclusive && <PeriodProgress start={earthquake.periodStart} end={earthquake.periodEnd} />}
      {mutuallyExclusive && <DistributionBar markets={ordered} labels={labels} />}

      {football ? (
        <div className="football-picks" aria-label={t("Исходы матча", "Match outcomes")}>
          {ordered.map((market, index) => <FootballPick key={market.id} market={market} label={labels[index]} color={SEGMENT_COLORS[index % SEGMENT_COLORS.length]} />)}
        </div>
      ) : mutuallyExclusive ? (
        <div className="event-outcome-list" aria-label={t("Рынки события", "Event markets")}>
          {ordered.map((market, index) => (
            <ExclusiveRow key={market.id} market={market} label={labels[index]} color={SEGMENT_COLORS[index % SEGMENT_COLORS.length]} leader={market.id === leaderId} />
          ))}
        </div>
      ) : (
        <div className="event-outcome-list" aria-label={t("Рынки события", "Event markets")}>
          {markets.map((market) => (
            <MarketChanceRow
              key={market.id}
              market={market}
              rowLabel={discoveryMarketRowLabel(market, locale)}
              conditionMet={naturalConditionMetBadge(market.naturalEarthquake, locale)}
            />
          ))}
        </div>
      )}

      <footer className="market-card-footer">
        <span title={t("Объём торгов", "Trading volume")}>{formatCompactPoints(totals.volume, locale)} {t("объём", "volume")}</span>
        <span title={t("Пользователи, подавшие заявку", "Users who submitted an order")}>
          <UsersRound size={14} aria-hidden="true" /> {totals.traders.toLocaleString(localeTag)}
        </span>
        <span>{marketsLabel(markets.length, locale)} · {mutuallyExclusive ? t("взаимоисключающие", "mutually exclusive") : t("независимые вопросы", "independent questions")}</span>
        <Link href={eventHref} className="market-arrow" aria-label={t(`Открыть событие: ${heading}`, `Open event: ${heading}`)}>
          <ArrowUpRight size={18} />
        </Link>
      </footer>
    </article>
  );
});
