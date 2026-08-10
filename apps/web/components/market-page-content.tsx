import Link from "next/link";
import { ArrowLeft, Bookmark, CalendarClock, ChevronRight, CircleDollarSign, Share2, ShieldCheck, UsersRound } from "lucide-react";
import { formatCompactPoints, formatMarketDate } from "@/lib/format";
import type { MarketDetail, MarketStatus } from "@/lib/types";
import { MarketWorkspace } from "./market-workspace";

const marketStatusLabels: Record<MarketStatus, string> = {
  draft: "Черновик",
  scheduled: "Торги запланированы",
  open: "Торги открыты",
  suspended: "Торги приостановлены",
  closing: "Приём заявок завершён",
  closed: "Рынок закрыт",
  resolving: "Результат проверяется",
  settling: "Идёт расчёт",
  settled: "Рынок рассчитан",
  cancelled: "Рынок отменён",
};

export function MarketPageContent({ market, liveMode }: { market: MarketDetail; liveMode: boolean }) {
  return (
    <div className="shell market-page">
      <nav className="breadcrumbs" aria-label="Хлебные крошки">
        <Link href="/"><ArrowLeft size={15} /> Все рынки</Link>
        <ChevronRight size={14} aria-hidden="true" />
        <span>{market.eventTitle}</span>
      </nav>

      <header className="market-header">
        <div className="market-header-main">
          <div className="market-status-row">
            <span className={`market-status ${market.status}`}><i />{marketStatusLabels[market.status]}</span>
            {market.kind === "price_direction" && <span className="auto-market-label">Автоматическое разрешение</span>}
          </div>
          <h1>{market.title}</h1>
          <p>{market.description}</p>
        </div>
        <div className="market-header-actions">
          <button type="button" className="icon-button" aria-label="Добавить в избранное"><Bookmark size={19} /></button>
          <button type="button" className="icon-button" aria-label="Поделиться рынком"><Share2 size={19} /></button>
        </div>
      </header>

      <div className="market-meta-strip">
        <div><CircleDollarSign size={18} /><span>Объём<strong>{formatCompactPoints(market.volume)}</strong></span></div>
        <div><UsersRound size={18} /><span>Участников<strong>{market.traders.toLocaleString("ru-RU")}</strong></span></div>
        <div><ShieldCheck size={18} /><span>Ликвидность<strong>{formatCompactPoints(market.liquidity)}</strong></span></div>
        <div><CalendarClock size={18} /><span>Закрытие<strong>{formatMarketDate(market.closesAt)} МСК</strong></span></div>
      </div>

      <MarketWorkspace key={market.id} market={market} liveMode={liveMode} />

      <div className="market-info-grid">
        <section className="rules-panel">
          <span className="section-kicker">Условия</span>
          <h2>Как разрешится рынок</h2>
          {market.rules.length > 0 ? <ol>
            {market.rules.map((rule, index) => <li key={rule}><span>{String(index + 1).padStart(2, "0")}</span><p>{rule}</p></li>)}
          </ol> : <p className="rules-unavailable">Правила рынка не были переданы API. Торговля должна оставаться закрытой до их публикации.</p>}
        </section>
        <aside className="resolution-panel">
          <span className="section-kicker">Источник истины</span>
          <h2>{market.sourceLabel}</h2>
          <p>Проверка начнётся после закрытия торгов — {formatMarketDate(market.resolvedAt)} МСК.</p>
          <strong className="source-contract-label">{market.sourceUrlLabel}</strong>
          <div className="resolution-note"><ShieldCheck size={18} /><span>Правила и источник зафиксированы до начала торгов.</span></div>
        </aside>
      </div>
    </div>
  );
}
