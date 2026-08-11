"use client";

import { useEffect, useMemo, useRef, useState } from "react";
import { useRouter } from "next/navigation";
import { ArrowDown, ArrowUp, Check, ChevronDown, Info, Minus, Plus, Radio, RotateCcw, Zap } from "lucide-react";
import { BrowserApiError, placeOrder } from "@/lib/browser-api";
import { formatContractPrice, formatPoints, formatProbability } from "@/lib/format";
import { useMarketRealtime, type RealtimeConnectionState } from "@/lib/realtime";
import type { MarketDetail, MarketStatus, OrderBookLevel, OrderSide, OrderTimeInForce, Outcome } from "@/lib/types";
import { LocalDateTime } from "./local-date-time";
import { ProbabilityChart } from "./probability-chart";
import { ReferencePriceChart } from "./reference-price-chart";

const realtimeLabels: Record<RealtimeConnectionState, string> = {
  disabled: "демо-снимок",
  connecting: "подключение",
  connected: "live",
  reconnecting: "синхронизация",
  disconnected: "офлайн",
};

type ExecutableBookLevel = OrderBookLevel & { includesImpliedLiquidity?: boolean };
type ExecutableBook = { bids: ExecutableBookLevel[]; asks: ExecutableBookLevel[] };

function executableBookForOutcome(market: MarketDetail, outcomeId: string): ExecutableBook {
  const direct = market.orderBooks[outcomeId] ?? { bids: [], asks: [] };
  if (market.outcomes.length !== 2) return direct;

  const opposite = market.outcomes.find((item) => item.id !== outcomeId);
  const oppositeBook = opposite ? market.orderBooks[opposite.id] : undefined;
  if (!oppositeBook?.bids.length) return direct;

  // A resting BUY on the opposite binary outcome is executable liquidity for this BUY:
  // both participants fund one complete set, and the late taker pays the remainder to 1 VUSD.
  const levels = new Map<number, { quantity: number; includesImpliedLiquidity: boolean }>();
  for (const ask of direct.asks) {
    const atoms = Math.round(ask.price * 10_000);
    const current = levels.get(atoms) ?? { quantity: 0, includesImpliedLiquidity: false };
    current.quantity += ask.quantity;
    levels.set(atoms, current);
  }
  for (const bid of oppositeBook.bids) {
    const atoms = 10_000 - Math.round(bid.price * 10_000);
    if (atoms < 100 || atoms > 9_900) continue;
    const current = levels.get(atoms) ?? { quantity: 0, includesImpliedLiquidity: false };
    current.quantity += bid.quantity;
    current.includesImpliedLiquidity = true;
    levels.set(atoms, current);
  }

  let total = 0;
  const asks = [...levels.entries()]
    .sort(([left], [right]) => left - right)
    .map(([atoms, level]) => {
      total += level.quantity;
      return {
        price: atoms / 10_000,
        quantity: level.quantity,
        total,
        includesImpliedLiquidity: level.includesImpliedLiquidity,
      };
    });
  return { bids: direct.bids, asks };
}

