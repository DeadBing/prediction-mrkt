"use client";

import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";
import { useEffect, useRef, useState } from "react";
import type { MarketDetail, OrderBookLevel } from "./types";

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
}

interface BackendBookResponse {
  marketId: string;
  outcomes: Array<{
    id: string;
    title: string;
    bids: BackendBookLevel[];
    asks: BackendBookLevel[];
  }>;
}

type MarketOrderBooks = MarketDetail["orderBooks"];

const reconnectDelays = [0, 2_000, 5_000, 10_000, 30_000];

function createConnection(): HubConnection {
  return new HubConnectionBuilder()
    .withUrl("/hubs/market", { withCredentials: true })
    .withAutomaticReconnect(reconnectDelays)
    .configureLogging(LogLevel.None)
    .build();
}

function mapLevels(levels: BackendBookLevel[]): OrderBookLevel[] {
  let total = 0;
  return levels.map((level) => {
    total += level.quantity;
    return {
      price: level.priceAtoms / 100,
      quantity: level.quantity,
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

export function useMarketRealtime({
  enabled,
  marketId,
  initialOrderBooks,
}: {
  enabled: boolean;
  marketId: string;
  initialOrderBooks: MarketOrderBooks;
}) {
  const [orderBooks, setOrderBooks] = useState(initialOrderBooks);
  const [connectionState, setConnectionState] = useState<RealtimeConnectionState>(enabled ? "connecting" : "disabled");
  const [lastSequence, setLastSequence] = useState(0);
  const [lastTradeSequence, setLastTradeSequence] = useState(0);
  const [historyRefreshRevision, setHistoryRefreshRevision] = useState(0);
  const lastSequenceRef = useRef(0);
  const refreshRequestRef = useRef<((delay?: number) => void) | null>(null);

  useEffect(() => {
    if (!enabled) return;

    const connection = createConnection();
    let disposed = false;
    let refreshTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let fetchController: AbortController | undefined;
    let retryIndex = 0;

    const refreshBook = async () => {
      fetchController?.abort();
      fetchController = new AbortController();
      try {
        const response = await fetch(`/api/markets/${encodeURIComponent(marketId)}/book`, {
          credentials: "include",
          cache: "no-store",
          headers: { Accept: "application/json" },
          signal: fetchController.signal,
        });
        if (!response.ok) return;
        const payload = await response.json() as BackendBookResponse;
        if (!disposed && payload.marketId.toLocaleLowerCase("en") === marketId.toLocaleLowerCase("en")) {
          setOrderBooks((current) => ({ ...current, ...mapBook(payload) }));
        }
      } catch (error) {
        if (!(error instanceof DOMException && error.name === "AbortError")) {
          // A transient REST failure must not tear down a healthy hub connection.
        }
      }
    };

    const scheduleRefresh = (delay = 140) => {
      if (refreshTimer) clearTimeout(refreshTimer);
      refreshTimer = setTimeout(() => void refreshBook(), delay);
    };
    refreshRequestRef.current = scheduleRefresh;

    const onMarketEvent = (event: RealtimeEventEnvelope) => {
      if (!Number.isSafeInteger(event.sequence) || event.sequence <= lastSequenceRef.current) return;
      lastSequenceRef.current = event.sequence;
      setLastSequence(event.sequence);
      if (event.type === "market.trades") setLastTradeSequence(event.sequence);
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
        await connection.invoke("JoinMarket", marketId);
        if (disposed) return;
        setHistoryRefreshRevision((revision) => revision + 1);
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
    connection.onreconnecting(() => {
      if (!disposed) setConnectionState("reconnecting");
    });
    connection.onreconnected(async () => {
      if (disposed) return;
      try {
        await connection.invoke("JoinMarket", marketId);
        if (disposed) return;
        setHistoryRefreshRevision((revision) => revision + 1);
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
        scheduleReconnect();
      }
    });

    void startConnection();

    return () => {
      disposed = true;
      if (refreshTimer) clearTimeout(refreshTimer);
      if (retryTimer) clearTimeout(retryTimer);
      fetchController?.abort();
      refreshRequestRef.current = null;
      connection.off("marketEvent", onMarketEvent);
      const stop = async () => {
        if (connection.state === HubConnectionState.Connected) {
          try { await connection.invoke("LeaveMarket", marketId); } catch { /* Connection cleanup continues. */ }
        }
        await connection.stop();
      };
      void stop();
    };
  }, [enabled, marketId]);

  return {
    orderBooks,
    connectionState,
    lastSequence,
    lastTradeSequence,
    historyRefreshRevision,
    refreshOrderBook: () => refreshRequestRef.current?.(0),
  };
}

export function usePrivateRealtime(enabled: boolean, refresh: () => void): RealtimeConnectionState {
  const [connectionState, setConnectionState] = useState<RealtimeConnectionState>(enabled ? "connecting" : "disabled");
  const refreshRef = useRef(refresh);

  useEffect(() => {
    refreshRef.current = refresh;
  }, [refresh]);

  useEffect(() => {
    if (!enabled) return;

    const connection = createConnection();
    let disposed = false;
    let refreshTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let retryIndex = 0;
    let lastSequence = 0;

    const scheduleRefresh = () => {
      if (refreshTimer) clearTimeout(refreshTimer);
      refreshTimer = setTimeout(() => {
        if (!disposed) refreshRef.current();
      }, 250);
    };

    const onPrivateEvent = (event: RealtimeEventEnvelope) => {
      if (!Number.isSafeInteger(event.sequence) || event.sequence <= lastSequence) return;
      lastSequence = event.sequence;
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
  }, [enabled]);

  return connectionState;
}
