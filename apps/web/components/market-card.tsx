import Link from "next/link";
import { ArrowUpRight, Clock3, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice, formatSignedPercent } from "@/lib/format";
import type { MarketSummary } from "@/lib/types";
import { LocalDateTime } from "./local-date-time";
import { MiniLine } from "./mini-line";

export function MarketCard({ market, featured = false }: { market: MarketSummary; featured?: boolean }) {
  const primary = market.outcomes[0];
  const maxOutcomes = featured ? 4 : 3;
  const tradeable = market.status === "open";

  return (
    <article className={`market-card ${featured ? "market-card-featured" : ""}`}>
      <div className="market-card-topline">
        <span className="eyebrow">{market.eyebrow}</span>
        {market.kind === "price_direction" && <span className="auto-badge"><span /> авто</span>}
      </div>

      <Link href={`/markets/id/${market.id}`} className="market-title-link">
        <h3>{market.title}</h3>
      </Link>

      <div className="card-chart-row">
        <div>
          <strong className="hero-probability">{primary.probability}%</strong>
          {primary.change24h === null
            ? <span className="change">24ч · нет данных</span>
            : <span className={`change ${primary.change24h >= 0 ? "positive" : "negative"}`}>{formatSignedPercent(primary.change24h)}</span>}
        </div>
        {market.sparkline.length > 1
          ? <MiniLine points={market.sparkline} positive={(primary.change24h ?? 0) >= 0} label={`Динамика вероятности исхода ${primary.shortLabel}`} />
          : <span className="market-history-unavailable">История цены<br />пока недоступна</span>}
      </div>

      <div className="outcome-list" aria-label="Исходы рынка">
        {market.outcomes.slice(0, maxOutcomes).map((outcome) => (
          <Link key={outcome.id} href={`/markets/id/${market.id}`} className="outcome-row">
            <span className="outcome-name">
              <span className="outcome-dot" style={{ backgroundColor: outcome.color }} />
              {outcome.shortLabel}
            </span>
            <span className="outcome-buy">{tradeable ? "Текущая оценка" : market.status === "scheduled" ? "Стартовая оценка" : "Последняя цена"} {formatContractPrice(outcome.probability / 100)}</span>
          </Link>
        ))}
        {market.outcomes.length > maxOutcomes && (
          <Link href={`/markets/id/${market.id}`} className="more-outcomes">
            Ещё {market.outcomes.length - maxOutcomes} исхода
          </Link>
        )}
      </div>

      <footer className="market-card-footer">
        <span title="Объём торгов">{formatCompactPoints(market.volume)} объём</span>
        <span><UsersRound size={14} aria-hidden="true" /> {market.traders}</span>
        <span title={market.status === "scheduled" ? "Время открытия торговли" : "Время закрытия торговли"}><Clock3 size={14} aria-hidden="true" /> {market.status === "scheduled" ? "Откроется " : "Торги до "}<LocalDateTime value={market.status === "scheduled" ? market.opensAt : market.closesAt} /></span>
        <Link href={`/markets/id/${market.id}`} className="market-arrow" aria-label={`Открыть рынок: ${market.title}`}>
          <ArrowUpRight size={18} />
        </Link>
      </footer>
    </article>
  );
}
