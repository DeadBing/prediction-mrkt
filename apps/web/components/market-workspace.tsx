"use client";

import { useMemo, useState } from "react";
import { useRouter } from "next/navigation";
import { ArrowDown, ArrowUp, Check, ChevronDown, Info, Minus, Plus, Radio, RotateCcw } from "lucide-react";
import { BrowserApiError, placeOrder } from "@/lib/browser-api";
import { formatPoints, formatProbability } from "@/lib/format";
import { useMarketRealtime, type RealtimeConnectionState } from "@/lib/realtime";
import type { MarketDetail, MarketStatus, OrderSide, OrderTimeInForce, Outcome, PricePoint } from "@/lib/types";

function createChart(points: PricePoint[]) {
  if (!points.length) return { line: "", area: "" };
  const width = 720;
  const height = 240;
  const values = points.map((point) => point.value);
  const min = Math.max(0, Math.min(...values) - 8);
  const max = Math.min(100, Math.max(...values) + 8);
  const span = Math.max(1, max - min);
  const coordinates = points.map((point, index) => ({
    x: (index / Math.max(1, points.length - 1)) * width,
    y: height - ((point.value - min) / span) * height,
  }));
  const line = coordinates.map((point, index) => `${index === 0 ? "M" : "L"}${point.x.toFixed(1)},${point.y.toFixed(1)}`).join(" ");
  const area = `${line} L${width},${height} L0,${height} Z`;
  return { line, area };
}

function ProbabilityChart({ outcome, history }: { outcome: Outcome; history: PricePoint[] }) {
  const [range, setRange] = useState("1М");
  const chart = useMemo(() => createChart(history), [history]);
  const start = history[0]?.value ?? outcome.probability;
  const delta = outcome.probability - start;
  const hasHistory = history.length > 1;

  return (
    <section className="chart-panel" aria-labelledby="probability-chart-title">
      <div className="chart-header">
        <div>
          <span className="section-kicker">Вероятность · {outcome.shortLabel}</span>
          <div className="chart-value-row">
            <h2 id="probability-chart-title">{formatProbability(outcome.probability)}</h2>
            {hasHistory
              ? <span className={delta >= 0 ? "positive" : "negative"}>{delta >= 0 ? "+" : ""}{delta} п.п.</span>
              : <span>история недоступна</span>}
          </div>
        </div>
        <div className="range-picker" role="group" aria-label="Период графика">
          {["1Ч", "1Д", "1Н", "1М", "ВСЁ"].map((item) => (
            <button key={item} type="button" className={range === item ? "active" : undefined} aria-pressed={range === item} onClick={() => setRange(item)}>{item}</button>
          ))}
        </div>
      </div>
      {hasHistory ? <div className="main-chart">
        <div className="chart-axis" aria-hidden="true"><span>75%</span><span>50%</span><span>25%</span><span>0%</span></div>
        <svg viewBox="0 0 720 240" role="img" aria-label={`Вероятность исхода ${outcome.label} выросла с ${start}% до ${outcome.probability}%`} preserveAspectRatio="none">
          <defs>
            <linearGradient id="chart-fill" x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stopColor={outcome.color} stopOpacity="0.25" />
              <stop offset="100%" stopColor={outcome.color} stopOpacity="0" />
            </linearGradient>
          </defs>
          {[0, 80, 160, 240].map((y) => <line key={y} x1="0" x2="720" y1={y} y2={y} className="chart-grid-line" />)}
          <path d={chart.area} fill="url(#chart-fill)" />
          <path d={chart.line} fill="none" stroke={outcome.color} strokeWidth="3" vectorEffect="non-scaling-stroke" />
          <circle cx="720" cy={chart.line ? chart.line.split("L").at(-1)?.split(",")[1] : 0} r="5" fill={outcome.color} />
        </svg>
        <div className="chart-dates" aria-hidden="true">
          {[0, Math.floor((history.length - 1) / 3), Math.floor((history.length - 1) * 2 / 3), history.length - 1].map((index, labelIndex) => (
            <span key={`${history[index].at}-${labelIndex}`}>{new Intl.DateTimeFormat("ru-RU", { day: "numeric", month: "short" }).format(new Date(history[index].at))}</span>
          ))}
        </div>
      </div> : <div className="chart-empty-state"><strong>История цены пока недоступна</strong><p>Текущая оценка берётся из стакана. График появится, когда API начнёт отдавать временной ряд.</p></div>}
    </section>
  );
}

