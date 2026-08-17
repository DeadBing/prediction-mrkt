"use client";

import Link from "next/link";
import { formatContractPrice } from "@/lib/format";
import { marketOutcomeHref } from "@/lib/grouped-market-copy";
import { displayOutcomeTitle } from "@/lib/outcome-copy";
import type { MarketSummary, Outcome } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { useMarketAcceptsOrders } from "./market-trading-status";

function betLabel(outcome: Outcome, locale: "ru" | "en"): string {
  return displayOutcomeTitle(outcome.shortLabel, locale);
}

/**
 * Yes/No links that open the market ticket on that side. Closed markets stay clickable so a reader can still
 * open the book; they just stop looking like a live buy.
 */
export function EventMarketBets({
  market,
  rowLabel,
}: {
  market: MarketSummary;
  rowLabel: string;
}) {
  const { locale, t } = useI18n();
  const tradeable = useMarketAcceptsOrders(market);
  const yes = market.outcomes[0];
  const no = market.outcomes[1];
  const action = tradeable ? t("Купить", "Buy") : t("Открыть", "Open");

  return (
    <div className="event-bets">
      {yes ? (
        <Link
          href={marketOutcomeHref(market.id, yes.id)}
          className={`event-bet event-bet-yes${tradeable ? "" : " is-closed"}`}
          aria-label={`${action} «${betLabel(yes, locale)}» · ${rowLabel} · ${formatContractPrice(yes.probability / 100, locale)}`}
        >
          <span>{betLabel(yes, locale)}</span>
          <strong>{formatContractPrice(yes.probability / 100, locale)}</strong>
        </Link>
      ) : null}
      {no ? (
        <Link
          href={marketOutcomeHref(market.id, no.id)}
          className={`event-bet event-bet-no${tradeable ? "" : " is-closed"}`}
          aria-label={`${action} «${betLabel(no, locale)}» · ${rowLabel} · ${formatContractPrice(no.probability / 100, locale)}`}
        >
          <span>{betLabel(no, locale)}</span>
          <strong>{formatContractPrice(no.probability / 100, locale)}</strong>
        </Link>
      ) : null}
    </div>
  );
}
