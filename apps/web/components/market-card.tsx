"use client";

import { SiteLink as Link } from "@/components/site-link";
import { ArrowUpRight, Clock3, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice } from "@/lib/format";
import { discoveryMarketRowLabel } from "@/lib/grouped-market-copy";
import { naturalConditionMetBadge } from "@/lib/natural-copy";
import { binaryYesNoOutcomes } from "@/lib/outcome-copy";
import type { MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";
import { MarketChanceRow } from "./market-chance-row";
import { useMarketAcceptsOrders } from "./market-trading-status";

export function MarketCard({ market, featured = false }: { market: MarketSummary; featured?: boolean }) {
  const { locale, localeTag, t } = useI18n();
  const maxOutcomes = featured ? 4 : 3;
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  const rowLabel = discoveryMarketRowLabel(market, locale);
  // An earthquake whose Yes answer is already determined says so here: the payout still waits for the final check.
  const conditionMet = naturalConditionMetBadge(market.naturalEarthquake, locale);

  return (
    <article className={`market-card ${featured ? "market-card-featured" : ""}`}>
      <div className="market-card-topline">
        <span className="eyebrow">{market.eyebrow}</span>
      </div>

      <Link href={`/markets/id/${market.id}`} className="market-title-link">
        <h3>{market.title}</h3>
      </Link>

      {yes ? (
        <div className="event-outcome-list" aria-label={t("Исходы рынка", "Market outcomes")}>
          <MarketChanceRow market={market} rowLabel={rowLabel} conditionMet={conditionMet} />
        </div>
      ) : (
        <div className="outcome-list" aria-label={t("Исходы рынка", "Market outcomes")}>
          {market.outcomes.slice(0, maxOutcomes).map((outcome) => (
            <Link key={outcome.id} href={`/markets/id/${market.id}`} className="outcome-row">
              <span className="outcome-name">
                <span className="outcome-dot" style={{ backgroundColor: outcome.color }} />
                {outcome.shortLabel}
              </span>
              <span className="outcome-buy">{tradeable ? t("Текущая оценка", "Current estimate") : market.status === "scheduled" ? t("Стартовая оценка", "Starting estimate") : t("Последняя цена", "Last price")} {formatContractPrice(outcome.probability / 100, locale)}</span>
            </Link>
          ))}
          {market.outcomes.length > maxOutcomes && (
            <Link href={`/markets/id/${market.id}`} className="more-outcomes">
              {t("Ещё", "More")} {(market.outcomes.length - maxOutcomes).toLocaleString(localeTag)} {t("исхода", "outcomes")}
            </Link>
          )}
        </div>
      )}

      <footer className="market-card-footer">
        <span title={t("Объём торгов", "Trading volume")}>{formatCompactPoints(market.volume, locale)} {t("объём", "volume")}</span>
        <span title={t("Пользователи, подавшие заявку", "Users who submitted an order")}><UsersRound size={14} aria-hidden="true" /> {market.traders.toLocaleString(localeTag)}</span>
        <span title={market.status === "scheduled" ? t("Время открытия торговли", "Trading opens at") : market.status === "settled" ? t("Рынок рассчитан", "Market settled") : t("Время закрытия торговли", "Trading closes at")}><Clock3 size={14} aria-hidden="true" /> {market.status === "scheduled" ? <>{t("Откроется ", "Opens ")}<LocalDateTime value={market.opensAt} /></> : market.status === "settled" ? t("Рассчитан", "Settled") : <>{t("Торги до ", "Trades until ")}<LocalDateTime value={market.tradingClosesAt ?? market.closesAt} /></>}</span>
        <Link href={`/markets/id/${market.id}`} className="market-arrow" aria-label={t(`Открыть рынок: ${market.title}`, `Open market: ${market.title}`)}>
          <ArrowUpRight size={18} />
        </Link>
      </footer>
    </article>
  );
}