function OrderBook({ market, outcomeId, connectionState, lastSequence }: {
  market: MarketDetail;
  outcomeId: string;
  connectionState: RealtimeConnectionState;
  lastSequence: number;
}) {
  const [tab, setTab] = useState<"book" | "trades">("book");
  const book = executableBookForOutcome(market, outcomeId);
  const bestBid = book.bids[0]?.price;
  const bestAsk = book.asks[0]?.price;
  const hasSpread = bestBid !== undefined && bestAsk !== undefined;
  const recentTrades = market.recentTrades.filter((trade) => !trade.outcomeId || trade.outcomeId === outcomeId);
  const bookTabId = `book-tab-${outcomeId}`;
  const tradesTabId = `trades-tab-${outcomeId}`;
  const bookPanelId = `book-panel-${outcomeId}`;
  const tradesPanelId = `trades-panel-${outcomeId}`;

  return (
    <section className="book-panel" aria-label="Книга заявок и состоявшиеся сделки">
      <div className="panel-tabs" role="tablist" aria-label="Данные рынка">
        <button id={bookTabId} type="button" role="tab" aria-selected={tab === "book"} aria-controls={bookPanelId} className={tab === "book" ? "active" : undefined} onClick={() => setTab("book")}>Книга заявок</button>
        <button id={tradesTabId} type="button" role="tab" aria-selected={tab === "trades"} aria-controls={tradesPanelId} className={tab === "trades" ? "active" : undefined} onClick={() => setTab("trades")}>Состоявшиеся сделки</button>
        <span className={`live-indicator ${connectionState}`} title={lastSequence > 0 ? `Последнее realtime-событие: #${lastSequence}` : "Статус обновлений"} role="status" aria-live="polite">
          <Radio size={13} /> {realtimeLabels[connectionState]}
        </span>
      </div>

      {tab === "book" ? (
        <div id={bookPanelId} role="tabpanel" aria-labelledby={bookTabId}>
          <div className="quote-explainer" role="note">
            <span><i className="ask-dot" />Купить сейчас<strong>{bestAsk === undefined ? "нет цены" : formatContractPrice(bestAsk)}</strong></span>
            <span><i className="bid-dot" />Продать сейчас<strong>{bestBid === undefined ? "нет цены" : formatContractPrice(bestBid)}</strong></span>
          </div>
          <div className="order-book">
            <div className="book-head"><span>Цена, VUSD</span><span>Контрактов</span><span>Накопительно</span></div>
            <div className="book-side asks">
              {[...book.asks].reverse().map((level) => (
                <div className="book-row" key={`ask-${level.price}`}>
                  <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 6)}%` }} />
                  <strong title={level.includesImpliedLiquidity ? "Исполнимо через покупку противоположного исхода и создание полного набора" : "Прямая заявка на продажу"}>
                    {formatContractPrice(level.price)}{level.includesImpliedLiquidity && <small className="implied-liquidity-badge">набор</small>}
                  </strong><span>{level.quantity.toLocaleString("ru-RU")}</span><span>{level.total.toLocaleString("ru-RU")}</span>
                </div>
              ))}
              {!book.asks.length && <div className="trade-empty-state">Заявок на продажу пока нет.</div>}
            </div>
            <div className="book-spread">
              <strong>{hasSpread ? formatContractPrice((bestBid + bestAsk) / 2) : "Нет двухсторонней цены"}</strong>
              <span>{hasSpread ? `спред ${formatContractPrice(bestAsk - bestBid)}` : "ждём встречные заявки участников"}</span>
            </div>
            <div className="book-side bids">
              {book.bids.map((level) => (
                <div className="book-row" key={`bid-${level.price}`}>
                  <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 6)}%` }} />
                  <strong>{formatContractPrice(level.price)}</strong><span>{level.quantity.toLocaleString("ru-RU")}</span><span>{level.total.toLocaleString("ru-RU")}</span>
                </div>
              ))}
              {!book.bids.length && <div className="trade-empty-state">Заявок на покупку пока нет.</div>}
            </div>
            <p className="implied-liquidity-note">Метка «набор» означает исполнимую встречную покупку противоположного исхода. Два участника вместе вносят ровно 1 VUSD обеспечения.</p>
          </div>
        </div>
      ) : (
        <div id={tradesPanelId} role="tabpanel" aria-labelledby={tradesTabId} className="trade-tape">
          <div className="book-head"><span>Цена, VUSD</span><span>Контрактов</span><span>Время</span></div>
          {recentTrades.map((trade) => (
            <div className="trade-row" key={trade.id}>
              <strong className={trade.side ? (trade.side === "buy" ? "positive" : "negative") : undefined}>{formatContractPrice(trade.price)}</strong>
              <span>{trade.quantity}</span>
              <LocalDateTime value={trade.at} options={{ hour: "2-digit", minute: "2-digit", second: "2-digit", timeZoneName: "short" }} />
            </div>
          ))}
          {!recentTrades.length && <div className="trade-empty-state">Сделок по этому исходу пока нет. Заявки в книге не считаются сделками.</div>}
        </div>
      )}
    </section>
  );
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
type TicketMode = "quick" | "limit";
const MAX_USER_ORDER_VUSD = 25;

