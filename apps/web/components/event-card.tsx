"use client";

import Link from "next/link";
import { ArrowUpRight, Clock3, Layers, UsersRound } from "lucide-react";
import { formatCompactPoints } from "@/lib/format";
import { groupTotals } from "@/lib/discovery-grouping";
import { economicReleaseEventTitle } from "@/lib/economic-release-copy";
import { groupedMarketRowLabel } from "@/lib/grouped-market-copy";
import { localizedNaturalEventTitle, naturalConditionMetBadge } from "@/lib/natural-copy";
import type { DiscoveryEvent, MarketSummary } from "@/lib/types";
import { EventMarketBets } from "./event-market-bets";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";

/**
 * One card for an event that owns several markets. Each market keeps its own book, so every row names only the
 * variant and offers Yes/No links into that market's ticket. The card only aggregates what is genuinely additive.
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
        <span className="eyebrow">{first.eyebrow}</span>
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
          ? t("Ровно один вариант получает «Да»: варианты исключают друг друга.", "Exactly one option settles as Yes: the options exclude each other.")
          : t("Несколько независимых вопросов одного события.", "Several independent questions of one event.")}
      </p>

      <div className="event-outcome-list" aria-label={t("Рынки события", "Event markets")}>
        {markets.map((market) => {
          const yes = market.outcomes[0];
          const rowLabel = groupedMarketRowLabel(market, locale);
          const conditionMet = naturalConditionMetBadge(market.naturalEarthquake, locale);
          return (
            <div key={market.id} className="event-outcome-row">
              <Link href={`/markets/id/${market.id}`} className="event-outcome-main" title={market.title}>
                <span className="outcome-dot" style={{ backgroundColor: yes?.color }} />
                {conditionMet ? <span className="condition-met-chip">{conditionMet}</span> : null}
                <span className="event-outcome-label">{rowLabel}</span>
                {yes ? (
                  <span className="event-outcome-chance">{yes.probability.toLocaleString(localeTag)}%</span>
                ) : null}
              </Link>
              <EventMarketBets market={market} rowLabel={rowLabel} />
            </div>
          );
        })}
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
