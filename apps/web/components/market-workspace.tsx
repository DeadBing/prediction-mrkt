"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { useAutomaticOrderPreview } from "./use-automatic-order-preview";
import { useSitePath } from "@/components/site-link";
import { marketOutcomeHref } from "@/lib/grouped-market-copy";
import { ArrowDown, ArrowUp, Check, ChevronDown, Info, Minus, Plus, Radio, RotateCcw, Zap } from "lucide-react";
import { BrowserApiError, getAccountPositionCosts, getCsrfToken, getCurrentUser, placeOrder, type PlaceOrderInput } from "@/lib/browser-api";
import { forgetPendingOrder, readPendingOrder, savePendingOrder, type PendingOrder } from "@/lib/order-recovery";
import { formatAtomAmount, formatContractPrice, formatProbability } from "@/lib/format";
import { buyReserveAtoms, currentPositionCostAtoms, estimateFeeExecution, maximumTradingFeeAtoms, limitPriceFeeAtoms, quantityWithinBuyBudget, type PositionCostQuote } from "@/lib/trading-fees";
import { useMarketRealtime, usePrivateRealtime, type RealtimeConnectionState } from "@/lib/realtime";
import { sessionChangedEvent, subscribeSessionChanges } from "@/lib/brand";
import type { MarketDetail, MarketStatus, OrderSide, OrderTimeInForce, Outcome, TradingFeeProfile } from "@/lib/types";
import { executableBookForOutcome, type ExecutableBook, marketAcceptsOrders, quickOrderHasNoFill, initialOutcomeId as resolveInitialOutcomeId } from "@/lib/market-trading";
import { shouldShowConfirmedOutcomePresentation } from "@/lib/settled-display";
import { effectiveOrderRules, normalizeOrderPrice, orderRuleError, protectedOrderPrice, ticketNumber, type MarketOrderRules } from "@/lib/order-rules";
import { useSharedClock } from "./countdown";
import { LocalDateTime } from "./local-date-time";
import { useI18n } from "./i18n-provider";
import { ProbabilityChart } from "./probability-chart";
import { ReferencePriceChart } from "./reference-price-chart";


