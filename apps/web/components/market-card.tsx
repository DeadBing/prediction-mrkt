"use client";

import { SiteLink as Link } from "@/components/site-link";
import { ArrowUpRight, Clock3, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice } from "@/lib/format";
import { discoveryMarketRowLabel, marketOutcomeHref } from "@/lib/grouped-market-copy";
import { naturalConditionMetBadge } from "@/lib/natural-copy";
import { binaryYesNoOutcomes, displayOutcomeTitle } from "@/lib/outcome-copy";
import type { MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";
import { MarketChanceRow } from "./market-chance-row";
import { useMarketAcceptsOrders } from "./market-trading-status";
import { EventMarketBets } from "./event-market-bets";
import { HourlyWindow } from "./hourly-window";
import { ReferenceMiniChart } from "./reference-mini-chart";
import type { HourlyReferenceSeries } from "./use-hourly-reference";
import { hourlyReferenceSource } from "@/lib/hourly-reference";
import { formatPriceChange, priceChangeDirection, priceChangePeriod, priceChangePeriodLabel } from "@/lib/price-change";

export function MarketCard({ market, featured = false, reference }: { market: MarketSummary; featured?: boolean; reference?: HourlyReferenceSeries }) {
  const { locale, localeTag, t } = useI18n();
  const maxOutcomes = featured ? 4 : 3;
  const tradeable = useMarketAcceptsOrders(market);
  const { yes } = binaryYesNoOutcomes(market.outcomes);
  const rowLabel = discoveryMarketRowLabel(market, locale);
  const referenceSource = hourlyReferenceSource(market);
  const changePeriod = priceChangePeriod(market.priceChangeSince, market.opensAt);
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

      {yes && market.kind === "price_direction" ? (
        <div className="hourly-body">
          <div className="hourly-chance">
            <strong>{yes.probability.toLocaleString(localeTag)}%</strong>
            <small>{tradeable
              ? t(`оценка рынка для «${displayOutcomeTitle(yes.shortLabel, "ru")}»`, `market estimate for “${displayOutcomeTitle(yes.shortLabel, "en")}”`)
              : market.status === "scheduled"
                ? t("стартовая оценка", "starting estimate")
                : t("последняя оценка", "last estimate")}</small>
            {yes.priceChange !== null && changePeriod ? (() => {
              const direction = priceChangeDirection(yes.priceChange);
              return (
                <span className={`price-change${direction === "flat" ? "" : ` ${direction}`}`}
                  title={t("Изменение цены сделок за период", "Traded price change over the period")}>
                  <span aria-hidden="true">{direction === "positive" ? "▲" : direction === "negative" ? "▼" : "•"}</span>
                  {formatPriceChange(yes.priceChange, locale)}
                  <small>{priceChangePeriodLabel(changePeriod, locale)}</small>
                </span>
              );
            })() : null}
          </div>
          {referenceSource && market.strikePrice != null
            ? <ReferenceMiniChart series={reference} strike={market.strikePrice} symbol={referenceSource.symbol} />
            : null}
          <HourlyWindow market={market} />
          <div className="hourly-bets"><EventMarketBets market={market} rowLabel={rowLabel} tradeable={tradeable} /></div>
        </div>
      ) : yes ? (
        <div className="event-outcome-list" aria-label={t("Исходы рынка", "Market outcomes")}>
          <MarketChanceRow market={market} rowLabel={rowLabel} conditionMet={conditionMet} />
        </div>
      ) : (
        <div className="outcome-list" aria-label={t("Исходы рынка", "Market outcomes")}>
          {market.outcomes.slice(0, maxOutcomes).map((outcome) => (
            <Link key={outcome.id} href={marketOutcomeHref(market.id, outcome.id)} className="outcome-row">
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
