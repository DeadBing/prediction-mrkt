"use client";

import type { CSSProperties } from "react";
import Link from "next/link";
import { ArrowUpRight, Clock3, Layers, UsersRound } from "lucide-react";
import { formatCompactPoints } from "@/lib/format";
import { groupTotals } from "@/lib/discovery-grouping";
import { economicReleaseEventTitle } from "@/lib/economic-release-copy";
import { groupedEventEyebrow, groupedMarketRowLabel } from "@/lib/grouped-market-copy";
import { localizedNaturalEventTitle, naturalConditionMetBadge } from "@/lib/natural-copy";
import { binaryYesNoOutcomes } from "@/lib/outcome-copy";
import type { DiscoveryEvent, MarketSummary } from "@/lib/types";
import { EventMarketBets } from "./event-market-bets";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";
import { useMarketAcceptsOrders } from "./market-trading-status";

/**
 * One full-width card for an event that owns several markets. The heading names the occurrence; each row is a
 * compact register: short condition, a shared chance track column, the percent, and tinted Yes/No chips.
 */
export function EventCard({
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
  // The backend authors the event title in Russian. Where the markets carry structured facts, the heading is
  // composed in the reader's language instead, which also keeps the live and mock adapters identical.
  const heading = first.economicRelease
    ? economicReleaseEventTitle(first.economicRelease, locale)
    : localizedNaturalEventTitle(first.naturalEarthquake, first.naturalWeather, event.title, locale);

  return (
    <article className={`market-card event-card ${featured ? "market-card-featured" : ""}`}>
      <div className="market-card-topline">
        <span className="eyebrow">{groupedEventEyebrow(first, locale)}</span>
        <span className="event-card-badge">
          <Layers size={13} aria-hidden="true" />
          {markets.length.toLocaleString(localeTag)} {t("рынка", "markets")}
        </span>
      </div>

      <Link href={`/events/id/${event.id}`} className="market-title-link">
        <h3>{heading}</h3>
      </Link>

      <p className="event-card-hint">
        {mutuallyExclusive
          ? t("Взаимоисключающие варианты", "Mutually exclusive options")
          : t("Независимые вопросы", "Independent questions")}
      </p>

      <div className="event-outcome-list" aria-label={t("Рынки события", "Event markets")}>
        {markets.map((market) => (
          <EventCardMarketRow key={market.id} market={market} />
        ))}
      </div>

      <footer className="market-card-footer">
        <span title={t("Объём торгов", "Trading volume")}>{formatCompactPoints(totals.volume, locale)} {t("объём", "volume")}</span>
        <span title={t("Пользователи, подавшие заявку", "Users who submitted an order")}>
          <UsersRound size={14} aria-hidden="true" /> {totals.traders.toLocaleString(localeTag)}
        </span>
        <span title={t("Время закрытия торговли", "Trading closes at")}>
          <Clock3 size={14} aria-hidden="true" /> {t("Торги до ", "Trades until ")}
          <LocalDateTime value={first.tradingClosesAt ?? first.closesAt} />
        </span>
        <Link href={`/events/id/${event.id}`} className="market-arrow" aria-label={t(`Открыть событие: ${heading}`, `Open event: ${heading}`)}>
          <ArrowUpRight size={18} />
        </Link>
      </footer>
    </article>
  );
}

function EventCardMarketRow({ market }: { market: MarketSummary }) {
  const { locale, localeTag, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  const chance = yes?.probability ?? 0;
  const rowLabel = groupedMarketRowLabel(market, locale);
  const conditionMet = naturalConditionMetBadge(market.naturalEarthquake, locale);
  const marketHref = `/markets/id/${encodeURIComponent(market.id)}`;

  return (
    <div className="event-outcome-row" style={{ "--chance": `${chance}%` } as CSSProperties}>
      <Link href={marketHref} className="event-outcome-main" title={market.title}>
        <span className="event-outcome-copy">
          {conditionMet ? <span className="condition-met-chip">{conditionMet}</span> : null}
          <span className="event-outcome-label">{rowLabel}</span>
        </span>
        <span className="event-outcome-track" aria-hidden="true"><i /></span>
      </Link>
      <Link
        href={marketHref}
        className="event-outcome-chance"
        aria-label={t(`Открыть рынок: ${market.title}`, `Open market: ${market.title}`)}
      >
        {chance.toLocaleString(localeTag)}%
      </Link>
      <EventMarketBets market={market} rowLabel={rowLabel} tradeable={tradeable} />
    </div>
  );
}
