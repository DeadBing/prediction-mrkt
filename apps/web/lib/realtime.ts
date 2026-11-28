"use client";

import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";
import { useEffect, useRef, useState } from "react";
import { usePathname } from "next/navigation";
import { subscribeSessionChanges } from "./brand";
import { browserApiFetch, browserApiPath } from "./browser-api";
import { brandIdFromPath, whiteLabelToken } from "./white-label-path";
import { createSequenceDeduper } from "./realtime-sequence";
import {
  appendReferencePriceTick,
  parseRealtimeReferencePriceEvent,
  realtimeReferencePriceSymbol,
  type ReferencePricePoint,
  type RealtimeReferencePriceSymbol,
} from "./reference-price";
import type { MarketDetail, OrderBookLevel, RecentTrade } from "./types";

export type RealtimeConnectionState = "disabled" | "connecting" | "connected" | "reconnecting" | "disconnected";

interface RealtimeEventEnvelope {
  sequence: number;
  type: string;
  payload: unknown;
  occurredAt: string;
}

interface BackendBookLevel {
  priceAtoms: number;
  quantity: number;
  participantQuantity?: number;
}

interface BackendBookResponse {
  marketId: string;
  bookVersion?: number;
  outcomes: Array<{
    id: string;
    title: string;
    bids: BackendBookLevel[];
    asks: BackendBookLevel[];
  }>;
  recentTrades?: BackendRecentTrade[];
}

type MarketOrderBooks = MarketDetail["orderBooks"];

interface BackendRecentTrade {
  id: string;
  outcomeId: string;
  priceAtoms: number;
  quantity: number;
  createdAt: string;
}

type RealtimeRecentTrade = RecentTrade & {
  executionIndex?: number;
  matchSequence?: number;
  realtimeSequence?: number;
};

const reconnectDelays = [0, 2_000, 5_000, 10_000, 30_000];
// A stable identity keeps consumers from re-deriving a chart model while no tick has arrived.
const noReferencePriceTrace: readonly ReferencePricePoint[] = [];
const maxRecentTrades = 50;

export function useRealtimeWhiteLabel(): string {
  return whiteLabelToken(brandIdFromPath(usePathname()));
}

export function createConnection(whiteLabel: string): HubConnection {
  return new HubConnectionBuilder()
    .withUrl(`/hubs/market?whiteLabel=${encodeURIComponent(whiteLabel)}`, { withCredentials: true })
    .withAutomaticReconnect(reconnectDelays)
    .configureLogging(LogLevel.None)
    .build();
}

function mapLevels(levels: BackendBookLevel[]): OrderBookLevel[] {
  let total = 0;
  return levels.map((level) => {
    total += level.quantity;
    return {
      price: level.priceAtoms / 10_000,
      quantity: level.quantity,
      participantQuantity: level.participantQuantity ?? 0,
      total,
    };
  });
}

