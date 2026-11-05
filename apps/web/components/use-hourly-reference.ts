"use client";

import { HubConnectionState } from "@microsoft/signalr";
import { useEffect, useMemo, useState } from "react";
import { hourlyReferenceSource } from "../lib/hourly-reference";
import {
  watchHourlyReferences,
  type HourlyReferenceSeries,
  type HourlyReferenceTarget,
  type HourlyReferenceTransport,
} from "../lib/hourly-reference-feed";
import {
  fetchBackendReferencePriceHistory, fetchReferencePriceHistory,
  parseReferencePriceStreamEvent, parseRealtimeReferencePriceEvent,
  realtimeReferencePriceSymbol, referencePriceStreamUrl, type ReferencePriceSymbol,
} from "../lib/reference-price";
import { createConnection } from "../lib/realtime";
import type { MarketSummary } from "../lib/types";

export type { HourlyReferenceSeries, HourlyReferenceState } from "../lib/hourly-reference-feed";

const transport: HourlyReferenceTransport = {
  now: () => Date.now(),
  schedule: (callback, delay) => {
    const timer = setTimeout(callback, delay);
    return () => clearTimeout(timer);
  },
  history: (target, signal) => target.provider === "binance"
    ? fetchReferencePriceHistory(target.symbol as ReferencePriceSymbol, "1h", signal)
    : fetchBackendReferencePriceHistory(target.id, target.symbol, "1h", signal),
  stream: (targets, tick, reconnect) => {
    let disposed = false;
    const cleanups: Array<() => void> = [];
    const crypto = new Set(targets.filter((target) => target.provider === "binance").map((target) => target.symbol as ReferencePriceSymbol));
    for (const symbol of crypto) {
      let socket: WebSocket | undefined;
      let cancelRetry: () => void = () => undefined;
      let connectedOnce = false;
      const open = () => {
        if (disposed) return;
        try {
          const next = new WebSocket(referencePriceStreamUrl(symbol));
          socket = next;
          next.onopen = () => { if (!disposed && connectedOnce) reconnect(); connectedOnce = true; };
          next.onmessage = (message) => {
            if (disposed) return;
            try { tick(symbol, parseReferencePriceStreamEvent(message.data, symbol)); } catch { /* Invalid ticks are dropped. */ }
          };
          next.onerror = () => next.close();
          next.onclose = () => {
            if (!disposed) { cancelRetry(); cancelRetry = transport.schedule(open, 5_000); }
          };
        } catch { cancelRetry = transport.schedule(open, 5_000); }
      };
      open();
      cleanups.push(() => {
        cancelRetry();
        if (socket) { socket.onclose = null; socket.onmessage = null; socket.onopen = null; socket.onerror = null; socket.close(); }
      });
    }
    const forex = new Set(targets.filter((target) => target.provider === "twelvedata" && target.realtime).map((target) => target.symbol));
    if (forex.size > 0) {
      const connection = createConnection();
      let cancelRetry: () => void = () => undefined;
      let connectedOnce = false;
      let starting = false;
      const onEvent = (event: unknown) => {
        if (disposed) return;
        const symbol = realtimeReferencePriceSymbol((event as { symbol?: string } | null)?.symbol);
        if (!symbol || !forex.has(symbol)) return;
        try { tick(symbol, parseRealtimeReferencePriceEvent(event, symbol)); } catch { /* Invalid ticks are dropped. */ }
      };
      const join = async () => {
        for (const symbol of forex) { if (!disposed) await connection.invoke("JoinReferenceSymbol", symbol); }
      };
      const retryStart = () => {
        if (!disposed) { cancelRetry(); cancelRetry = transport.schedule(() => { void start(); }, 5_000); }
      };
      const start = async () => {
        if (disposed || starting) return;
        starting = true;
        try {
          if (connection.state === HubConnectionState.Disconnected) await connection.start();
          if (disposed) { await connection.stop(); return; }
          if (connection.state !== HubConnectionState.Connected) return;
          await join();
          if (connectedOnce) reconnect();
          connectedOnce = true;
        } catch { retryStart(); }
        finally { starting = false; }
      };
      connection.on("referencePriceEvent", onEvent);
      connection.onreconnected(() => {
        void join().then(() => { if (!disposed) reconnect(); }).catch(retryStart);
      });
      connection.onclose(retryStart);
      void start();
      cleanups.push(() => {
        cancelRetry();
        connection.off("referencePriceEvent", onEvent);
        void connection.stop().catch(() => undefined);
      });
    }
    return () => { disposed = true; cleanups.forEach((cleanup) => cleanup()); };
  },
};

/** Starts feeds at opensAt, stops at closesAt, and recovers history without depending on catalogue rerenders. */
export function useHourlyReference(markets: MarketSummary[], { liveMode }: { liveMode: boolean }): Record<string, HourlyReferenceSeries> {
  const [snapshot, setSnapshot] = useState<{ signature: string; liveMode: boolean; series: Record<string, HourlyReferenceSeries> } | null>(null);
  const signature = useMemo(() => JSON.stringify(markets.flatMap((market): HourlyReferenceTarget[] => {
    const source = hourlyReferenceSource(market);
    const opensAt = Date.parse(market.opensAt);
    const closesAt = Date.parse(market.closesAt);
    if (!source || !Number.isFinite(opensAt) || !Number.isFinite(closesAt) || opensAt >= closesAt) return [];
    return [{ id: market.id, provider: source.provider, symbol: source.symbol,
      realtime: source.provider === "twelvedata" && source.realtime, opensAt, closesAt }];
  })), [markets]);

  useEffect(() => watchHourlyReferences(JSON.parse(signature), liveMode, transport,
    (series) => setSnapshot({ signature, liveMode, series })), [signature, liveMode]);

  return useMemo(() => snapshot?.signature === signature && snapshot.liveMode === liveMode ? snapshot.series
    : Object.fromEntries((JSON.parse(signature) as HourlyReferenceTarget[]).map((target) => [target.id,
      { state: "loading", points: [], last: null } satisfies HourlyReferenceSeries])), [snapshot, signature, liveMode]);
}
