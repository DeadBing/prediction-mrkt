"use client";

import type { CSSProperties } from "react";
import { SiteLink as Link } from "@/components/site-link";
import { binaryYesNoOutcomes } from "@/lib/outcome-copy";
import type { MarketSummary } from "@/lib/types";
import { EventMarketBets } from "./event-market-bets";
import { useI18n } from "./i18n-provider";
import { useMarketAcceptsOrders } from "./market-trading-status";

/**
 * One Polymarket-style register line: short condition, a shared chance track, the Yes percent, and Yes/No chips.
 * Grouped events and standalone hourly/Forex cards share this so discovery stays one visual language.
 */
export function MarketChanceRow({
  market,
  rowLabel,
  conditionMet = null,
}: {
  market: MarketSummary;
  rowLabel: string;
  conditionMet?: string | null;
}) {
  const { localeTag, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  const chance = yes?.probability ?? 0;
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
