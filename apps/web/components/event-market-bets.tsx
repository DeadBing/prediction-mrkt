"use client";

import { SiteLink as Link } from "@/components/site-link";
import { formatContractPrice, formatContractPriceNumber } from "@/lib/format";
import { marketOutcomeHref } from "@/lib/grouped-market-copy";
import { binaryYesNoOutcomes, displayOutcomeTitle } from "@/lib/outcome-copy";
import { shouldShowConfirmedOutcomePresentation } from "@/lib/settled-display";
import type { MarketSummary, Outcome } from "@/lib/types";
import { useI18n } from "./i18n-provider";

function betLabel(outcome: Outcome, locale: "ru" | "en"): string {
  return displayOutcomeTitle(outcome.shortLabel, locale);
}

/**
 * Quiet Yes/No chips in the Polymarket/Kalshi register: a tinted wash, not a solid fill. The chip shows the
 * contract number only; the accessible name still carries the VUSD unit. Closed markets stay clickable.
 * Tradeability is passed in so a parent row can share one clock with its status text.
 */
export function EventMarketBets({
  market,
  rowLabel,
  tradeable,
}: {
  market: MarketSummary;
  rowLabel: string;
  tradeable: boolean;
}) {
  const { locale, t } = useI18n();
  const { yes, no } = binaryYesNoOutcomes(market.outcomes);
  const action = tradeable ? t("Купить", "Buy") : t("Открыть", "Open");
  const winnerId = market.resolution?.winningOutcomeId ?? null;
  const resolved = shouldShowConfirmedOutcomePresentation(market.status, market.resolution) && winnerId !== null;

  function betClass(outcomeId: string, side: "yes" | "no"): string {
    const closed = tradeable ? "" : " is-closed";
    const result = !resolved ? "" : outcomeId === winnerId ? " is-winner" : " is-loser";
    return `event-bet event-bet-${side}${closed}${result}`;
  }

  return (
    <div className="event-bets">
      {yes ? (
        <Link
          href={marketOutcomeHref(market.id, yes.id)}
          className={betClass(yes.id, "yes")}
          aria-label={`${action} «${betLabel(yes, locale)}» · ${rowLabel} · ${formatContractPrice(yes.probability / 100, locale)}`}
        >
          <span>{betLabel(yes, locale)}</span>
          <strong>{formatContractPriceNumber(yes.probability / 100, locale)}</strong>
        </Link>
      ) : null}
      {no ? (
        <Link
          href={marketOutcomeHref(market.id, no.id)}
          className={betClass(no.id, "no")}
          aria-label={`${action} «${betLabel(no, locale)}» · ${rowLabel} · ${formatContractPrice(no.probability / 100, locale)}`}
        >
          <span>{betLabel(no, locale)}</span>
          <strong>{formatContractPriceNumber(no.probability / 100, locale)}</strong>
        </Link>
      ) : null}
    </div>
  );
}