function normalizeAmount(value: number): number {
  if (!Number.isFinite(value)) return 1;
  return Math.min(MAX_USER_ORDER_VUSD, Math.max(1, Math.round(value * 100) / 100));
}

function normalizeQuantity(value: number, maximum: number): number {
  if (!Number.isSafeInteger(value)) value = Number.isFinite(value) ? Math.floor(value) : 1;
  return Math.min(Math.max(1, maximum), Math.max(1, value));
}

function estimateExecution(levels: OrderBookLevel[], side: OrderSide, limitPrice: number | undefined, requestedQuantity: number) {
  if (limitPrice === undefined || requestedQuantity <= 0) return { filledQuantity: 0, gross: 0, averagePrice: null as number | null };
  let remaining = requestedQuantity;
  let filledQuantity = 0;
  let gross = 0;
  for (const level of levels) {
    const eligible = side === "buy" ? level.price <= limitPrice : level.price >= limitPrice;
    if (!eligible) break;
    const filledAtLevel = Math.min(remaining, level.quantity);
    filledQuantity += filledAtLevel;
    gross += filledAtLevel * level.price;
    remaining -= filledAtLevel;
    if (remaining === 0) break;
  }
  return { filledQuantity, gross, averagePrice: filledQuantity > 0 ? gross / filledQuantity : null };
}