const realtimeLabels: Record<RealtimeConnectionState, string> = {
  disabled: "неактивен",
  connecting: "подключение",
  connected: "live",
  reconnecting: "синхронизация",
  disconnected: "офлайн",
};

function OrderBook({
  market,
  outcomeId,
  connectionState,
  lastSequence,
}: {
  market: MarketDetail;
  outcomeId: string;
  connectionState: RealtimeConnectionState;
  lastSequence: number;
}) {
  const [tab, setTab] = useState<"book" | "trades">("book");
  const book = market.orderBooks[outcomeId] ?? { bids: [], asks: [] };
  const bestBid = book.bids[0]?.price ?? 0;
  const bestAsk = book.asks[0]?.price ?? 0;
  const hasSpread = bestBid > 0 && bestAsk > 0;
  const recentTrades = market.recentTrades.filter((trade) => !trade.outcomeId || trade.outcomeId === outcomeId);

  return (
    <section className="book-panel" aria-labelledby="book-title">
      <div className="panel-tabs">
        <button id="book-title" type="button" className={tab === "book" ? "active" : undefined} onClick={() => setTab("book")}>Книга заявок</button>
        <button type="button" className={tab === "trades" ? "active" : undefined} onClick={() => setTab("trades")}>Последние сделки</button>
        <span
          className={`live-indicator ${connectionState}`}
          title={lastSequence > 0 ? `Последнее realtime-событие: #${lastSequence}` : "Статус realtime-соединения"}
          role="status"
          aria-live="polite"
        >
          <Radio size={13} /> {realtimeLabels[connectionState]}
        </span>
      </div>

      {tab === "book" ? (
        <div className="order-book">
          <div className="book-head"><span>Цена</span><span>Количество</span><span>Всего</span></div>
          <div className="book-side asks">
            {[...book.asks].reverse().map((level) => (
              <div className="book-row" key={`ask-${level.price}`}>
                <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 60)}%` }} />
                <strong>{level.price} кр.</strong><span>{level.quantity.toLocaleString("ru-RU")}</span><span>{level.total.toLocaleString("ru-RU")}</span>
              </div>
            ))}
          </div>
          <div className="book-spread">
            <strong>{hasSpread ? `${((bestBid + bestAsk) / 2).toFixed(1).replace(".", ",")} кр.` : "Нет котировок"}</strong>
            <span>{hasSpread ? `спред ${bestAsk - bestBid} кр.` : "ожидаем заявки"}</span>
          </div>
          <div className="book-side bids">
            {book.bids.map((level) => (
              <div className="book-row" key={`bid-${level.price}`}>
                <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 60)}%` }} />
                <strong>{level.price} кр.</strong><span>{level.quantity.toLocaleString("ru-RU")}</span><span>{level.total.toLocaleString("ru-RU")}</span>
              </div>
            ))}
          </div>
        </div>
      ) : (
        <div className="trade-tape">
          <div className="book-head"><span>Цена</span><span>Контрактов</span><span>Время</span></div>
          {recentTrades.map((trade) => (
            <div className="trade-row" key={trade.id}>
              <strong className={trade.side ? (trade.side === "buy" ? "positive" : "negative") : undefined}>{trade.price} кр.</strong>
              <span>{trade.quantity}</span>
              <time>{new Intl.DateTimeFormat("ru-RU", { hour: "2-digit", minute: "2-digit", second: "2-digit" }).format(new Date(trade.at))}</time>
            </div>
          ))}
          {!recentTrades.length && <div className="trade-empty-state">Сделок по этому исходу пока нет.</div>}
        </div>
      )}
    </section>
  );
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

