import Link from "next/link";
import { ArrowLeft, CalendarClock, ChevronRight, CircleDollarSign, Clock3, ShieldCheck, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice } from "@/lib/format";
import type { MarketDetail, MarketStatus } from "@/lib/types";
import { LocalDateInterval, LocalDateTime } from "./local-date-time";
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
  const resolution = market.resolution;
  const winningOutcome = resolution?.winningOutcomeId ? market.outcomes.find((outcome) => outcome.id === resolution.winningOutcomeId) : null;
  const evidenceValue = (...keys: string[]) => {
    for (const key of keys) {
      const value = resolution?.evidence[key];
      if (typeof value === "string" || typeof value === "number") return String(value);
    }
    return null;
  };
  const evidenceOpen = evidenceValue("Open", "open");
  const evidenceClose = evidenceValue("Close", "close");
  const evidenceDecision = evidenceValue("Decision", "decision");
  const observationKnown = market.observationStartsAt !== null && market.observationEndsAt !== null;
  const terminal = market.status === "settled" || market.status === "cancelled";
  const challengeEndsAt = resolution?.confirmedAt && market.challengeWindowMinutes !== null
    ? new Date(Date.parse(resolution.confirmedAt) + market.challengeWindowMinutes * 60_000).toISOString()
    : null;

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
      </header>

      <div className="market-meta-strip">
        <div><CircleDollarSign size={18} /><span>Объём сделок<strong>{formatCompactPoints(market.volume)}</strong></span></div>
        <div><UsersRound size={18} /><span>Участников<strong>{market.traders.toLocaleString("ru-RU")}</strong></span></div>
        <div><ShieldCheck size={18} /><span>Ликвидность<strong>{formatCompactPoints(market.liquidity)}</strong></span></div>
        <div><CalendarClock size={18} /><span>{market.status === "scheduled" ? "Торги откроются" : "Торговля до"}<strong><LocalDateTime value={market.status === "scheduled" ? market.opensAt : market.closesAt} /></strong></span></div>
      </div>

      <section className="market-contract-summary" aria-label="Что именно торгуется">
        <div><Clock3 size={19} /><span>Период результата{observationKnown ? <><strong><LocalDateInterval start={market.observationStartsAt!} end={market.observationEndsAt!} /></strong><small>Время показано в часовом поясе вашего браузера.</small></> : <><strong>Зафиксирован в правилах рынка</strong><small>API не передал отдельный структурированный интервал; ориентируйтесь на опубликованные условия.</small></>}</span></div>
        <div><ShieldCheck size={19} /><span>Как работает контракт<strong>Цена 0,62 VUSD ≈ оценка 62%</strong><small>Победивший контракт погашается по 1 VUSD, проигравший — по 0.</small></span></div>
        <div><CircleDollarSign size={19} /><span>Что такое VUSD<strong>Virtual balance · No cash value</strong><small>VUSD нельзя купить, вывести, обменять или конвертировать в деньги.</small></span></div>
      </section>

      <MarketWorkspace key={market.id} market={market} liveMode={liveMode} />

      <div className="market-info-grid">
        <section className="rules-panel">
          <span className="section-kicker">Условия</span>
          <h2>Как разрешится рынок</h2>
          {market.rules.length > 0 ? <ol>
            {market.rules.map((rule, index) => <li key={rule}><span>{String(index + 1).padStart(2, "0")}</span><p>{rule}</p></li>)}
          </ol> : <p className="rules-unavailable">Правила рынка не были переданы API. Торговля должна оставаться закрытой до их публикации.</p>}
        </section>
        <aside className={`resolution-panel ${resolution ? "has-result" : ""}`}>
          {resolution ? <>
            <span className="section-kicker">{terminal ? "Финальный результат" : "Предварительный результат"}</span>
            <h2>{winningOutcome ? `Победил исход «${winningOutcome.label}»` : "Нейтральный расчёт рынка"}</h2>
            <p>{resolution.method === "Void" ? "Результат нельзя было надёжно определить: полный 1 VUSD делится между исходами по опубликованному правилу." : `Решение получено из ${market.sourceLabel} и сохранено вместе с доказательствами.`}</p>
            {(evidenceOpen || evidenceClose || evidenceDecision) && <dl className="resolution-evidence">
              {evidenceOpen && <div><dt>Open</dt><dd>{evidenceOpen}</dd></div>}
              {evidenceClose && <div><dt>Close</dt><dd>{evidenceClose}</dd></div>}
              {evidenceDecision && <div><dt>Правило</dt><dd>{evidenceDecision}</dd></div>}
            </dl>}
            <div className="resolution-payouts">{resolution.payouts.map((payout) => {
              const outcome = market.outcomes.find((item) => item.id === payout.outcomeId);
              return <span key={payout.outcomeId}>{outcome?.shortLabel ?? "Исход"}<strong>{formatContractPrice(payout.payout)}</strong></span>;
            })}</div>
            {resolution.sourceUrl && <a className="source-contract-label" href={resolution.sourceUrl} target="_blank" rel="noreferrer">Открыть первичное доказательство</a>}
            <div className="resolution-note"><ShieldCheck size={18} /><span>{terminal && resolution.confirmedAt
              ? <>Финальный результат подтверждён <LocalDateTime value={resolution.confirmedAt} />.</>
              : challengeEndsAt
                ? <>Подтверждено <LocalDateTime value={resolution.confirmedAt!} />; подать допустимый спор можно до <LocalDateTime value={challengeEndsAt} />.</>
                : market.challengeWindowMinutes !== null
                  ? <>Опубликовано <LocalDateTime value={resolution.proposedAt} />; после подтверждения действует окно оспаривания {market.challengeWindowMinutes} минут.</>
                  : <>Опубликовано <LocalDateTime value={resolution.proposedAt} />. Порядок проверки указан в правилах рынка.</>}</span></div>
          </> : <>
            <span className="section-kicker">Источник истины</span>
            <h2>{market.sourceLabel}</h2>
            <p>{market.resolvedAt
              ? <>После <LocalDateTime value={market.resolvedAt} /> система ждёт окончательные данные, повторно подтверждает их и публикует доказательства.</>
              : "Система применит источник и срок, зафиксированные в опубликованных правилах рынка."}</p>
            <strong className="source-contract-label">{market.sourceUrlLabel}</strong>
            <div className="resolution-note"><ShieldCheck size={18} /><span>{market.challengeWindowMinutes !== null
              ? `Правила и источник зафиксированы до торгов. Окно оспаривания — ${market.challengeWindowMinutes} минут.`
              : "Правила и источник зафиксированы до торгов; порядок проверки указан в условиях рынка."}</span></div>
          </>}
        </aside>
      </div>
    </div>
  );
}