function OrderTicket({ outcome, marketId, book, liveMode, onOrderPlaced }: {
  outcome: Outcome;
  marketId: string;
  book: MarketDetail["orderBooks"][string];
  liveMode: boolean;
  onOrderPlaced: () => void;
}) {
  const router = useRouter();
  const [mode, setMode] = useState<TicketMode>("quick");
  const [side, setSide] = useState<OrderSide>("buy");
  const [limitPrice, setLimitPrice] = useState(outcome.probability / 100);
  const [quantity, setQuantity] = useState(25);
  const [amount, setAmount] = useState(25);
  const [guard, setGuard] = useState(0.02);
  const [timeInForce, setTimeInForce] = useState<OrderTimeInForce>("GTC");
  const [notice, setNotice] = useState("");
  const [noticeTone, setNoticeTone] = useState<"success" | "error" | "neutral">("neutral");
  const [pending, setPending] = useState(false);
  const pendingRef = useRef(false);
  const retryIntentRef = useRef<{ fingerprint: string; clientOrderId: string } | null>(null);
  const bestAsk = book.asks[0]?.price;
  const bestBid = book.bids[0]?.price;
  const immediatePrice = side === "buy" ? bestAsk : bestBid;
  const guardedPrice = immediatePrice === undefined
    ? undefined
    : side === "buy" ? Math.min(0.99, immediatePrice + guard) : Math.max(0.01, immediatePrice - guard);
  const quickQuantity = side === "buy" && guardedPrice ? Math.max(0, Math.floor(amount / guardedPrice)) : quantity;
  const submitPrice = mode === "quick" ? guardedPrice : limitPrice;
  const submitQuantity = mode === "quick" ? quickQuantity : quantity;
  const maximumQuantity = submitPrice === undefined ? 1 : Math.max(1, Math.floor(MAX_USER_ORDER_VUSD / submitPrice));
  const execution = estimateExecution(side === "buy" ? book.asks : book.bids, side, submitPrice, submitQuantity);
  const maximumCost = side === "buy" ? (submitPrice ?? 0) * submitQuantity : 0;
  const orderNotional = (submitPrice ?? 0) * submitQuantity;
  const exceedsPilotLimit = orderNotional > MAX_USER_ORDER_VUSD + 0.000_001;
  const payout = mode === "quick" ? execution.filledQuantity : submitQuantity;

  function chooseMode(nextMode: TicketMode) {
    setMode(nextMode);
    if (nextMode === "limit" && immediatePrice !== undefined) setLimitPrice(immediatePrice);
  }

  function chooseSide(nextSide: OrderSide) {
    setSide(nextSide);
    const nextPrice = nextSide === "buy" ? bestAsk : bestBid;
    if (mode === "limit" && nextPrice !== undefined) setLimitPrice(nextPrice);
  }

  async function submitOrder() {
    if (pendingRef.current) return;
    setNotice("");
    if (submitPrice === undefined || !Number.isSafeInteger(submitQuantity) || submitQuantity <= 0) {
      setNoticeTone("error");
      setNotice(side === "buy" ? "Сейчас нет заявок на продажу в выбранном диапазоне цены." : "Сейчас нет заявок на покупку в выбранном диапазоне цены.");
      return;
    }
    if (exceedsPilotLimit) {
      setNoticeTone("error");
      setNotice(`Пилотный лимит одной заявки — ${MAX_USER_ORDER_VUSD} VUSD. Уменьшите сумму или количество контрактов.`);
      return;
    }
    if (!liveMode) {
      setNoticeTone("neutral");
      setNotice(`Демонстрация: заявка не отправлена. В live-режиме ${mode === "quick" ? "IOC-заявка" : "лимитная заявка"} будет подтверждена сервером.`);
      return;
    }
    if (!guidPattern.test(marketId) || !guidPattern.test(outcome.id)) {
      setNoticeTone("error");
      setNotice("Рынок ещё не связан с торговым идентификатором backend.");
      return;
    }

    const orderTimeInForce = mode === "quick" ? "IOC" : timeInForce;
    const fingerprint = [marketId, outcome.id, side, orderTimeInForce, Math.round(submitPrice * 10_000), submitQuantity].join(":");
    const clientOrderId = retryIntentRef.current?.fingerprint === fingerprint
      ? retryIntentRef.current.clientOrderId
      : crypto.randomUUID();
    retryIntentRef.current = { fingerprint, clientOrderId };
    pendingRef.current = true;
    setPending(true);
    try {
      const result = await placeOrder({
        marketId,
        outcomeId: outcome.id,
        side,
        timeInForce: orderTimeInForce,
        priceVusd: submitPrice,
        quantity: submitQuantity,
        clientOrderId,
      });
      retryIntentRef.current = null;
      setNoticeTone(result.filledQuantity > 0 ? "success" : "neutral");
      if (result.filledQuantity === 0) {
        setNotice(mode === "quick"
          ? "Сделка не состоялась: подходящей встречной цены не было. Резерв полностью освобождён."
          : `Заявка принята, сделок пока 0. В книге ожидает ${result.remainingQuantity} контрактов.`);
      } else if (result.remainingQuantity > 0) {
        setNotice(mode === "quick"
          ? `Сделка исполнена частично: ${result.filledQuantity} контрактов. Неиспользованный резерв освобождён.`
          : `Состоялась сделка на ${result.filledQuantity} контрактов; ещё ${result.remainingQuantity} остаётся в заявке.`);
      } else {
        setNotice(`Сделка подтверждена: исполнено ${result.filledQuantity} контрактов.`);
      }
      onOrderPlaced();
    } catch (error) {
      setNoticeTone("error");
      if (error instanceof BrowserApiError && error.status === 401) {
        retryIntentRef.current = null;
        setNotice("Для размещения заявки нужно войти в аккаунт.");
        router.push("/login");
      } else if (error instanceof BrowserApiError) {
        if (error.status >= 400 && error.status < 500) retryIntentRef.current = null;
        setNotice(error.message);
      } else {
        setNotice("Статус заявки не удалось подтвердить. Проверьте портфель или повторите ту же заявку: будет использован прежний идентификатор, поэтому дубликат не создастся.");
      }
    } finally {
      pendingRef.current = false;
      setPending(false);
    }
  }

  return (
    <aside className="ticket" aria-labelledby="ticket-title">
      <div className="ticket-heading">
        <div><span className="section-kicker">Торговля исходом</span><h2 id="ticket-title">{outcome.shortLabel}</h2></div>
        <span className="ticket-probability" style={{ color: outcome.color }}>{outcome.probability}%</span>
      </div>

      <div className="ticket-mode-switch" role="group" aria-label="Режим заявки">
        <button type="button" aria-pressed={mode === "quick"} className={mode === "quick" ? "active" : undefined} onClick={() => chooseMode("quick")}><Zap size={15} /> По текущей цене</button>
        <button type="button" aria-pressed={mode === "limit"} className={mode === "limit" ? "active" : undefined} onClick={() => chooseMode("limit")}>Лимитная</button>
      </div>

      <div className="side-switch" role="group" aria-label="Направление заявки">
        <button type="button" className={side === "buy" ? "active buy" : undefined} aria-pressed={side === "buy"} onClick={() => chooseSide("buy")}>Купить</button>
        <button type="button" className={side === "sell" ? "active sell" : undefined} aria-pressed={side === "sell"} onClick={() => chooseSide("sell")}>Продать</button>
      </div>

      {mode === "quick" ? (
        <>
          <div className="best-quote-card">
            <span>{side === "buy" ? "Лучшая цена продажи" : "Лучшая цена покупки"}</span>
            <strong>{immediatePrice === undefined ? "Нет доступной цены" : <>{formatContractPrice(immediatePrice)} <em>· {formatProbability(immediatePrice * 100)}</em></>}</strong>
            <small>Это исполнимая цена другого участника: прямая продажа либо совместимая покупка противоположного исхода. Это не последняя сделка на графике.</small>
          </div>
          {side === "buy" ? (
            <div className="ticket-field">
              <div className="field-label"><label htmlFor="quick-amount">Сколько использовать</label><span>VUSD</span></div>
              <div className="number-control quick-amount-control">
                <button type="button" aria-label="Уменьшить сумму" onClick={() => setAmount((value) => normalizeAmount(value - 5))}><Minus size={17} /></button>
                <input id="quick-amount" inputMode="decimal" value={amount} onChange={(event) => setAmount(normalizeAmount(Number(event.target.value.replace(",", "."))))} />
                <span>VUSD</span>
                <button type="button" aria-label="Увеличить сумму" onClick={() => setAmount((value) => normalizeAmount(value + 5))}><Plus size={17} /></button>
              </div>
              <div className="quantity-presets">{[5, 10, 15, 25].map((value) => <button key={value} type="button" onClick={() => setAmount(value)}>{value}</button>)}</div>
            </div>
          ) : (
            <QuantityField quantity={quantity} setQuantity={setQuantity} maximum={maximumQuantity} />
          )}
          <div className="tif-row">
            <span>Защита цены <button type="button" className="info-button" title="Заявка не исполнится хуже указанной максимальной или минимальной цены." aria-label="Что такое защита цены"><Info size={14} /></button></span>
            <div className="select-wrap">
              <select value={guard} aria-label="Допустимое отклонение цены" onChange={(event) => setGuard(Number(event.target.value))}>
                <option value={0}>без отклонения</option>
                <option value={0.01}>±0,01 VUSD</option>
                <option value={0.02}>±0,02 VUSD</option>
                <option value={0.05}>±0,05 VUSD</option>
              </select>
              <ChevronDown size={15} aria-hidden="true" />
            </div>
          </div>
        </>
      ) : (
        <>
          <div className="ticket-field">
            <div className="field-label"><label htmlFor="order-price">Лимитная цена</label><span>{side === "buy" ? "не выше" : "не ниже"}</span></div>
            <div className="number-control">
              <button type="button" aria-label="Уменьшить цену" onClick={() => setLimitPrice((value) => Math.max(0.01, Number((value - 0.01).toFixed(2))))}><Minus size={17} /></button>
              <input id="order-price" inputMode="decimal" value={limitPrice.toFixed(2)} onChange={(event) => setLimitPrice(Math.round(Math.min(0.99, Math.max(0.01, Number(event.target.value.replace(",", ".")) || 0.01)) * 100) / 100)} />
              <span>VUSD</span>
              <button type="button" aria-label="Увеличить цену" onClick={() => setLimitPrice((value) => Math.min(0.99, Number((value + 0.01).toFixed(2))))}><Plus size={17} /></button>
            </div>
          </div>
          <QuantityField quantity={quantity} setQuantity={setQuantity} maximum={maximumQuantity} />
          <div className="tif-row">
            <span>Срок заявки <button type="button" className="info-button" title="«До отмены» может ждать встречную сторону; IOC снимет весь неисполненный остаток сразу." aria-label="Подробнее о сроке заявки"><Info size={14} /></button></span>
            <div className="select-wrap">
              <select value={timeInForce} aria-label="Срок действия заявки" onChange={(event) => setTimeInForce(event.target.value as OrderTimeInForce)}>
                <option value="GTC">До отмены</option>
                <option value="IOC">Сразу или отменить</option>
              </select>
              <ChevronDown size={15} aria-hidden="true" />
            </div>
          </div>
        </>
      )}

      <div className="ticket-summary">
        <div><span>Запрошено контрактов</span><strong>{submitQuantity || "—"}</strong></div>
        <div><span>{mode === "quick" ? "Ожидаемое исполнение" : "Исполнится сразу по текущей книге"}</span><strong>{execution.filledQuantity} из {submitQuantity || 0}</strong></div>
        {execution.averagePrice !== null && <div><span>Средняя цена ожидаемых сделок</span><strong>{formatContractPrice(execution.averagePrice)}</strong></div>}
        {side === "buy" ? <>
          <div><span>Оценка фактического списания</span><strong>{formatPoints(execution.gross)}</strong></div>
          <div><span>Максимальный резерв</span><strong>{formatPoints(maximumCost)}</strong></div>
          <div><span>{mode === "quick" ? "Выплата по ожидаемому исполнению" : "Максимальная выплата при полном исполнении"}</span><strong>{formatPoints(payout)}</strong></div>
        </> : <>
          <div><span>Оценка поступления</span><strong>{formatPoints(execution.gross)}</strong></div>
          <div><span>Минимальная цена контракта</span><strong>{submitPrice === undefined ? "—" : formatContractPrice(submitPrice)}</strong></div>
        </>}
        <div><span>Максимальная комиссия</span><strong>0 VUSD</strong></div>
      </div>

      {exceedsPilotLimit && <p className="ticket-limit-warning" role="alert">Стоимость заявки выше пилотного лимита {MAX_USER_ORDER_VUSD} VUSD.</p>}

      <button type="button" className={`button ticket-submit ${side}`} onClick={() => void submitOrder()} disabled={pending || submitPrice === undefined || submitQuantity <= 0 || exceedsPilotLimit}>
        {side === "buy" ? <ArrowUp size={18} /> : <ArrowDown size={18} />}
        {pending ? "Ждём подтверждение…" : mode === "quick" ? side === "buy" ? "Купить по доступной цене" : "Продать по доступной цене" : side === "buy" ? "Разместить заявку на покупку" : "Разместить заявку на продажу"}
      </button>
      <p className="ticket-balance">{liveMode ? "Баланс и позиция проверяются сервером" : "Локальная демонстрация без списаний"}<button type="button" aria-label="Обновить данные" onClick={() => router.refresh()}><RotateCcw size={13} /></button></p>
      <p className="ticket-note"><Check size={14} /> VUSD · Virtual balance · No cash value</p>
      <p className="ticket-order-warning">Принятая заявка ещё не означает сделку. Сделкой считается только подтверждённое исполнение.</p>
      {notice && <div className={`ticket-toast ${noticeTone}`} role="status">{notice}</div>}
    </aside>
  );
}