function OrderTicket({
  outcome,
  marketId,
  liveMode,
  onOrderPlaced,
}: {
  outcome: Outcome;
  marketId: string;
  liveMode: boolean;
  onOrderPlaced: () => void;
}) {
  const router = useRouter();
  const [side, setSide] = useState<OrderSide>("buy");
  const [price, setPrice] = useState(outcome.probability);
  const [quantity, setQuantity] = useState(100);
  const [timeInForce, setTimeInForce] = useState<OrderTimeInForce>("GTC");
  const [notice, setNotice] = useState("");
  const [noticeTone, setNoticeTone] = useState<"success" | "error">("success");
  const [pending, setPending] = useState(false);
  const cost = price * quantity;
  const payout = quantity * 100;
  const potential = side === "buy" ? payout - cost : cost;

  async function submitOrder() {
    setNotice("");
    if (!liveMode) {
      setNoticeTone("success");
      setNotice(`${side === "buy" ? "Заявка на покупку" : "Заявка на продажу"} ${quantity} контрактов по ${price} кр. подготовлена. Локальный mock не отправляет данные.`);
      return;
    }
    if (!guidPattern.test(marketId) || !guidPattern.test(outcome.id)) {
      setNoticeTone("error");
      setNotice("Рынок ещё не связан с торговым идентификатором backend.");
      return;
    }

    setPending(true);
    try {
      const result = await placeOrder({
        marketId,
        outcomeId: outcome.id,
        side,
        timeInForce,
        priceCredits: price,
        quantity,
      });
      setNoticeTone("success");
      setNotice(result.filledQuantity > 0
        ? `Заявка принята: исполнено ${result.filledQuantity}, в книге осталось ${result.remainingQuantity}.`
        : `Заявка принята и добавлена в книгу. Остаток: ${result.remainingQuantity}.`);
      onOrderPlaced();
    } catch (error) {
      setNoticeTone("error");
      if (error instanceof BrowserApiError && error.status === 401) {
        setNotice("Для размещения заявки нужно войти в аккаунт.");
        router.push("/login");
      } else if (error instanceof BrowserApiError) {
        setNotice(error.message);
      } else {
        setNotice("Не удалось разместить заявку. Проверьте соединение и повторите попытку.");
      }
    } finally {
      setPending(false);
    }
  }

  return (
    <aside className="ticket" aria-labelledby="ticket-title">
      <div className="ticket-heading">
        <div><span className="section-kicker">Новая заявка</span><h2 id="ticket-title">{outcome.shortLabel}</h2></div>
        <span className="ticket-probability" style={{ color: outcome.color }}>{outcome.probability}%</span>
      </div>

      <div className="side-switch" role="group" aria-label="Направление заявки">
        <button type="button" className={side === "buy" ? "active buy" : undefined} aria-pressed={side === "buy"} onClick={() => setSide("buy")}>Купить</button>
        <button type="button" className={side === "sell" ? "active sell" : undefined} aria-pressed={side === "sell"} onClick={() => setSide("sell")}>Продать</button>
      </div>

      <div className="ticket-field">
        <div className="field-label"><label htmlFor="order-price">Цена за контракт</label><span>Лучшее: {outcome.probability + (side === "buy" ? 1 : -1)} кр.</span></div>
        <div className="number-control">
          <button type="button" aria-label="Уменьшить цену" onClick={() => setPrice((value) => Math.max(1, value - 1))}><Minus size={17} /></button>
          <input id="order-price" inputMode="numeric" value={price} onChange={(event) => setPrice(Math.min(99, Math.max(1, Number(event.target.value) || 1)))} />
          <span>кр.</span>
          <button type="button" aria-label="Увеличить цену" onClick={() => setPrice((value) => Math.min(99, value + 1))}><Plus size={17} /></button>
        </div>
      </div>

      <div className="ticket-field">
        <div className="field-label"><label htmlFor="order-quantity">Контрактов</label><span>Доступно: {side === "sell" ? (liveMode ? "по позиции" : "460") : "—"}</span></div>
        <div className="number-control quantity-control">
          <button type="button" aria-label="Уменьшить количество" onClick={() => setQuantity((value) => Math.max(1, value - 10))}><Minus size={17} /></button>
          <input id="order-quantity" inputMode="numeric" value={quantity} onChange={(event) => setQuantity(Math.max(1, Number(event.target.value) || 1))} />
          <button type="button" aria-label="Увеличить количество" onClick={() => setQuantity((value) => value + 10)}><Plus size={17} /></button>
        </div>
        <div className="quantity-presets">
          {[10, 50, 100, 250].map((value) => <button key={value} type="button" onClick={() => setQuantity(value)}>{value}</button>)}
        </div>
      </div>

      <div className="tif-row">
        <span>Срок заявки <button type="button" className="info-button" aria-label="Подробнее о сроке заявки"><Info size={14} /></button></span>
        <div className="select-wrap">
          <select value={timeInForce} aria-label="Срок действия заявки" onChange={(event) => setTimeInForce(event.target.value as OrderTimeInForce)}>
            <option value="GTC">До отмены</option>
            <option value="IOC">Сразу или отменить</option>
          </select>
          <ChevronDown size={15} aria-hidden="true" />
        </div>
      </div>

      <div className="ticket-summary">
        <div><span>{side === "buy" ? "Максимальная стоимость" : "Получите при исполнении"}</span><strong>{formatPoints(side === "buy" ? cost : potential)}</strong></div>
        <div><span>{side === "buy" ? "Выплата при победе" : "Освободится контрактов"}</span><strong>{side === "buy" ? formatPoints(payout) : quantity}</strong></div>
        {side === "buy" && <div className="potential-row"><span>Потенциальная прибыль</span><strong>+{formatPoints(potential)}</strong></div>}
      </div>

      <button type="button" className={`button ticket-submit ${side}`} onClick={submitOrder} disabled={pending}>
        {side === "buy" ? <ArrowUp size={18} /> : <ArrowDown size={18} />}
        {pending ? "Отправляем…" : side === "buy" ? "Разместить покупку" : "Разместить продажу"}
      </button>
      <p className="ticket-balance">{liveMode ? "Баланс проверяется сервером" : "Локальный предпросмотр заявки"}<button type="button" aria-label="Обновить данные" onClick={() => router.refresh()}><RotateCcw size={13} /></button></p>
      <p className="ticket-note"><Check size={14} /> Без комиссии в демо-сезоне</p>
      <p className="sr-only" role="status" aria-live="polite">{notice}</p>
      {notice && <div className={`ticket-toast ${noticeTone}`} role="status">{notice}</div>}
    </aside>
  );
}

