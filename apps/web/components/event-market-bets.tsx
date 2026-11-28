"use client";

import { SiteLink as Link } from "@/components/site-link";
import { outcomeAction } from "@/lib/outcome-action";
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
  const { locale } = useI18n();
  const { yes, no } = binaryYesNoOutcomes(market.outcomes);
  const winnerId = market.resolution?.winningOutcomeId ?? null;
  const resolved = shouldShowConfirmedOutcomePresentation(market.status, market.resolution) && winnerId !== null;

  function betClass(outcomeId: string, side: "yes" | "no"): string {
    const closed = tradeable ? "" : " is-closed";
    const result = !resolved ? "" : outcomeId === winnerId ? " is-winner" : " is-loser";
    return `event-bet event-bet-${side}${closed}${result}`;
  }

  return (
    <div className="event-bets">
      {([["yes", yes], ["no", no]] as const).map(([side, outcome]) => {
        if (!outcome) return null;
        const { action, value, price } = outcomeAction(outcome, tradeable, locale);
        const label = betLabel(outcome, locale);
        return <Link key={outcome.id} href={marketOutcomeHref(market.id, outcome.id)} className={betClass(outcome.id, side)}
          aria-label={[`${action} «${label}»`, rowLabel, price].filter(Boolean).join(" · ")}>
          <span>{label}</span><strong>{value}</strong>
        </Link>;
      })}
    </div>
  );
}
