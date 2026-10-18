"use client";

import type { CSSProperties } from "react";
import { SiteLink as Link } from "@/components/site-link";
import { ArrowUpRight, Clock3, Layers, UsersRound } from "lucide-react";
import { formatCompactPoints } from "@/lib/format";
import { groupTotals } from "@/lib/discovery-grouping";
import { economicReleaseEventTitle } from "@/lib/economic-release-copy";
import { groupedEventEyebrow, groupedMarketRowLabel } from "@/lib/grouped-market-copy";
import { localizedNaturalEventTitle, naturalConditionMetBadge, naturalConditionMetNote } from "@/lib/natural-copy";
import { binaryYesNoOutcomes } from "@/lib/outcome-copy";
import type { EventDetail } from "@/lib/types";
import { EventMarketBets } from "./event-market-bets";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";
import { useMarketAcceptsOrders } from "./market-trading-status";

export function EventPageContent({ event }: { event: EventDetail }) {
  const { locale, localeTag, t } = useI18n();
  const totals = groupTotals(event.markets);
  const mutuallyExclusive = event.grouping === "mutually_exclusive";
  const first = event.markets[0];
  const yesTotal = event.markets.reduce((sum, market) => sum + (binaryYesNoOutcomes(market.outcomes).yes?.probability ?? 0), 0);
  const heading = first.economicRelease
    ? economicReleaseEventTitle(first.economicRelease, locale)
    : localizedNaturalEventTitle(first.naturalEarthquake, first.naturalWeather, event.title, locale);

  return (
    <div className="shell event-page">
      <header className="event-page-header">
        <span className="eyebrow">{groupedEventEyebrow(first, locale)}</span>
        <h1>{heading}</h1>
        {event.description ? <p className="event-page-description">{event.description}</p> : null}
        <div className="event-page-meta">
          <span>
            <Layers size={15} aria-hidden="true" /> {event.markets.length.toLocaleString(localeTag)} {t("рынка", "markets")}
          </span>
          <span>{formatCompactPoints(totals.volume, locale)} {t("объём", "volume")}</span>
          <span>
            <UsersRound size={15} aria-hidden="true" /> {totals.traders.toLocaleString(localeTag)}
          </span>
          <span>
            <Clock3 size={15} aria-hidden="true" /> {t("Торги до ", "Trades until ")}
            <LocalDateTime value={first.tradingClosesAt ?? first.closesAt} />
          </span>
        </div>
        <p className="event-page-rule">
          {mutuallyExclusive
            ? t(
                `Ровно один из ${event.markets.length} вариантов получает «Да». Независимые книги сейчас оценивают их в ${Math.round(yesTotal)}% суммарно.`,
                `Exactly one of the ${event.markets.length} options settles as Yes. The independent books currently price them at ${Math.round(yesTotal)}% in total.`,
              )
            : t("Каждый рынок этого события рассчитывается независимо.", "Every market of this event settles independently.")}
        </p>
      </header>

      <ol className="event-market-list">
        {event.markets.map((market) => (
          <EventMarketRow key={market.id} market={market} />
        ))}
      </ol>
    </div>
  );
}

function EventMarketRow({ market }: { market: EventDetail["markets"][number] }) {
  const { locale, localeTag, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  const rowLabel = groupedMarketRowLabel(market, locale);
  const conditionMet = naturalConditionMetBadge(market.naturalEarthquake, locale);
  const conditionNote = naturalConditionMetNote(market.naturalEarthquake, locale);

  return (
    <li className="event-market-row">
      <div className="event-market-main">
        <Link href={`/markets/id/${encodeURIComponent(market.id)}`} className="market-title-link" title={market.title}>
          <h2>{rowLabel}</h2>
        </Link>
        <span className="event-market-status">
          {tradeable ? t("Приём заявок открыт", "Order acceptance is open") : t("Приём заявок закрыт", "Order acceptance is closed")}
        </span>
        {conditionMet ? (
          <span className="condition-met-note" title={conditionNote ?? undefined}>
            <span className="condition-met-chip">{conditionMet}</span>
            {conditionNote}
          </span>
        ) : null}
      </div>

      <div className="event-market-prices" style={{ "--chance": `${yes?.probability ?? 0}%` } as CSSProperties}>
        <span className="event-outcome-track" aria-hidden="true"><i /></span>
        <strong>{(yes?.probability ?? 0).toLocaleString(localeTag)}%</strong>
      </div>

      <div className="event-market-actions">
        <EventMarketBets market={market} rowLabel={rowLabel} tradeable={tradeable} />
        <Link href={`/markets/id/${encodeURIComponent(market.id)}`} className="market-arrow" aria-label={t(`Открыть рынок: ${market.title}`, `Open market: ${market.title}`)}>
          <ArrowUpRight size={18} />
        </Link>
      </div>
    </li>
  );
}
