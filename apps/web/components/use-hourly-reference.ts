"use client";

import { HubConnectionState, type HubConnection } from "@microsoft/signalr";
import { useEffect, useMemo, useState } from "react";
import {
  downsampleForSparkline,
  hourlyReferenceSource,
  pointsInWindow,
  referenceFreshness,
  type HourlyReferencePoint,
} from "../lib/hourly-reference";
import {
  appendReferencePriceTick,
  fetchBackendReferencePriceHistory,
  fetchReferencePriceHistory,
  parseReferencePriceStreamEvent,
  parseRealtimeReferencePriceEvent,
  realtimeReferencePriceSymbol,
  referencePriceStreamUrl,
  type ReferencePricePoint,
  type ReferencePriceSymbol,
} from "../lib/reference-price";
import { createConnection } from "../lib/realtime";
import type { MarketSummary } from "../lib/types";

/** `idle`: the market is not in its own window, so there is no current-hour chart to draw (not a feed failure). */
export type HourlyReferenceState = "idle" | "loading" | "live" | "stale" | "unavailable";

export interface HourlyReferenceSeries {
  state: HourlyReferenceState;
  points: HourlyReferencePoint[];
  last: HourlyReferencePoint | null;
}

interface Target {
  id: string;
  provider: "binance" | "twelvedata";
  symbol: string;
  realtime: boolean;
  opensAt: number;
  closesAt: number;
}

interface Stored {
  failed: boolean;
  points: HourlyReferencePoint[];
}

const CLOCK_INTERVAL_MS = 5_000;
const SOCKET_RETRY_MS = 5_000;
const MAX_SPARKLINE_POINTS = 60;

const toMs = (point: ReferencePricePoint): HourlyReferencePoint => ({ at: Date.parse(point.at), price: point.price });

/**
 * Underlying-asset price of the current hour for eligible hourly price-direction markets.
 * Initial state is "loading" with no points on the server and on the first client render; a failed request marks
 * only the affected markets "unavailable" and never fabricates or interpolates prices.
 */