function mapBook(payload: BackendBookResponse): MarketOrderBooks {
  return Object.fromEntries(payload.outcomes.map((outcome) => [outcome.id, {
    bids: mapLevels(outcome.bids),
    asks: mapLevels(outcome.asks),
  }]));
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function readWireValue(record: Record<string, unknown>, camelCase: string, pascalCase: string): unknown {
  // Outbox delivery is durable: rows queued before the camelCase rollout still contain PascalCase payload keys.
  return record[camelCase] ?? record[pascalCase];
}

function validWireInteger(value: unknown, minimum = 0): value is number {
  return typeof value === "number" && Number.isSafeInteger(value) && value >= minimum;
}

function mapWireTrade(value: unknown, realtimeSequence?: number): RealtimeRecentTrade | null {
  if (!isRecord(value)) return null;
  const id = readWireValue(value, "id", "Id");
  const outcomeId = readWireValue(value, "outcomeId", "OutcomeId");
  const priceAtoms = readWireValue(value, "priceAtoms", "PriceAtoms");
  const quantity = readWireValue(value, "quantity", "Quantity");
  const createdAt = readWireValue(value, "createdAt", "CreatedAt");
  const matchSequence = readWireValue(value, "matchSequence", "MatchSequence");
  const executionIndex = readWireValue(value, "executionIndex", "ExecutionIndex");
  if (
    typeof id !== "string"
    || typeof outcomeId !== "string"
    || typeof createdAt !== "string"
    || !Number.isFinite(Date.parse(createdAt))
    || !validWireInteger(priceAtoms, 1)
    || !validWireInteger(quantity, 1)
  ) return null;

  return {
    id,
    outcomeId,
    price: priceAtoms / 10_000,
    quantity,
    at: createdAt,
    ...(validWireInteger(matchSequence) ? { matchSequence } : {}),
    ...(validWireInteger(executionIndex) ? { executionIndex } : {}),
    ...(validWireInteger(realtimeSequence) ? { realtimeSequence } : {}),
  };
}

function mapTradeEvent(payload: unknown, realtimeSequence: number, marketId: string): RealtimeRecentTrade[] {
  if (!isRecord(payload)) return [];
  const payloadMarketId = readWireValue(payload, "marketId", "MarketId");
  if (typeof payloadMarketId === "string" && payloadMarketId.toLocaleLowerCase("en") !== marketId.toLocaleLowerCase("en")) return [];
  const fills = readWireValue(payload, "fills", "Fills");
  if (!Array.isArray(fills)) return [];
  return fills
    .map((fill) => mapWireTrade(fill, realtimeSequence))
    .filter((trade): trade is RealtimeRecentTrade => trade !== null);
}

function compareRecentTrades(left: RealtimeRecentTrade, right: RealtimeRecentTrade): number {
  const timeDifference = Date.parse(right.at) - Date.parse(left.at);
  if (timeDifference !== 0) return timeDifference;
  if (left.matchSequence !== undefined && right.matchSequence !== undefined && left.matchSequence !== right.matchSequence) {
    return right.matchSequence - left.matchSequence;
  }
  if (left.executionIndex !== undefined && right.executionIndex !== undefined && left.executionIndex !== right.executionIndex) {
    return right.executionIndex - left.executionIndex;
  }
  if (left.realtimeSequence !== undefined && right.realtimeSequence !== undefined && left.realtimeSequence !== right.realtimeSequence) {
    return right.realtimeSequence - left.realtimeSequence;
  }
  return right.id.localeCompare(left.id, "en");
}

function mergeRecentTrades(current: RealtimeRecentTrade[], incoming: RealtimeRecentTrade[]): RealtimeRecentTrade[] {
  const byId = new Map(current.map((trade) => [trade.id, trade]));
  for (const trade of incoming) {
    const existing = byId.get(trade.id);
    byId.set(trade.id, existing ? { ...existing, ...trade } : trade);
  }
  return [...byId.values()].sort(compareRecentTrades).slice(0, maxRecentTrades);
}

export function useMarketRealtime({
  enabled,
  marketId,
  referencePriceSymbol,
  initialOrderBooks,
  initialRecentTrades,
  onMarketChange,
  refreshOnTrade,
}: {
  enabled: boolean;
  marketId: string;
  referencePriceSymbol?: string | null;
  initialOrderBooks: MarketOrderBooks;
  initialRecentTrades: RecentTrade[];
  onMarketChange: () => void;
  refreshOnTrade: boolean;
}) {
  const validatedReferenceSymbol = realtimeReferencePriceSymbol(referencePriceSymbol);
  const [orderBooks, setOrderBooks] = useState(initialOrderBooks);
  const [recentTrades, setRecentTrades] = useState<RealtimeRecentTrade[]>(() => mergeRecentTrades([], initialRecentTrades));
  const [referencePriceUpdate, setReferencePriceUpdate] = useState<{
    marketId: string;
    symbol: RealtimeReferencePriceSymbol;
    point: ReferencePricePoint;
    trace: readonly ReferencePricePoint[];
  } | null>(null);
  const [connectionState, setConnectionState] = useState<RealtimeConnectionState>(enabled ? "connecting" : "disabled");
  const [referenceConnectionState, setReferenceConnectionState] = useState<RealtimeConnectionState>(
    enabled && validatedReferenceSymbol ? "connecting" : "disabled",
  );
  const [lastSequence, setLastSequence] = useState(0);
  const whiteLabel = useRealtimeWhiteLabel();
  const [lastTradeSequence, setLastTradeSequence] = useState(0);
  const [historyRefreshRevision, setHistoryRefreshRevision] = useState(0);
  const onChangeRef = useRef(onMarketChange);
  useEffect(() => { onChangeRef.current = onMarketChange; }, [onMarketChange]);
  const lastBookVersionRef = useRef(-1);
  const refreshRequestRef = useRef<((delay?: number) => void) | null>(null);
  if (referencePriceUpdate !== null && (
    !enabled
    || referencePriceUpdate.marketId !== marketId
    || referencePriceUpdate.symbol !== validatedReferenceSymbol
  )) {
    setReferencePriceUpdate(null);
  }

  useEffect(() => {
    if (!enabled) return;

    const connection = createConnection(whiteLabel);
    let disposed = false;
    let refreshTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let referenceRetryTimer: ReturnType<typeof setTimeout> | undefined;
    let fetchController: AbortController | undefined;
    let retryIndex = 0;
    let referenceRetryIndex = 0;
    const acceptSequence = createSequenceDeduper();
    let refreshAgain = false;
    let pageTimer: ReturnType<typeof setTimeout> | undefined;
    function schedulePageRefresh() {
      if (pageTimer || disposed) return;
      pageTimer = setTimeout(() => {
        pageTimer = undefined;
        if (!disposed) onChangeRef.current();
      }, 250);
    }

    const refreshSnapshot = async () => {
      if (fetchController) { refreshAgain = true; return; }
      fetchController = new AbortController();
      try {
        const response = await browserApiFetch(browserApiPath(`/markets/${encodeURIComponent(marketId)}/book`), {
          credentials: "include",
          cache: "no-store",
          headers: { Accept: "application/json" },
          signal: fetchController.signal,
        });
        if (!response.ok) return;
        const payload = await response.json() as BackendBookResponse;
        if (!disposed && payload.marketId.toLocaleLowerCase("en") === marketId.toLocaleLowerCase("en")) {
          const version = payload.bookVersion;
          if (version === undefined || (Number.isSafeInteger(version) && version >= lastBookVersionRef.current)) {
            if (version !== undefined) lastBookVersionRef.current = version;
            setOrderBooks((current) => ({ ...current, ...mapBook(payload) }));
          }
          if (Array.isArray(payload.recentTrades)) {
            const snapshotTrades = payload.recentTrades
              .map((trade) => mapWireTrade(trade))
              .filter((trade): trade is RealtimeRecentTrade => trade !== null);
            setRecentTrades((current) => mergeRecentTrades(current, snapshotTrades));
          }
        }
      } catch (error) {
        if (!(error instanceof DOMException && error.name === "AbortError")) {
          // A transient REST failure must not tear down a healthy hub connection.
        }
      } finally {
        fetchController = undefined;
        if (refreshAgain && !disposed) {
          refreshAgain = false;
          scheduleRefresh();
        }
      }
    };

    const scheduleRefresh = (delay = 140) => {
      if (refreshTimer || disposed) return;
      refreshTimer = setTimeout(() => {
        refreshTimer = undefined;
        void refreshSnapshot();
      }, delay);
    };
    refreshRequestRef.current = scheduleRefresh;

    const onMarketEvent = (event: RealtimeEventEnvelope) => {
      if (disposed || !acceptSequence(event.sequence)) return;
      setLastSequence((previous) => Math.max(previous, event.sequence));
      if (event.type !== "market.book-changed" && (event.type !== "market.trades" || refreshOnTrade)) schedulePageRefresh();
      if (event.type === "market.trades") {
        setLastTradeSequence((revision) => revision + 1);
        const nextTrades = mapTradeEvent(event.payload, event.sequence, marketId);
        if (nextTrades.length > 0) setRecentTrades((current) => mergeRecentTrades(current, nextTrades));
      }
      scheduleRefresh();
    };

    const onReferencePriceEvent = (event: unknown) => {
      if (!validatedReferenceSymbol) return;
      try {
        const point = parseRealtimeReferencePriceEvent(event, validatedReferenceSymbol);
        setReferencePriceUpdate((current) => {
          const owned = current?.marketId === marketId && current.symbol === validatedReferenceSymbol;
          const trace = appendReferencePriceTick(owned ? current.trace : [], point);
          const latest = trace.at(-1);
          if (!latest) return current;
          return { marketId, symbol: validatedReferenceSymbol, point: latest, trace };
        });
      } catch {
        // Ignore malformed or mismatched public quotes at the client trust boundary.
      }
    };

    const scheduleReconnect = () => {
      if (disposed || retryTimer) return;
      const delay = reconnectDelays[Math.min(retryIndex, reconnectDelays.length - 1)];
      retryIndex += 1;
      retryTimer = setTimeout(() => {
        retryTimer = undefined;
        void startConnection();
      }, delay);
    };

    function scheduleReferenceJoin() {
      if (!validatedReferenceSymbol || disposed || referenceRetryTimer || connection.state !== HubConnectionState.Connected) return;
      setReferenceConnectionState("reconnecting");
      const delay = reconnectDelays[Math.min(referenceRetryIndex, reconnectDelays.length - 1)];
      referenceRetryIndex += 1;
      referenceRetryTimer = setTimeout(() => {
        referenceRetryTimer = undefined;
        void joinReferenceSymbol();
      }, delay);
    }

    async function joinReferenceSymbol() {
      if (!validatedReferenceSymbol || disposed) return;
      try {
        await connection.invoke("JoinReferenceSymbol", validatedReferenceSymbol);
        if (disposed) return;
        referenceRetryIndex = 0;
        setReferenceConnectionState("connected");
      } catch {
        if (!disposed) scheduleReferenceJoin();
      }
    }

    const startConnection = async () => {
      if (disposed || connection.state !== HubConnectionState.Disconnected) return;
      setConnectionState("connecting");
      if (validatedReferenceSymbol) setReferenceConnectionState("connecting");
      try {
        await connection.start();
        if (disposed) {
          await connection.stop();
          return;
        }
        await connection.invoke("JoinMarket", marketId);
        await joinReferenceSymbol();
        if (disposed) return;
        setHistoryRefreshRevision((revision) => revision + 1);
        schedulePageRefresh();
        retryIndex = 0;
        setConnectionState("connected");
        scheduleRefresh(0);
      } catch {
        if (connection.state !== HubConnectionState.Disconnected) await connection.stop();
        if (!disposed) {
          setConnectionState("disconnected");
          scheduleReconnect();
        }
      }
    };

    connection.on("marketEvent", onMarketEvent);
    if (validatedReferenceSymbol) connection.on("referencePriceEvent", onReferencePriceEvent);
    connection.onreconnecting(() => {
      if (!disposed) {
        setConnectionState("reconnecting");
        if (validatedReferenceSymbol) setReferenceConnectionState("reconnecting");
      }
    });
    connection.onreconnected(async () => {
      if (disposed) return;
      try {
        await connection.invoke("JoinMarket", marketId);
        await joinReferenceSymbol();
        if (disposed) return;
        setHistoryRefreshRevision((revision) => revision + 1);
        schedulePageRefresh();
        setConnectionState("connected");
        scheduleRefresh(0);
      } catch {
        if (connection.state !== HubConnectionState.Disconnected) await connection.stop();
        if (!disposed) {
          setConnectionState("disconnected");
          scheduleReconnect();
        }
      }
    });
    connection.onclose(() => {
      if (!disposed) {
        setConnectionState("disconnected");
        if (validatedReferenceSymbol) setReferenceConnectionState("disconnected");
        scheduleReconnect();
      }
    });

    void startConnection();

    return () => {
      disposed = true;
      if (refreshTimer) clearTimeout(refreshTimer);
      if (retryTimer) clearTimeout(retryTimer);
      if (referenceRetryTimer) clearTimeout(referenceRetryTimer);
      if (pageTimer) clearTimeout(pageTimer);
      fetchController?.abort();
      refreshRequestRef.current = null;
      connection.off("marketEvent", onMarketEvent);
      if (validatedReferenceSymbol) connection.off("referencePriceEvent", onReferencePriceEvent);
      const stop = async () => {
        if (connection.state === HubConnectionState.Connected) {
          if (validatedReferenceSymbol) {
            try { await connection.invoke("LeaveReferenceSymbol", validatedReferenceSymbol); } catch { /* Connection cleanup continues. */ }
          }
          try { await connection.invoke("LeaveMarket", marketId); } catch { /* Connection cleanup continues. */ }
        }
        await connection.stop();
      };
      void stop();
    };
  }, [enabled, marketId, validatedReferenceSymbol, refreshOnTrade, whiteLabel]);

  return {
    orderBooks,
    recentTrades,
    connectionState: enabled ? connectionState : "disabled" as RealtimeConnectionState,
    referenceConnectionState: enabled && validatedReferenceSymbol ? referenceConnectionState : "disabled" as RealtimeConnectionState,
    referencePricePoint: enabled
      && referencePriceUpdate?.marketId === marketId
      && referencePriceUpdate.symbol === validatedReferenceSymbol
      ? referencePriceUpdate.point
      : null,
    referencePriceTrace: enabled
      && referencePriceUpdate?.marketId === marketId
      && referencePriceUpdate.symbol === validatedReferenceSymbol
      ? referencePriceUpdate.trace
      : noReferencePriceTrace,
    lastSequence,
    lastTradeSequence,
    historyRefreshRevision,
    refreshOrderBook: () => refreshRequestRef.current?.(0),
  };
}

export function usePrivateRealtime(enabled: boolean, refresh: () => void): RealtimeConnectionState {
  const whiteLabel = useRealtimeWhiteLabel();
  const [sessionVersion, setSessionVersion] = useState(0);
  const [connectionState, setConnectionState] = useState<RealtimeConnectionState>(enabled ? "connecting" : "disabled");
  const refreshRef = useRef(refresh);

  useEffect(() => {
    refreshRef.current = refresh;
  }, [refresh]);

  useEffect(() => subscribeSessionChanges(() => setSessionVersion(version => version + 1), true), []);

  useEffect(() => {
    if (!enabled) return;

    const connection = createConnection(whiteLabel);
    let disposed = false;
    let refreshTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let retryIndex = 0;
    // Private events come from many markets and can arrive out of sequence order; see createSequenceDeduper.
    const acceptSequence = createSequenceDeduper();

    const scheduleRefresh = () => {
      if (refreshTimer || disposed) return;
      refreshTimer = setTimeout(() => {
        refreshTimer = undefined;
        if (!disposed) refreshRef.current();
      }, 250);
    };

    const onPrivateEvent = (event: RealtimeEventEnvelope) => {
      if (!acceptSequence(event.sequence)) return;
      scheduleRefresh();
    };

    const scheduleReconnect = () => {
      if (disposed || retryTimer) return;
      const delay = reconnectDelays[Math.min(retryIndex, reconnectDelays.length - 1)];
      retryIndex += 1;
      retryTimer = setTimeout(() => {
        retryTimer = undefined;
        void startConnection();
      }, delay);
    };

    const startConnection = async () => {
      if (disposed || connection.state !== HubConnectionState.Disconnected) return;
      setConnectionState("connecting");
      try {
        await connection.start();
        if (disposed) {
          await connection.stop();
          return;
        }
        retryIndex = 0;
        setConnectionState("connected");
        scheduleRefresh();
      } catch {
        if (connection.state !== HubConnectionState.Disconnected) await connection.stop();
        if (!disposed) {
          setConnectionState("disconnected");
          scheduleReconnect();
        }
      }
    };

    connection.on("privateEvent", onPrivateEvent);
    connection.onreconnecting(() => {
      if (!disposed) setConnectionState("reconnecting");
    });
    connection.onreconnected(() => {
      if (!disposed) {
        setConnectionState("connected");
        scheduleRefresh();
      }
    });
    connection.onclose(() => {
      if (!disposed) {
        setConnectionState("disconnected");
        scheduleReconnect();
      }
    });

    void startConnection();

    return () => {
      disposed = true;
      if (refreshTimer) clearTimeout(refreshTimer);
      if (retryTimer) clearTimeout(retryTimer);
      connection.off("privateEvent", onPrivateEvent);
      void connection.stop();
    };
  }, [enabled, whiteLabel, sessionVersion]);

  return enabled ? connectionState : "disabled";
}