function OrderBook({ market, outcomeId, connectionState, lastSequence }: {
  market: MarketDetail;
  outcomeId: string;
  connectionState: RealtimeConnectionState;
  lastSequence: number;
}) {
  const { locale, localeTag, t } = useI18n();
  const realtimeLabels: Record<RealtimeConnectionState, string> = {
    disabled: t("демо-снимок", "demo snapshot"),
    connecting: t("подключение", "connecting"),
    connected: "live",
    reconnecting: t("синхронизация", "syncing"),
    disconnected: t("офлайн", "offline"),
  };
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
    <section className="book-panel" aria-label={t("Книга заявок и состоявшиеся сделки", "Order book and completed trades")}>
      <div className="panel-tabs" role="tablist" aria-label={t("Данные рынка", "Market data")}>
        <button id={bookTabId} type="button" role="tab" aria-selected={tab === "book"} aria-controls={bookPanelId} className={tab === "book" ? "active" : undefined} onClick={() => setTab("book")}>{t("Книга заявок", "Order book")}</button>
        <button id={tradesTabId} type="button" role="tab" aria-selected={tab === "trades"} aria-controls={tradesPanelId} className={tab === "trades" ? "active" : undefined} onClick={() => setTab("trades")}>{t("Состоявшиеся сделки", "Completed trades")}</button>
        <span className={`live-indicator ${connectionState}`} title={lastSequence > 0 ? t(`Последнее realtime-событие: #${lastSequence}`, `Latest realtime event: #${lastSequence}`) : t("Статус обновлений", "Update status")} role="status" aria-live="polite">
          <Radio size={13} /> {realtimeLabels[connectionState]}
        </span>
      </div>

      {tab === "book" ? (
        <div id={bookPanelId} role="tabpanel" aria-labelledby={bookTabId}>
          <div className="quote-explainer" role="note">
            <span><i className="ask-dot" />{t("Купить сейчас", "Buy now")}<strong>{bestAsk === undefined ? t("нет цены", "no price") : formatContractPrice(bestAsk, locale)}</strong></span>
            <span><i className="bid-dot" />{t("Продать сейчас", "Sell now")}<strong>{bestBid === undefined ? t("нет цены", "no price") : formatContractPrice(bestBid, locale)}</strong></span>
          </div>
          <div className="order-book">
            <div className="book-head"><span>{t("Цена, VUSD", "Price, VUSD")}</span><span>{t("Контрактов", "Contracts")}</span><span>{t("Накопительно", "Cumulative")}</span></div>
            <div className="book-side asks">
              {[...book.asks].reverse().map((level) => (
                <div className="book-row" key={`ask-${level.price}`}>
                  <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 6)}%` }} />
                  <strong title={level.includesImpliedLiquidity ? t("Исполнимо через покупку противоположного исхода и создание полного набора", "Executable through an opposite-outcome buy and complete-set creation") : t("Прямая заявка на продажу", "Direct sell order")}>
                    {formatContractPrice(level.price, locale)}{level.includesImpliedLiquidity && <small className="implied-liquidity-badge">{t("набор", "set")}</small>}
                  </strong><span>{level.quantity.toLocaleString(localeTag)}</span><span>{level.total.toLocaleString(localeTag)}</span>
                </div>
              ))}
              {!book.asks.length && <div className="trade-empty-state">{t("Заявок на продажу пока нет.", "No sell orders yet.")}</div>}
            </div>
            <div className="book-spread">
              <strong>{hasSpread ? formatContractPrice((bestBid + bestAsk) / 2, locale) : t("Нет двухсторонней цены", "No two-sided price")}</strong>
              <span>{hasSpread ? t(`спред ${formatContractPrice(bestAsk - bestBid, locale)}`, `spread ${formatContractPrice(bestAsk - bestBid, locale)}`) : t("ждём встречные заявки участников", "waiting for matching participant orders")}</span>
            </div>
            <div className="book-side bids">
              {book.bids.map((level) => (
                <div className="book-row" key={`bid-${level.price}`}>
                  <span className="depth-fill" style={{ width: `${Math.min(100, level.total / 6)}%` }} />
                  <strong>{formatContractPrice(level.price, locale)}</strong><span>{level.quantity.toLocaleString(localeTag)}</span><span>{level.total.toLocaleString(localeTag)}</span>
                </div>
              ))}
              {!book.bids.length && <div className="trade-empty-state">{t("Заявок на покупку пока нет.", "No buy orders yet.")}</div>}
            </div>
            <p className="implied-liquidity-note">{t("Метка «набор» означает исполнимую встречную покупку противоположного исхода. Два участника вместе вносят ровно 1 VUSD обеспечения.", "The “set” label means an executable opposite-outcome buy. Two participants jointly provide exactly 1 VUSD of collateral.")}</p>
          </div>
        </div>
      ) : (
        <div id={tradesPanelId} role="tabpanel" aria-labelledby={tradesTabId} className="trade-tape">
          <div className="book-head"><span>{t("Цена, VUSD", "Price, VUSD")}</span><span>{t("Контрактов", "Contracts")}</span><span>{t("Время", "Time")}</span></div>
          {recentTrades.map((trade) => (
            <div className="trade-row" key={trade.id}>
              <strong className={trade.side ? (trade.side === "buy" ? "positive" : "negative") : undefined}>{formatContractPrice(trade.price, locale)}</strong>
              <span>{trade.quantity}</span>
              <LocalDateTime value={trade.at} options={{ hour: "2-digit", minute: "2-digit", second: "2-digit", timeZoneName: "short" }} />
            </div>
          ))}
          {!recentTrades.length && <div className="trade-empty-state">{t("Сделок по этому исходу пока нет. Заявки в книге не считаются сделками.", "No trades for this outcome yet. Orders in the book are not trades.")}</div>}
        </div>
      )}
    </section>
  );
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
type TicketMode = "quick" | "limit";
function normalizeAmount(value: number, maximum: number): number {
  if (!Number.isFinite(value)) return 1;
  return Math.min(maximum, Math.max(0.01, Math.round(value * 100) / 100));
}

function normalizeQuantity(value: number, maximum: number): number {
  if (!Number.isSafeInteger(value)) value = Number.isFinite(value) ? Math.floor(value) : 1;
  return Math.min(Math.max(1, maximum), Math.max(1, value));
}

function OutcomeSwitch({ outcomes, selectedOutcomeId, onSelectOutcome }: {
  outcomes: Outcome[];
  selectedOutcomeId: string;
  onSelectOutcome: (outcomeId: string) => void;
}) {
  const { localeTag, t } = useI18n();
  return (
    <div className="outcome-switch" role="group" aria-label={t("Выберите исход", "Choose an outcome")}>
      {outcomes.map((item) => (
        <button key={item.id} type="button" aria-pressed={item.id === selectedOutcomeId} className={item.id === selectedOutcomeId ? "active" : undefined} onClick={() => onSelectOutcome(item.id)}>
          <span>{item.label}</span>
          <strong>{item.probability.toLocaleString(localeTag)}%</strong>
        </button>
      ))}
    </div>
  );
}

function OrderTicket({ outcome, marketId, book, tradingFees, marketRules, smartMmQuote, bookSequence, liveMode, unavailable, onOrderPlaced, outcomes, selectedOutcomeId, onSelectOutcome }: {
  outcome: Outcome;
  marketId: string;
  book: MarketDetail["orderBooks"][string];
  tradingFees: TradingFeeProfile | null;
  marketRules: MarketOrderRules;
  bookSequence: number | null;
  smartMmQuote?: MarketDetail["smartMmQuote"];
  unavailable: { status: MarketStatus; opensAt: string; expired: boolean } | null;
  liveMode: boolean;
  onOrderPlaced: () => void;
  outcomes: Outcome[];
  selectedOutcomeId: string;
  onSelectOutcome: (outcomeId: string) => void;
}) {
  const { locale, t } = useI18n();
  const router = useRouter();
  const sitePath = useSitePath();
  const loginPath = (selection: string) => sitePath(`/login?returnUrl=${encodeURIComponent(sitePath(marketOutcomeHref(marketId, selection)))}`);
  const rules = effectiveOrderRules(marketRules);
  const simpleFee = tradingFees?.feeModel === "ExecutedNotional";
  const maximumOrderVusd = rules.maximumOrderAtoms / 10_000;
  const priceDecimals = rules.priceTickAtoms % 100 === 0 ? 2 : rules.priceTickAtoms % 10 === 0 ? 3 : 4;
  const tick = rules.priceTickAtoms / 10_000;
  const [mode, setMode] = useState<TicketMode>(rules.tradingMode === "Automatic" || !book.asks.length ? "limit" : "quick");
  const [side, setSide] = useState<OrderSide>("buy");
  const [priceText, setPriceText] = useState(() => normalizeOrderPrice(book.asks[0]?.price ?? outcome.probability / 100, rules.priceTickAtoms).toFixed(priceDecimals));
  const [quantityText, setQuantityText] = useState("25");
  const [amountText, setAmountText] = useState("25");
  const limitPrice = ticketNumber(priceText, 4);
  const quantity = ticketNumber(quantityText, 0);
  const amount = ticketNumber(amountText, 4);
  const setLimitPrice = (value: number) => setPriceText(normalizeOrderPrice(value, rules.priceTickAtoms).toFixed(priceDecimals));
  const [guard, setGuard] = useState(0.02);
  const [timeInForce, setTimeInForce] = useState<OrderTimeInForce>("GTC");
  const [notice, setNotice] = useState("");
  const [noticeTone, setNoticeTone] = useState<"success" | "error" | "neutral">("neutral");
  const [pending, setPending] = useState(false);
  const [positionCost, setPositionCost] = useState<PositionCostQuote | null>(null);
  const [positionRevision, setPositionRevision] = useState(0);
  const refreshPositionCost = useCallback(() => {
    setPositionCost(null);
    setPositionRevision((revision) => revision + 1);
  }, []);
  usePrivateRealtime(liveMode && !unavailable && side === "sell", refreshPositionCost);
  const pendingRef = useRef(false);
  const [retryIntent, setRetryIntent] = useState<PendingOrder | null>(null);
  useEffect(() => {
    if (!liveMode) return;
    let generation = 0;
    function restoreIntent() {
      const current = ++generation;
      void getCurrentUser().then(user => {
        if (current === generation && !pendingRef.current) setRetryIntent(readPendingOrder(user.walletId, marketId));
      }).catch(() => {
        if (current === generation && !pendingRef.current) setRetryIntent(null);
      });
    }
    restoreIntent();
    const unsubscribe = subscribeSessionChanges(restoreIntent, true);
    return () => { generation++; unsubscribe(); };
  }, [marketId, liveMode]);
  const bestAsk = book.asks[0]?.price;
  const bestBid = book.bids[0]?.price;
  const smartPriceAtoms = smartMmQuote?.yesOutcomeId === outcome.id ? smartMmQuote.yesMarginalPriceAtoms :
    smartMmQuote?.noOutcomeId === outcome.id ? smartMmQuote.noMarginalPriceAtoms : undefined;
  const bookPrice = side === "buy" ? bestAsk : bestBid;
  const smartAnchor = bookPrice === undefined && rules.tradingMode === "Automatic" && smartPriceAtoms !== undefined;
  const immediatePrice = bookPrice ??
    (rules.tradingMode === "Automatic" && smartPriceAtoms !== undefined ? smartPriceAtoms / 10_000 : undefined);
  const guardedPrice = immediatePrice === undefined
    ? undefined
    : rules.tradingMode === "Automatic"
    ? protectedOrderPrice(Math.round(immediatePrice * 10_000), Math.round(guard * 10_000), rules.priceTickAtoms, side)
    : normalizeOrderPrice(side === "buy" ? Math.min(0.99, immediatePrice + guard) : Math.max(0.01, immediatePrice - guard), rules.priceTickAtoms);
  const quickQuantity = side === "buy" && amount <= maximumOrderVusd && guardedPrice && tradingFees
    ? quantityWithinBuyBudget(Math.round(amount * 10_000), Math.round(guardedPrice * 10_000), tradingFees)
    : side === "buy" ? 0 : quantity;
  const submitPrice = mode === "quick" ? guardedPrice : limitPrice;
  const submitQuantity = mode === "quick" ? quickQuantity : quantity;
  const maximumQuantity = !submitPrice ? 1 : Math.max(1, Math.floor(maximumOrderVusd / submitPrice));
  const submitPriceAtoms = submitPrice === undefined ? undefined : Math.round(submitPrice * 10_000);
  const ruleError = orderRuleError(submitPriceAtoms, submitQuantity, rules);
  const automaticPreview = rules.tradingMode === "Automatic" && liveMode && !unavailable;
  const tif = mode === "quick" ? "IOC" : timeInForce;
  const profileId = tradingFees?.profileId;
  const revision = tradingFees?.revision;
  const previewInput: PlaceOrderInput | null = automaticPreview && !retryIntent && !ruleError && submitPrice !== undefined && submitQuantity > 0 && profileId
    ? { marketId, outcomeId: outcome.id, side, timeInForce: tif, priceVusd: submitPrice, quantity: submitQuantity,
        expectedFeeProfileId: profileId, expectedFeeProfileRevision: revision } : null;
  const preview = useAutomaticOrderPreview(previewInput, [bookSequence, smartMmQuote?.updatedAt, positionRevision].join("/"));
  const estimate = preview?.estimate;
  useEffect(() => {
    if (preview?.code === "trading_fee_profile_changed") router.refresh();
  }, [preview?.code, router]);
  const execution = automaticPreview
    ? { filledQuantity: estimate?.filledQuantity ?? 0, grossAtoms: estimate?.grossAtoms ?? 0, feeAtoms: estimate?.feeAtoms ?? 0,
        averagePrice: estimate?.filledQuantity ? estimate.grossAtoms / estimate.filledQuantity / 10_000 : null }
    : estimateFeeExecution(side === "buy" ? book.asks : book.bids, side, submitPriceAtoms, submitQuantity, tradingFees, tif);
  const maximumFee = tradingFees && submitPriceAtoms !== undefined ? maximumTradingFeeAtoms(submitQuantity, submitPriceAtoms, side, tradingFees) : 0;
  const maximumCost = tradingFees && submitPriceAtoms !== undefined ? buyReserveAtoms(submitQuantity, submitPriceAtoms, tradingFees) : 0;
  const showEstimate = mode === "quick" || automaticPreview || tif !== "GTC";
  const displayedQuantity = showEstimate ? execution.filledQuantity : submitQuantity;
  const orderValueAtoms = showEstimate ? execution.grossAtoms : (submitPriceAtoms ?? 0) * submitQuantity;
  const displayedFeeAtoms = showEstimate ? execution.feeAtoms : tradingFees && submitPriceAtoms !== undefined && !ruleError
    ? limitPriceFeeAtoms(submitQuantity, submitPriceAtoms, tradingFees) : 0;
  const totalAtoms = orderValueAtoms + (side === "buy" ? displayedFeeAtoms : -displayedFeeAtoms);
  const payoutAtoms = side === "buy" ? displayedQuantity * 10_000 : 0;
  const estimateReady = !automaticPreview || !!estimate;
  const openingCostAtoms = currentPositionCostAtoms(positionCost, outcome.id, mode, positionRevision, displayedQuantity);
  const profitAtoms = side === "buy" ? payoutAtoms - totalAtoms : openingCostAtoms === null ? null : totalAtoms - openingCostAtoms;
  const restingBuyQuantity = automaticPreview && tif === "GTC" && side === "buy" && estimate ? submitQuantity - estimate.filledQuantity : 0;
  const restingBuyCost = restingBuyQuantity > 0 && tradingFees && submitPriceAtoms !== undefined
    ? buyReserveAtoms(restingBuyQuantity, submitPriceAtoms, tradingFees) : 0;
  const restingWinProfit = restingBuyQuantity * 10_000 - restingBuyCost;
  const potentialPayout = payoutAtoms + restingBuyQuantity * 10_000;
  const potentialProfit = profitAtoms === null ? null : profitAtoms + restingWinProfit;

  useEffect(() => {
    if (!liveMode || side !== "sell") return;
    const controller = new AbortController();
    void getAccountPositionCosts(controller.signal).then((positions) => {
      const position = positions.find((position) => position.outcomeId === outcome.id);
      if (!controller.signal.aborted) setPositionCost(position ? { ...position, mode, revision: positionRevision } : null);
    }).catch(() => {
      if (!controller.signal.aborted) setPositionCost(null);
    });
    window.addEventListener("focus", refreshPositionCost);
    window.addEventListener("online", refreshPositionCost);
    window.addEventListener(sessionChangedEvent, refreshPositionCost);
    return () => {
      controller.abort();
      window.removeEventListener("focus", refreshPositionCost);
      window.removeEventListener("online", refreshPositionCost);
      window.removeEventListener(sessionChangedEvent, refreshPositionCost);
    };
  }, [liveMode, side, outcome.id, mode, positionRevision, refreshPositionCost]);

  function chooseMode(nextMode: TicketMode) {
    if (nextMode !== mode) refreshPositionCost();
    setMode(nextMode);
    if (nextMode === "limit" && immediatePrice !== undefined) setLimitPrice(normalizeOrderPrice(immediatePrice, rules.priceTickAtoms));
  }

  function chooseSide(nextSide: OrderSide) {
    if (nextSide !== side) refreshPositionCost();
    setSide(nextSide);
    const nextPrice = nextSide === "buy" ? bestAsk : bestBid;
    if (mode === "limit" && nextPrice !== undefined) setLimitPrice(normalizeOrderPrice(nextPrice, rules.priceTickAtoms));
  }

  async function submitOrder() {
    if (pendingRef.current || unavailable) return;
    setNotice("");
    if (!tradingFees) {
      setNoticeTone("error");
      setNotice(t("Не удалось получить ставки комиссии. Обновите данные перед подтверждением.", "Fee rates are unavailable. Refresh the data before confirming."));
      return;
    }
    if (submitPrice === undefined || !Number.isSafeInteger(submitQuantity) || submitQuantity <= 0) {
      setNoticeTone("error");
      setNotice(side === "buy" ? t("Сейчас нет заявок на продажу в выбранном диапазоне цены.", "There are no sell orders in the selected price range.") : t("Сейчас нет заявок на покупку в выбранном диапазоне цены.", "There are no buy orders in the selected price range."));
      return;
    }
    if (ruleError) {
      setNoticeTone("error");
      setNotice(t(`Допустимая стоимость заявки: ${rules.minimumOrderAtoms / 10_000}–${maximumOrderVusd} VUSD; шаг цены ${tick} VUSD.`, `Order value must be ${rules.minimumOrderAtoms / 10_000}–${maximumOrderVusd} VUSD; price tick ${tick} VUSD.`));
      return;
    }
    if (automaticPreview && !estimate) return;
    if (mode === "quick" && quickOrderHasNoFill(execution.filledQuantity, submitQuantity)) {
      setNoticeTone("error");
      setNotice(side === "buy" ? t("Сейчас нет заявок на продажу в выбранном диапазоне цены.", "There are no sell orders in the selected price range.") : t("Сейчас нет заявок на покупку в выбранном диапазоне цены.", "There are no buy orders in the selected price range."));
      return;
    }
    if (!liveMode) {
      setNoticeTone("neutral");
      setNotice(t(`Демонстрация: заявка не отправлена. В live-режиме ${mode === "quick" ? "IOC-заявка" : "лимитная заявка"} будет подтверждена сервером.`, `Demo: no order was sent. In live mode, the ${mode === "quick" ? "IOC order" : "limit order"} would be confirmed by the server.`));
      return;
    }
    if (!guidPattern.test(marketId) || !guidPattern.test(outcome.id)) {
      setNoticeTone("error");
      setNotice(t("Рынок ещё не связан с торговым идентификатором backend.", "This market is not linked to a backend trading identifier yet."));
      return;
    }

    await sendOrder({ marketId, outcomeId: outcome.id, side, timeInForce: tif,
      priceVusd: submitPrice, quantity: submitQuantity, expectedFeeProfileId: tradingFees.profileId,
      expectedFeeProfileRevision: tradingFees.revision });
  }

  async function sendOrder(input: PlaceOrderInput) {
    if (pendingRef.current) return;
    pendingRef.current = true;
    setPending(true);
    let command: PendingOrder | null = null;
    try {
      // Obtain the identity-bound token before reading the wallet. A subsequent
      // account switch cannot submit this wallet's command with the new identity.
      const csrf = await getCsrfToken();
      const { walletId } = await getCurrentUser();
      const saved = readPendingOrder(walletId, marketId);
      if (saved?.clientOrderId !== input.clientOrderId) {
        setRetryIntent(saved);
        return;
      }
      command = saved ?? { ...input, walletId, clientOrderId: crypto.randomUUID() };
      savePendingOrder(command);
      const result = await placeOrder(command, csrf);
      if (!result?.orderId) throw new Error("Missing order receipt");
      forgetPendingOrder(command);
      setRetryIntent(null);
      setNoticeTone(result.filledQuantity > 0 ? "success" : "neutral");
      if (result.selfTradePrevented) {
        setNotice(t(`Совпадение с собственной заявкой остановило исполнение. Исполнено контрактов: ${result.filledQuantity}. Остаток снят.`, `Self-trade prevention stopped execution. Contracts filled: ${result.filledQuantity}. The remainder was cancelled.`));
      } else if (result.filledQuantity === 0) {
        setNotice(result.status === "Cancelled" || result.status === "Expired"
          ? t("Сделка не состоялась: подходящей встречной цены не было. Резерв полностью освобождён.", "No trade occurred because no matching price was available. The reserve was fully released.")
          : t(`Заявка принята, сделок пока 0. В книге ожидает ${result.remainingQuantity} контрактов.`, `Order accepted with 0 trades so far. ${result.remainingQuantity} contracts are resting in the book.`));
      } else if (result.remainingQuantity > 0) {
        setNotice(result.status === "Cancelled" || result.status === "Expired"
          ? t(`Сделка исполнена частично: ${result.filledQuantity} контрактов. Неиспользованный резерв освобождён.`, `Trade partially filled: ${result.filledQuantity} contracts. Unused reserve was released.`)
          : t(`Состоялась сделка на ${result.filledQuantity} контрактов; ещё ${result.remainingQuantity} остаётся в заявке.`, `${result.filledQuantity} contracts traded; ${result.remainingQuantity} remain in the order.`));
      } else {
        setNotice(t(`Сделка подтверждена: исполнено ${result.filledQuantity} контрактов.`, `Trade confirmed: ${result.filledQuantity} contracts filled.`));
      }
      window.dispatchEvent(new Event(sessionChangedEvent));
      onOrderPlaced();
      if (rules.tradingMode === "Automatic") router.refresh();
      refreshPositionCost();
    } catch (error) {
      setNoticeTone("error");
      const rejected = error instanceof BrowserApiError && error.status >= 400 && error.status < 500 && error.status !== 408;
      if (command && rejected && !input.clientOrderId) {
        forgetPendingOrder(command);
        setRetryIntent(null);
      } else if (command) setRetryIntent(command);
      if (error instanceof BrowserApiError && error.status === 401) {
        setNotice(t("Для размещения заявки нужно войти в аккаунт.", "Sign in to place an order."));
        router.push(loginPath(input.outcomeId));
      } else if (error instanceof BrowserApiError) {
        setNotice(error.message);
        if (error.code === "trading_fee_profile_changed") router.refresh();
      } else {
        setNotice(command ? "" : t("Не удалось получить данные сессии. Попробуйте ещё раз.", "Could not load your session. Please try again."));
      }
    } finally {
      pendingRef.current = false;
      setPending(false);
    }
  }

  if (retryIntent) {
    const label = outcomes.find(item => item.id === retryIntent.outcomeId)?.shortLabel ?? retryIntent.outcomeId;
    return <aside className="ticket" aria-labelledby="ticket-title">
      <h2 id="ticket-title">{t("Статус заявки не подтверждён", "Order status could not be confirmed")}</h2>
      <p>{retryIntent.side === "buy" ? t("Покупка", "Buy") : t("Продажа", "Sell")} · {label} · {retryIntent.quantity} × {formatContractPrice(retryIntent.priceVusd, locale)} · {retryIntent.timeInForce}</p>
      <p>{t("Повтор отправит первоначальную заявку с той же ценой, количеством и идентификатором.", "Retry sends the original order with the same price, quantity and identifier.")}</p>
      <button type="button" className="button ticket-submit" disabled={pending} onClick={() => void sendOrder(retryIntent)}>
        {pending ? t("Ждём подтверждение…", "Waiting for confirmation…") : t("Повторить исходную заявку", "Retry original order")}
      </button>
      <p><a href={sitePath("/portfolio")}>{t("Проверить портфель", "Check portfolio")}</a></p>
      <button type="button" className="button" disabled={pending} onClick={() => {
        forgetPendingOrder(retryIntent);
        setRetryIntent(null);
        setNotice("");
      }}>{unavailable ? t("Закрыть уведомление", "Dismiss notice") : t("Начать отдельную заявку", "Start a separate order")}</button>
      {notice && <p role="status">{notice}</p>}
    </aside>;
  }

  if (unavailable) return <TradingUnavailable {...unavailable} outcomes={outcomes} selectedOutcomeId={selectedOutcomeId}
    onSelectOutcome={onSelectOutcome} notice={notice} />;

  return (
    <aside className="ticket" aria-labelledby="ticket-title">
      <div className="ticket-heading">
        <div><span className="section-kicker">{t("Торговля исходом", "Trade outcome")}</span><h2 id="ticket-title">{outcome.shortLabel}</h2></div>
        <span className="ticket-probability" style={{ color: outcome.color }}>{outcome.probability}%</span>
      </div>

      <div className="ticket-mode-switch" role="group" aria-label={t("Режим заявки", "Order mode")}>
        <button type="button" aria-pressed={mode === "quick"} className={mode === "quick" ? "active" : undefined} onClick={() => chooseMode("quick")}><Zap size={15} /> {t("По текущей цене", "Current price")}</button>
        <button type="button" aria-pressed={mode === "limit"} className={mode === "limit" ? "active" : undefined} onClick={() => chooseMode("limit")}>{t("Лимитная", "Limit")}</button>
      </div>

      <div className="side-switch" role="group" aria-label={t("Направление заявки", "Order side")}>
        <button type="button" className={side === "buy" ? "active buy" : undefined} aria-pressed={side === "buy"} onClick={() => chooseSide("buy")}>{t("Купить", "Buy")}</button>
        <button type="button" className={side === "sell" ? "active sell" : undefined} aria-pressed={side === "sell"} onClick={() => chooseSide("sell")}>{t("Продать", "Sell")}</button>
      </div>
      <OutcomeSwitch outcomes={outcomes} selectedOutcomeId={selectedOutcomeId} onSelectOutcome={onSelectOutcome} />

      {mode === "quick" ? (
        <>
          <div className="best-quote-card">
            <span>{smartAnchor ? t("Ориентир Smart MM", "Smart MM indicative price") : side === "buy" ? t("Лучшая цена продажи", "Best ask") : t("Лучшая цена покупки", "Best bid")}</span>
            <strong>{immediatePrice === undefined ? t("Нет доступной цены", "No available price") : <>{formatContractPrice(immediatePrice, locale)} <em>· {formatProbability(immediatePrice * 100)}</em></>}</strong>
            <small>{smartAnchor ? t("От этой цены рассчитывается допустимое отклонение. Оценка исполнения учитывает объём заявки.", "Price protection starts from this quote. The execution estimate accounts for order size.") : t("Это исполнимая цена другого участника: прямая продажа либо совместимая покупка противоположного исхода. Это не последняя сделка на графике.", "This is an executable price from another participant: either a direct sell or a compatible buy of the opposite outcome. It is not the last trade shown on the chart.")}</small>
          </div>
          {side === "buy" ? (
            <div className="ticket-field">
              <div className="field-label"><label htmlFor="quick-amount">{t("Сколько использовать", "Amount to use")}</label><span>VUSD</span></div>
              <div className="number-control quick-amount-control">
                <button type="button" aria-label={t("Уменьшить сумму", "Decrease amount")} onClick={() => setAmountText(String(normalizeAmount(amount - 5, maximumOrderVusd)))}><Minus size={17} /></button>
                <input id="quick-amount" inputMode="decimal" value={amountText} onChange={(event) => setAmountText(event.target.value)} />
                <span>VUSD</span>
                <button type="button" aria-label={t("Увеличить сумму", "Increase amount")} onClick={() => setAmountText(String(normalizeAmount(amount + 5, maximumOrderVusd)))}><Plus size={17} /></button>
              </div>
              <div className="quantity-presets">{[5, 10, 15, 25].map((value) => <button key={value} type="button" onClick={() => setAmountText(String(value))}>{value}</button>)}</div>
            </div>
          ) : (
            <QuantityField text={quantityText} setText={setQuantityText} maximum={maximumQuantity} maximumOrderVusd={maximumOrderVusd} />
          )}
          <div className="tif-row">
            <span>{t("Защита цены", "Price protection")} <button type="button" className="info-button" title={t("Заявка не исполнится хуже указанной максимальной или минимальной цены.", "The order will not fill beyond the specified maximum or minimum price.")} aria-label={t("Что такое защита цены", "What is price protection?")}><Info size={14} /></button></span>
            <div className="select-wrap">
              <select value={guard} aria-label={t("Допустимое отклонение цены", "Allowed price deviation")} onChange={(event) => setGuard(Number(event.target.value))}>
                <option value={0}>{t("без отклонения", "no deviation")}</option>
                <option value={0.01}>{t("±0,01 VUSD", "±0.01 VUSD")}</option>
                <option value={0.02}>{t("±0,02 VUSD", "±0.02 VUSD")}</option>
                <option value={0.05}>{t("±0,05 VUSD", "±0.05 VUSD")}</option>
              </select>
              <ChevronDown size={15} aria-hidden="true" />
            </div>
          </div>
        </>
      ) : (
        <>
          <div className="ticket-field">
            <div className="field-label"><label htmlFor="order-price">{t("Лимитная цена", "Limit price")}</label><span>{side === "buy" ? t("не выше", "at most") : t("не ниже", "at least")}</span></div>
            <div className="number-control">
              <button type="button" aria-label={t("Уменьшить цену", "Decrease price")} onClick={() => setLimitPrice(limitPrice - tick)}><Minus size={17} /></button>
              <input id="order-price" inputMode="decimal" value={priceText} onChange={(event) => setPriceText(event.target.value)} />
              <span>VUSD</span>
              <button type="button" aria-label={t("Увеличить цену", "Increase price")} onClick={() => setLimitPrice(limitPrice + tick)}><Plus size={17} /></button>
            </div>
          </div>
          <QuantityField text={quantityText} setText={setQuantityText} maximum={maximumQuantity} maximumOrderVusd={maximumOrderVusd} />
          <div className="tif-row">
            <span>{t("Срок заявки", "Order duration")} <button type="button" className="info-button" title={t("«До отмены» может ждать встречную сторону; IOC снимет неисполненный остаток. FOK исполнится полностью за одну операцию или отменится без сделок.", "Good-till-cancelled may wait for a counterparty; IOC cancels the remainder. FOK fills the entire order in one operation or cancels with no trades.")} aria-label={t("Подробнее о сроке заявки", "About order duration")}><Info size={14} /></button></span>
            <div className="select-wrap">
              <select value={timeInForce} aria-label={t("Срок действия заявки", "Order time in force")} onChange={(event) => setTimeInForce(event.target.value as OrderTimeInForce)}>
                <option value="GTC">{t("До отмены", "Good till cancelled")}</option>
                <option value="IOC">{t("Сразу или отменить", "Immediate or cancel")}</option>
                {rules.tradingMode !== "ClassicMm" && <option value="FOK">{t("Полностью или отменить", "Fill or kill")}</option>}
              </select>
              <ChevronDown size={15} aria-hidden="true" />
            </div>
          </div>
        </>
      )}

      <div className="ticket-summary">
        <div><span>{t("Цена", "Price")}</span><strong>{submitPrice === undefined ? "—" : formatAtomAmount(submitPriceAtoms ?? 0, locale)}</strong></div>
        <div><span>{t("Количество контрактов", "Quantity")}</span><strong>{submitQuantity || "—"}</strong></div>
        <div><span>{showEstimate ? t("Ожидаемое исполнение", "Expected execution") : t("Исполнится сразу по текущей книге", "Immediate fill from current book")}</span><strong>{estimateReady ? execution.filledQuantity : "—"} {t("из", "of")} {submitQuantity || 0}</strong></div>
        {execution.averagePrice !== null && <div><span>{t("Средняя цена ожидаемых сделок", "Average expected trade price")}</span><strong>{formatAtomAmount(Math.round(execution.averagePrice * 10_000), locale)}</strong></div>}
        <div><span>{t("Стоимость без комиссии", "Order Value")}</span><strong>{estimateReady ? formatAtomAmount(orderValueAtoms, locale) : "—"}</strong></div>
        <div><span>{t("Торговая комиссия", "Trading Fee")} <button type="button" className="info-button" title={simpleFee
          ? t("Комиссия = стоимость исполненной части × торговая ставка. Одинакова для P2P и Smart MM, с округлением вверх до 0,0001 VUSD при каждом исполнении. Неисполненный остаток и отмена бесплатны. Ставка сохраняется при подаче заявки.", "Fee = executed order value × trading rate. The same rate applies to P2P and Smart MM, rounded up to 0.0001 VUSD per fill. Unfilled quantities and cancellation are free. The rate is saved when the order is submitted.")
          : t("Комиссия = количество × ставка × цена × (1 − цена). Taker исполняется сразу, maker сначала ждёт в книге. Только исполненные контракты облагаются комиссией, отдельно при каждом исполнении с округлением вверх до 0,0001 VUSD. Размещение, отмена и итоговая выплата бесплатны.", "Fee = quantity × rate × price × (1 − price). Taker fills immediately; maker first rests in the book. Only executed contracts incur a fee, rounded up to 0.0001 VUSD per fill. Placement, cancellation, and final settlement are free.")} aria-label={t("Как рассчитывается торговая комиссия", "How the trading fee is calculated")}><Info size={14} /></button></span><strong>{tradingFees && estimateReady ? formatAtomAmount(displayedFeeAtoms, locale) : "—"}</strong></div>
        <div><span>{side === "buy" ? t("Итоговые расходы", "Total Cost") : t("Чистое поступление", "Net Proceeds")}</span><strong>{tradingFees && estimateReady ? formatAtomAmount(totalAtoms, locale) : "—"}</strong></div>
        {side === "buy" && <div><span>{t("Максимальный резерв с комиссией", "Maximum reserve including fee")}</span><strong>{tradingFees ? formatAtomAmount(maximumCost, locale) : "—"}</strong></div>}
        {mode === "quick" && <div><span>{t("Максимальная комиссия по текущим ставкам", "Maximum fee at current rates")}</span><strong>{tradingFees ? formatAtomAmount(maximumFee, locale) : "—"}</strong></div>}
        <div><span>{t("Возможная выплата", "Potential Payout")}</span><strong>{estimateReady ? formatAtomAmount(potentialPayout, locale) : "—"}</strong></div>
        <div><span>{t("Возможная прибыль с учётом комиссий", "Potential Profit including fees")}</span><strong>{estimateReady && tradingFees && potentialProfit !== null ? formatAtomAmount(potentialProfit, locale) : "—"}</strong></div>
        {restingBuyQuantity > 0 && <div><span>{t(`Прибыль при выигрыше остатка по лимиту (контрактов: ${restingBuyQuantity})`, `Winning profit on the remainder at the limit (${restingBuyQuantity} contracts)`)}</span><strong>{formatAtomAmount(restingWinProfit, locale)}</strong></div>}
      </div>

      {automaticPreview && previewInput && !estimate && <p role="status">{preview?.loginRequired
        ? <a href={loginPath(outcome.id)}>{t("Войдите для расчёта заявки.", "Sign in for an order estimate.")}</a>
        : preview?.error || t("Рассчитываем исполнение…", "Estimating execution…")}</p>}
      {tradingFees ? <p className="ticket-order-warning">{simpleFee
        ? t(`Торговая комиссия: ${Number((tradingFees.takerFeeRate * 100).toFixed(4))}%.`, `Trading fee: ${Number((tradingFees.takerFeeRate * 100).toFixed(4))}%.`)
        : t(`Ставки: taker ${tradingFees.takerFeeRate} · maker ${tradingFees.makerFeeRate}.`, `Rates: taker ${tradingFees.takerFeeRate} · maker ${tradingFees.makerFeeRate}.`)} {automaticPreview ? t("Оценка включает P2P и Smart MM по текущим ценам и лимитам.", "Estimate includes P2P and Smart MM at current prices and limits.") : mode === "limit"
        ? simpleFee
          ? t("Расчёт для полного исполнения по лимитной цене с максимальной комиссией. Фактическая сумма зависит от цены, количества и числа исполнений. Только исполненная часть облагается комиссией.", "Calculated for a full fill at the limit price with the maximum fee. Actual prices, quantity, and number of fills determine the cost. Only executed quantities incur a fee.")
          : t("Расчёт для полного исполнения по лимитной цене; комиссия показана как максимум по текущим ставкам. Фактические цены, количество и число исполнений изменят сумму. Новые ставки применяются к будущим исполнениям ожидающей заявки.", "Calculated for a full fill at the limit price; the fee is a maximum at current rates. Actual prices, quantity, and number of fills change the amount. New rates apply to future fills of a resting order.")
        : t("Оценка по текущей книге; фактическая сумма зависит от цены, количества и числа исполнений. Указанная сумма покупки включает резерв комиссии.", "Estimated from the current book; the actual amount depends on prices, quantity, and number of fills. The buy amount includes the fee reserve.")}</p>
        : <p className="ticket-limit-warning" role="alert">{t("Ставки комиссии недоступны. Обновите данные перед подтверждением заявки.", "Fee rates are unavailable. Refresh the data before confirming the order.")}</p>}
      {rules.tradingMode === "Automatic" && <p className="ticket-order-warning">{t("Сначала проверяются заявки участников. Затем Smart MM может исполнить допустимую часть по динамической цене LMSR в пределах вашей лимитной цены и риск-лимитов. Итог зависит от доступной ликвидности при отправке.", "Participant orders are checked first. Smart MM may then fill an eligible part at the dynamic LMSR price within your limit price and risk limits. The final fill depends on liquidity at submission.")}</p>}
      {rules.tradingMode === "Automatic" && smartMmQuote && <p className="ticket-order-warning">
        <strong>{t("Ориентир Smart MM", "Smart MM indicative prices")}: </strong>
        {outcomes.find((item) => item.id === smartMmQuote.yesOutcomeId)?.shortLabel ?? t("Да", "Yes")} {formatAtomAmount(smartMmQuote.yesMarginalPriceAtoms, locale)}
        {" · "}{outcomes.find((item) => item.id === smartMmQuote.noOutcomeId)?.shortLabel ?? t("Нет", "No")} {formatAtomAmount(smartMmQuote.noMarginalPriceAtoms, locale)}.
        {" "}{t("Это текущая точка кривой LMSR, а не гарантированная цена сделки. Цена исполнения зависит от количества; доступность — от лимитов риска.", "This is the current point on the LMSR curve, not a guaranteed trade price. Execution price depends on quantity; availability depends on risk limits.")}
      </p>}
      {side === "buy" && ((profitAtoms !== null && profitAtoms < 0) || restingWinProfit < 0) && <p className="ticket-limit-warning" role="alert">{t("При указанных цене и комиссии расходы выше выплаты даже при выигрыше исхода. Проверьте итоговые расходы перед подтверждением.", "At this price and fee, costs exceed the payout even if the outcome wins. Review the total cost before confirming.")}</p>}
      <p className="ticket-order-warning">{side === "buy"
        ? t("Возможная выплата и прибыль предполагают выигрыш купленного исхода и учитывают комиссию открытия. При проигрыше выплата равна нулю.", "Potential payout and profit assume the purchased outcome wins and include the opening fee. A losing outcome pays zero.")
        : t("Проданные контракты больше не участвуют в итоговой выплате. Прибыль рассчитана от себестоимости позиции с комиссией открытия; если позиция недоступна, прибыль не показана.", "Sold contracts receive no final payout. Profit uses the position cost basis including the opening fee; it is unavailable when the position cannot be loaded.")}</p>

      {ruleError && submitPrice !== undefined && <p className="ticket-limit-warning" role="alert">{t(`Стоимость заявки: от ${rules.minimumOrderAtoms / 10_000} до ${maximumOrderVusd} VUSD. Шаг цены: ${tick} VUSD.`, `Order value: ${rules.minimumOrderAtoms / 10_000} to ${maximumOrderVusd} VUSD. Price tick: ${tick} VUSD.`)}</p>}

      <button type="button" className={`button ticket-submit ${side}`} onClick={() => void submitOrder()} disabled={pending || !tradingFees || submitPrice === undefined || submitQuantity <= 0 || ruleError !== null || (automaticPreview && !estimate) || (mode === "quick" && quickOrderHasNoFill(execution.filledQuantity, submitQuantity))}>
        {side === "buy" ? <ArrowUp size={18} /> : <ArrowDown size={18} />}
        {pending ? t("Ждём подтверждение…", "Waiting for confirmation…") : mode === "quick" ? side === "buy" ? t("Купить по доступной цене", "Buy at available price") : t("Продать по доступной цене", "Sell at available price") : side === "buy" ? t("Разместить заявку на покупку", "Place buy order") : t("Разместить заявку на продажу", "Place sell order")}
      </button>
      <p className="ticket-balance">{liveMode ? t("Баланс и позиция проверяются сервером", "Balance and position are checked by the server") : t("Локальная демонстрация без списаний", "Local demo with no debits")}<button type="button" aria-label={t("Обновить данные", "Refresh data")} onClick={() => router.refresh()}><RotateCcw size={13} /></button></p>
      <p className="ticket-note"><Check size={14} /> {t("VUSD · виртуальный баланс · без денежной стоимости", "VUSD · Virtual balance · No cash value")}</p>
      <p className="ticket-order-warning">{t("Принятая заявка ещё не означает сделку. Сделкой считается только подтверждённое исполнение.", "An accepted order is not a trade. Only confirmed execution counts as a trade.")}</p>
      {notice && <div className={`ticket-toast ${noticeTone}`} role="status">{notice}</div>}
    </aside>
  );
}

function QuantityField({ text, setText, maximum, maximumOrderVusd }: { text: string; setText: (value: string) => void; maximum: number; maximumOrderVusd: number }) {
  const { t } = useI18n();
  const quantity = ticketNumber(text, 0);
  const presets = [...new Set([5, 10, 25, maximum].filter((value) => value <= maximum))].sort((left, right) => left - right);
  return (
    <div className="ticket-field">
      <div className="field-label"><label htmlFor="order-quantity">{t("Контрактов", "Contracts")}</label><span>{t("целое количество", "whole number")}</span></div>
      <div className="number-control quantity-control">
        <button type="button" aria-label={t("Уменьшить количество", "Decrease quantity")} onClick={() => setText(String(normalizeQuantity(quantity - 10, maximum)))}><Minus size={17} /></button>
        <input id="order-quantity" inputMode="numeric" value={text} onChange={(event) => setText(event.target.value)} />
        <button type="button" aria-label={t("Увеличить количество", "Increase quantity")} onClick={() => setText(String(normalizeQuantity(quantity + 10, maximum)))}><Plus size={17} /></button>
      </div>
      <div className="quantity-presets">{presets.map((value) => <button key={value} type="button" onClick={() => setText(String(value))}>{value}</button>)}</div>
      <small className="field-help">{t(`Максимум при этой цене: ${maximum} контрактов · не более ${maximumOrderVusd} VUSD на заявку.`, `Maximum at this price: ${maximum} contracts · no more than ${maximumOrderVusd} VUSD per order.`)}</small>
    </div>
  );
}

export function MarketWorkspace({ market, liveMode = false, initialOutcomeId }: {
  market: MarketDetail;
  liveMode?: boolean;
  /** Preselects the ticket, so a link that quotes one side never opens the opposite contract. */
  initialOutcomeId?: string;
}) {
  const { t } = useI18n();
  const router = useRouter();
  const requestedOutcome = useSearchParams().get("outcome") ?? initialOutcomeId;
  const outcomeId = resolveInitialOutcomeId(market.outcomes.map((outcome) => outcome.id), requestedOutcome) ?? market.outcomes[0].id;
  function setOutcomeId(id: string) {
    const url = new URL(window.location.href);
    url.searchParams.set("outcome", id);
    window.history.replaceState(null, "", url);
  }
  const referenceProvider = market.reference?.provider.toLocaleLowerCase("en");
  const referenceSymbol = market.kind === "price_direction"
    && market.reference
    && ((referenceProvider === "binance" && (market.reference.symbol === "BTC-USDT" || market.reference.symbol === "ETH-USDT"))
      || referenceProvider === "twelvedata")
    ? market.reference.symbol
    : null;
  const realtimeReferenceSymbol = referenceProvider === "twelvedata"
    && (referenceSymbol === "EUR-USD" || referenceSymbol === "XAU-USD")
    ? referenceSymbol
    : null;
  const [chartView, setChartView] = useState<"reference" | "contract">(referenceSymbol ? "reference" : "contract");
  const now = useSharedClock();
  const realtime = useMarketRealtime({
    enabled: liveMode && market.status !== "draft" && guidPattern.test(market.id),
    marketId: market.id,
    referencePriceSymbol: realtimeReferenceSymbol,
    onMarketChange: () => router.refresh(),
    refreshOnTrade: market.tradingMode === "Automatic",
    initialOrderBooks: market.orderBooks,
    initialRecentTrades: market.recentTrades,
  });

  const liveOutcomes = useMemo(() => {
    if (shouldShowConfirmedOutcomePresentation(market.status, market.resolution)) return market.outcomes;
    return market.outcomes.map((item) => {
      const book = realtime.orderBooks[item.id] ?? { bids: [], asks: [] };
      const lastTrade = realtime.recentTrades.find((trade) => !trade.outcomeId || trade.outcomeId === item.id);
      const bid = book.bids[0]?.price;
      const ask = book.asks[0]?.price;
      const quote = lastTrade?.price ?? (bid !== undefined && ask !== undefined ? (bid + ask) / 2 : ask ?? bid);
      return quote === undefined ? item : { ...item, probability: Math.max(1, Math.min(99, Math.round(quote * 100))) };
    });
  }, [market.outcomes, market.resolution, market.status, realtime.orderBooks, realtime.recentTrades]);
  const outcome = liveOutcomes.find((item) => item.id === outcomeId) ?? liveOutcomes[0];
  const tradeable = now === null
    ? market.acceptsOrders
    : marketAcceptsOrders(market.status, market.opensAt, market.closesAt, market.tradingClosesAt, now, market.tradingEndedAt);
  const visibleMarket: MarketDetail = { ...market, outcomes: liveOutcomes, orderBooks: realtime.orderBooks, recentTrades: realtime.recentTrades };
  const executableBook = executableBookForOutcome(visibleMarket, outcome.id);

  return (
    <div className="market-trading-layout">
      <div className="market-data-column">
        <div className="market-chart-stack">
          {referenceSymbol && <div className="chart-view-switch" role="group" aria-label={t("Вид ценового графика", "Price chart view")}>
            <span>{t("График рынка", "Market chart")}</span>
            <div>
              <button type="button" className={chartView === "reference" ? "active" : undefined} aria-pressed={chartView === "reference"} onClick={() => setChartView("reference")}>{t("Базовый актив", "Underlying asset")} · {referenceSymbol.replace("-", "/")}</button>
              <button type="button" className={chartView === "contract" ? "active" : undefined} aria-pressed={chartView === "contract"} onClick={() => setChartView("contract")}>{t("Контракт", "Contract")} · {outcome.shortLabel}</button>
            </div>
          </div>}
          {chartView === "reference" && referenceSymbol
            ? <ReferencePriceChart
                key={`${market.id}:${referenceProvider}:${referenceSymbol}`}
                marketId={market.id}
                provider={market.reference?.provider}
                symbol={referenceSymbol}
                observationEndsAt={market.observationEndsAt}
                livePoint={realtime.referencePricePoint}
                liveTrace={realtime.referencePriceTrace}
                realtimeState={realtime.referenceConnectionState}
                historyRefreshRevision={realtime.historyRefreshRevision}
              />
            : <ProbabilityChart marketId={market.id} outcome={outcome} mockHistory={market.priceHistory[outcome.id] ?? []} liveMode={liveMode} lastTradeSequence={realtime.lastTradeSequence} historyRefreshRevision={realtime.historyRefreshRevision} />}
        </div>
        <OrderBook market={visibleMarket} outcomeId={outcome.id} connectionState={realtime.connectionState} lastSequence={realtime.lastSequence} />
      </div>
      <OrderTicket key={outcome.id} outcome={outcome} marketId={market.id} book={executableBook} tradingFees={market.tradingFees}
        marketRules={market} smartMmQuote={market.smartMmQuote} bookSequence={realtime.lastSequence} liveMode={liveMode}
        unavailable={tradeable ? null : { status: market.status, opensAt: market.opensAt,
          expired: market.status === "open" && (market.tradingEndedAt != null || (now ?? market.tradingAsOf ?? 0) >= Date.parse(market.opensAt)) }}
        onOrderPlaced={realtime.refreshOrderBook} outcomes={liveOutcomes} selectedOutcomeId={outcomeId} onSelectOutcome={setOutcomeId} />
    </div>
  );
}

function TradingUnavailable({ status, opensAt, expired = false, outcomes, selectedOutcomeId, onSelectOutcome, notice }: {
  status: MarketStatus;
  opensAt: string;
  expired?: boolean;
  outcomes: Outcome[];
  selectedOutcomeId: string;
  notice: string;
  onSelectOutcome: (outcomeId: string) => void;
}) {
  const { t } = useI18n();
  const unavailableTradingCopy: Record<MarketStatus, string> = {
    draft: t("Рынок ещё находится в черновике.", "The market is still a draft."),
    scheduled: t("Торги откроются в начале наблюдаемого периода.", "Trading will open when the observation period begins."),
    open: t("Приём заявок завершён. Наблюдение продолжается до конца периода.", "Order entry has ended. Observation continues until the period ends."),
    suspended: t("Торги временно приостановлены. Причина должна быть зафиксирована оператором.", "Trading is temporarily suspended. The operator must record a reason."),
    closing: t("Приём новых заявок завершён; неисполненные остатки снимаются.", "New orders are closed; unfilled remainders are being cancelled."),
    closed: t("Торги завершены. Идёт наблюдение или ожидание окончательных данных источника.", "Trading has ended. The system is observing the period or waiting for final provider data."),
    resolving: t("Предварительный результат и доказательства проходят проверку.", "The preliminary result and evidence are under review."),
    settling: t("Окно оспаривания завершено; выплаты рассчитываются.", "The review window has ended; payouts are being calculated."),
    settled: t("Рынок рассчитан, новые заявки не принимаются.", "The market is settled and no longer accepts orders."),
    cancelled: t("Применён нейтральный порядок расчёта, новые заявки не принимаются.", "Neutral settlement applies and no new orders are accepted."),
  };
  return (
    <aside className="ticket ticket-unavailable" aria-labelledby="ticket-unavailable-title">
      <span className="section-kicker">{t("Торговля недоступна", "Trading unavailable")}</span>
      <h2 id="ticket-unavailable-title">{expired ? t("Время торгов истекло", "Trading window ended") : t("Книга только для просмотра", "View-only order book")}</h2>
      <OutcomeSwitch outcomes={outcomes} selectedOutcomeId={selectedOutcomeId} onSelectOutcome={onSelectOutcome} />
      <p>{status === "scheduled" || (status === "open" && !expired)
        ? <>{t("Торги и наблюдение автоматически начнутся", "Trading and observation will begin automatically")} <LocalDateTime value={opensAt} />.</>
        : unavailableTradingCopy[status]}</p>
      {notice && <p role="status">{notice}</p>}
      <div className="resolution-note"><Check size={18} /><span>{t("Заявка и сделка — разные события: в позиции попадут только подтверждённые исполнения.", "Orders and trades are different events: only confirmed executions become positions.")}</span></div>
    </aside>
  );
}