function QuantityField({ quantity, setQuantity, maximum }: { quantity: number; setQuantity: (value: number | ((current: number) => number)) => void; maximum: number }) {
  const presets = [...new Set([5, 10, 25, maximum].filter((value) => value <= maximum))].sort((left, right) => left - right);
  return (
    <div className="ticket-field">
      <div className="field-label"><label htmlFor="order-quantity">Контрактов</label><span>целое количество</span></div>
      <div className="number-control quantity-control">
        <button type="button" aria-label="Уменьшить количество" onClick={() => setQuantity((value) => normalizeQuantity(value - 10, maximum))}><Minus size={17} /></button>
        <input id="order-quantity" inputMode="numeric" value={quantity} onChange={(event) => setQuantity(normalizeQuantity(Number(event.target.value), maximum))} />
        <button type="button" aria-label="Увеличить количество" onClick={() => setQuantity((value) => normalizeQuantity(value + 10, maximum))}><Plus size={17} /></button>
      </div>
      <div className="quantity-presets">{presets.map((value) => <button key={value} type="button" onClick={() => setQuantity(value)}>{value}</button>)}</div>
      <small className="field-help">Максимум при этой цене: {maximum} контрактов · не более {MAX_USER_ORDER_VUSD} VUSD на заявку.</small>
    </div>
  );
}