export function MarketWorkspace({ market, liveMode = false }: { market: MarketDetail; liveMode?: boolean }) {
  const [outcomeId, setOutcomeId] = useState(market.outcomes[0].id);
  const outcome = market.outcomes.find((item) => item.id === outcomeId) ?? market.outcomes[0];
  const tradeable = market.status === "open";
  const realtime = useMarketRealtime({
    enabled: liveMode && tradeable && guidPattern.test(market.id),
    marketId: market.id,
    initialOrderBooks: market.orderBooks,
  });
  const visibleMarket = { ...market, orderBooks: realtime.orderBooks };

  return (
    <>
      <div className="outcome-selector" role="tablist" aria-label="Выберите исход">
        {market.outcomes.map((item) => (
          <button
            key={item.id}
            type="button"
            role="tab"
            aria-selected={item.id === outcomeId}
            className={item.id === outcomeId ? "active" : undefined}
            onClick={() => setOutcomeId(item.id)}
          >
            <span className="outcome-selector-label"><i style={{ background: item.color }} />{item.label}</span>
            <strong>{item.probability}%</strong>
            {item.change24h === null
              ? <em>24ч · —</em>
              : <em className={item.change24h >= 0 ? "positive" : "negative"}>{item.change24h > 0 ? "+" : ""}{item.change24h.toFixed(1)}</em>}
          </button>
        ))}
      </div>

      <div className="market-trading-layout">
        <div className="market-data-column">
          <ProbabilityChart outcome={outcome} history={market.priceHistory[outcome.id]} />
          <OrderBook
            market={visibleMarket}
            outcomeId={outcome.id}
            connectionState={realtime.connectionState}
            lastSequence={realtime.lastSequence}
          />
        </div>
        {tradeable ? <OrderTicket
          key={outcome.id}
          outcome={outcome}
          marketId={market.id}
          liveMode={liveMode}
          onOrderPlaced={realtime.refreshOrderBook}
        /> : <TradingUnavailable status={market.status} />}
      </div>
    </>
  );
}

const unavailableTradingCopy: Record<MarketStatus, string> = {
  draft: "Рынок ещё находится в черновике.",
  scheduled: "Торги откроются по расписанию.",
  open: "Торги открыты.",
  suspended: "Торги временно приостановлены администратором.",
  closing: "Приём новых заявок завершён, книга закрывается.",
  closed: "Торги завершены, рынок ожидает результата.",
  resolving: "Результат рынка проверяется.",
  settling: "Выплаты по рынку рассчитываются.",
  settled: "Рынок рассчитан, новые заявки не принимаются.",
  cancelled: "Рынок отменён, новые заявки не принимаются.",
};

function TradingUnavailable({ status }: { status: MarketStatus }) {
  return (
    <aside className="ticket ticket-unavailable" aria-labelledby="ticket-unavailable-title">
      <span className="section-kicker">Торговля недоступна</span>
      <h2 id="ticket-unavailable-title">Книга только для просмотра</h2>
      <p>{unavailableTradingCopy[status]}</p>
      <div className="resolution-note"><Check size={18} /><span>Существующие котировки и сделки остаются доступны для проверки.</span></div>
    </aside>
  );
}