export function useHourlyReference(
  markets: MarketSummary[],
  options: { liveMode: boolean },
): Record<string, HourlyReferenceSeries> {
  const { liveMode } = options;
  const [stored, setStored] = useState<Record<string, Stored>>({});
  const [clock, setClock] = useState<number | null>(null);
  const [idleIds, setIdle] = useState<string[]>([]);

  // A serialized signature makes the effect restart only when the set of eligible markets really changes.
  const signature = useMemo(() => JSON.stringify(markets.flatMap((market): Target[] => {
    const source = hourlyReferenceSource(market);
    if (!source) return [];
    const opensAt = Date.parse(market.opensAt);
    const closesAt = Date.parse(market.closesAt);
    if (!Number.isFinite(opensAt) || !Number.isFinite(closesAt)) return [];
    return [{
      id: market.id, provider: source.provider, symbol: source.symbol,
      realtime: source.provider === "twelvedata" && source.realtime, opensAt, closesAt,
    }];
  })), [markets]);

  useEffect(() => {
    const targets = JSON.parse(signature) as Target[];
    if (targets.length === 0) return;

    const controller = new AbortController();
    const cleanups: Array<() => void> = [];
    let disposed = false;
    // Raw per-market traces; every provider path publishes through the same window + downsample step.
    const traces = new Map<string, readonly ReferencePricePoint[]>();

    const publish = (target: Target, failed: boolean) => {
      if (disposed) return;
      const windowed = failed ? [] : pointsInWindow((traces.get(target.id) ?? []).map(toMs), target.opensAt, target.closesAt);
      setStored((current) => ({ ...current, [target.id]: { failed, points: downsampleForSparkline(windowed, MAX_SPARKLINE_POINTS) } }));
      setClock(Date.now());
    };
    const fail = (group: Target[]) => group.forEach((target) => publish(target, true));
    const appendTick = (group: Target[], tick: ReferencePricePoint) => {
      for (const target of group) {
        traces.set(target.id, appendReferencePriceTick(traces.get(target.id) ?? [], tick));
        publish(target, false);
      }
    };

    const now = Date.now();
    const current = targets.filter((target) => target.opensAt <= now && now < target.closesAt);
    // Verdicts known up front are still published from a microtask, never synchronously from the effect body.
    const failLater = (group: Target[]) => { if (group.length > 0) void Promise.resolve().then(() => fail(group)); };
    // A market outside its own window has no hourly chart to show; it is reported as "idle", not as a failure.
    const idle = targets.filter((target) => !current.includes(target));
    if (idle.length > 0) {
      void Promise.resolve().then(() => {
        if (!disposed) setIdle((existing) => [...new Set([...existing, ...idle.map((target) => target.id)])]);
      });
    }

    // Crypto: browser talks to Binance directly; one history request and one socket per distinct symbol.
    const bySymbol = new Map<string, Target[]>();
    for (const target of current) {
      if (target.provider !== "binance") continue;
      bySymbol.set(target.symbol, [...(bySymbol.get(target.symbol) ?? []), target]);
    }
    for (const [symbol, group] of bySymbol) {
      let socket: WebSocket | undefined;
      let retryTimer: ReturnType<typeof setTimeout> | undefined;
      const openSocket = () => {
        socket = new WebSocket(referencePriceStreamUrl(symbol as ReferencePriceSymbol));
        socket.onmessage = (message) => {
          try {
            appendTick(group, parseReferencePriceStreamEvent(message.data, symbol as ReferencePriceSymbol));
          } catch { /* A malformed or mismatched tick is dropped, never replaced by a guess. */ }
        };
        socket.onclose = () => {
          if (!disposed) retryTimer = setTimeout(openSocket, SOCKET_RETRY_MS);
        };
      };
      cleanups.push(() => {
        clearTimeout(retryTimer);
        if (socket) { socket.onclose = null; socket.onmessage = null; socket.close(); }
      });
      void fetchReferencePriceHistory(symbol as ReferencePriceSymbol, "1h", controller.signal)
        .then((snapshot) => {
          if (disposed) return;
          for (const target of group) traces.set(target.id, snapshot.points);
          group.forEach((target) => publish(target, false));
          openSocket();
        })
        .catch(() => { if (!controller.signal.aborted) fail(group); });
    }

    // Forex/CFD: history exists only on the live backend; ticks come over the shared SignalR connection.
    const forex = current.filter((target) => target.provider === "twelvedata");
    if (!liveMode) failLater(forex);
    else if (forex.length > 0) {
      for (const target of forex) {
        // One request per market on mount: the endpoint is rate limited to 60/min/IP.
        void fetchBackendReferencePriceHistory(target.id, target.symbol, "1h", controller.signal)
          .then((snapshot) => {
            if (disposed) return;
            const merged = [...snapshot.points, ...snapshot.ticks].sort((a, b) => Date.parse(a.at) - Date.parse(b.at));
            traces.set(target.id, merged);
            publish(target, false);
          })
          .catch(() => { if (!controller.signal.aborted) publish(target, true); });
      }
      const symbols = [...new Set(forex.filter((target) => target.realtime).map((target) => target.symbol))];
      if (symbols.length > 0) {
        const connection: HubConnection = createConnection();
        const onEvent = (event: unknown) => {
          const symbol = realtimeReferencePriceSymbol((event as { symbol?: string } | null)?.symbol);
          if (!symbol || !symbols.includes(symbol)) return;
          try {
            appendTick(forex.filter((target) => target.symbol === symbol), parseRealtimeReferencePriceEvent(event, symbol));
          } catch { /* Stale, future or mismatched quotes are ignored. */ }
        };
        const join = async () => {
          for (const symbol of symbols) await connection.invoke("JoinReferenceSymbol", symbol);
        };
        connection.on("referencePriceEvent", onEvent);
        connection.onreconnected(() => { void join().catch(() => undefined); });
        connection.start().then(join).catch(() => { /* Without ticks the series turns "stale", which is the honest state. */ });
        cleanups.push(() => {
          connection.off("referencePriceEvent", onEvent);
          void (async () => {
            if (connection.state === HubConnectionState.Connected) {
              for (const symbol of symbols) {
                try { await connection.invoke("LeaveReferenceSymbol", symbol); } catch { /* Cleanup continues. */ }
              }
            }
            await connection.stop();
          })();
        });
      }
    }

    // Re-evaluates freshness at a low rate; the setter only runs inside the timer callback.
    const timer = setInterval(() => setClock(Date.now()), CLOCK_INTERVAL_MS);
    return () => {
      disposed = true;
      controller.abort();
      clearInterval(timer);
      cleanups.forEach((cleanup) => cleanup());
    };
  }, [signature, liveMode]);

  return useMemo(() => {
    const result: Record<string, HourlyReferenceSeries> = {};
    for (const target of JSON.parse(signature) as Target[]) {
      if (idleIds.includes(target.id)) {
        result[target.id] = { state: "idle", points: [], last: null };
        continue;
      }
      const entry = stored[target.id];
      const points = entry?.failed ? [] : entry?.points ?? [];
      const last = points.length > 0 ? points[points.length - 1] : null;
      const state: HourlyReferenceState = entry?.failed
        ? "unavailable"
        : !last
          ? "loading"
          : clock !== null && referenceFreshness(last.at, clock) === "stale" ? "stale" : "live";
      result[target.id] = { state, points, last };
    }
    return result;
  }, [signature, stored, clock, idleIds]);
}