export function MarketWorkspace({ market, liveMode = false }: { market: MarketDetail; liveMode?: boolean }) {
  const [outcomeId, setOutcomeId] = useState(market.outcomes[0].id);
  const referenceSymbol = market.kind === "price_direction"
    && market.reference?.provider.toLocaleLowerCase("en") === "binance"
    && (market.reference.symbol === "BTC-USDT" || market.reference.symbol === "ETH-USDT")
    ? market.reference.symbol
    : null;
  const [chartView, setChartView] = useState<"reference" | "contract">(referenceSymbol ? "reference" : "contract");
  const [now, setNow] = useState<number | null>(null);
  const realtime = useMarketRealtime({
    enabled: liveMode && market.status === "open" && guidPattern.test(market.id),
    marketId: market.id,
    initialOrderBooks: market.orderBooks,
    initialRecentTrades: market.recentTrades,
  });

  useEffect(() => {
    const update = () => setNow(Date.now());
    update();
    const timer = window.setInterval(update, 1_000);
    return () => window.clearInterval(timer);
  }, []);

  const liveOutcomes = useMemo(() => market.outcomes.map((item) => {
    const book = realtime.orderBooks[item.id] ?? { bids: [], asks: [] };
    const lastTrade = realtime.recentTrades.find((trade) => !trade.outcomeId || trade.outcomeId === item.id);
    const bid = book.bids[0]?.price;
    const ask = book.asks[0]?.price;
    const quote = lastTrade?.price ?? (bid !== undefined && ask !== undefined ? (bid + ask) / 2 : ask ?? bid);
    return quote === undefined ? item : { ...item, probability: Math.max(1, Math.min(99, Math.round(quote * 100))) };
  }), [market.outcomes, realtime.orderBooks, realtime.recentTrades]);
  const outcome = liveOutcomes.find((item) => item.id === outcomeId) ?? liveOutcomes[0];
  const tradeable = market.status === "open" && (now === null || now < Date.parse(market.closesAt));
  const visibleMarket: MarketDetail = { ...market, outcomes: liveOutcomes, orderBooks: realtime.orderBooks, recentTrades: realtime.recentTrades };
  const executableBook = executableBookForOutcome(visibleMarket, outcome.id);

  return (
    <>
      <div className="outcome-selector" role="group" aria-label="Выберите исход">
        {liveOutcomes.map((item) => (
          <button key={item.id} type="button" aria-pressed={item.id === outcomeId} className={item.id === outcomeId ? "active" : undefined} onClick={() => setOutcomeId(item.id)}>
            <span className="outcome-selector-label"><i style={{ background: item.color }} />{item.label}</span>
            <strong>{item.probability}% <small>· {formatContractPrice(item.probability / 100)}</small></strong>
            {item.change24h === null ? <em>история · —</em> : <em className={item.change24h >= 0 ? "positive" : "negative"}>{item.change24h > 0 ? "+" : ""}{item.change24h.toFixed(1)} п.п.</em>}
          </button>
        ))}
      </div>

      <div className="market-trading-layout">
        <div className="market-data-column">
          <div className="market-chart-stack">
            {referenceSymbol && <div className="chart-view-switch" role="group" aria-label="Вид ценового графика">
              <span>График рынка</span>
              <div>
                <button type="button" className={chartView === "reference" ? "active" : undefined} aria-pressed={chartView === "reference"} onClick={() => setChartView("reference")}>Базовый актив · {referenceSymbol.replace("-", "/")}</button>
                <button type="button" className={chartView === "contract" ? "active" : undefined} aria-pressed={chartView === "contract"} onClick={() => setChartView("contract")}>Контракт · {outcome.shortLabel}</button>
              </div>
            </div>}
            {chartView === "reference" && referenceSymbol
              ? <ReferencePriceChart symbol={referenceSymbol} observationEndsAt={market.observationEndsAt} />
              : <ProbabilityChart marketId={market.id} outcome={outcome} mockHistory={market.priceHistory[outcome.id] ?? []} liveMode={liveMode} lastTradeSequence={realtime.lastTradeSequence} historyRefreshRevision={realtime.historyRefreshRevision} />}
          </div>
          <OrderBook market={visibleMarket} outcomeId={outcome.id} connectionState={realtime.connectionState} lastSequence={realtime.lastSequence} />
        </div>
        {tradeable ? <OrderTicket key={outcome.id} outcome={outcome} marketId={market.id} book={executableBook} liveMode={liveMode} onOrderPlaced={realtime.refreshOrderBook} /> : <TradingUnavailable status={market.status} opensAt={market.opensAt} expired={market.status === "open"} />}
      </div>
    </>
  );
}

const unavailableTradingCopy: Record<MarketStatus, string> = {
  draft: "Рынок ещё находится в черновике.",
  scheduled: "Торги откроются по расписанию до начала наблюдаемого часа.",
  open: "Время приёма заявок уже истекло. Обновляем состояние рынка.",
  suspended: "Торги временно приостановлены. Причина должна быть зафиксирована оператором.",
  closing: "Приём новых заявок завершён; неисполненные остатки снимаются.",
  closed: "Торги завершены. Идёт наблюдение или ожидание окончательных данных Binance.",
  resolving: "Предварительный результат и доказательства проходят проверку.",
  settling: "Окно оспаривания завершено; выплаты рассчитываются.",
  settled: "Рынок рассчитан, новые заявки не принимаются.",
  cancelled: "Применён нейтральный порядок расчёта, новые заявки не принимаются.",
};

function TradingUnavailable({ status, opensAt, expired = false }: { status: MarketStatus; opensAt: string; expired?: boolean }) {
  return (
    <aside className="ticket ticket-unavailable" aria-labelledby="ticket-unavailable-title">
      <span className="section-kicker">Торговля недоступна</span>
      <h2 id="ticket-unavailable-title">{expired ? "Время торгов истекло" : "Книга только для просмотра"}</h2>
      <p>{status === "scheduled"
        ? <>Торги автоматически откроются <LocalDateTime value={opensAt} /> и завершатся до начала наблюдаемого часа.</>
        : unavailableTradingCopy[status]}</p>
      <div className="resolution-note"><Check size={18} /><span>Заявка и сделка — разные события: в позиции попадут только подтверждённые исполнения.</span></div>
    </aside>
  );
}
