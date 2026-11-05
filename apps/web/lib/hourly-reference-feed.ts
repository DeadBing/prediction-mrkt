import { downsampleForSparkline, pointsInWindow, referenceFreshness, type HourlyReferencePoint } from "./hourly-reference";
import { appendReferencePriceTick, type ReferencePricePoint, type ReferencePriceSnapshot } from "./reference-price";

export type HourlyReferenceState = "idle" | "loading" | "live" | "stale" | "unavailable";
export interface HourlyReferenceSeries {
  state: HourlyReferenceState;
  points: HourlyReferencePoint[];
  last: HourlyReferencePoint | null;
}

export interface HourlyReferenceTarget {
  id: string;
  provider: "binance" | "twelvedata";
  symbol: string;
  realtime: boolean;
  opensAt: number;
  closesAt: number;
}

type Cancel = () => void;
export interface HourlyReferenceTransport {
  now(): number;
  schedule(callback: () => void, delay: number): Cancel;
  history(target: HourlyReferenceTarget, signal: AbortSignal): Promise<ReferencePriceSnapshot>;
  stream(targets: HourlyReferenceTarget[], tick: (symbol: string, point: ReferencePricePoint) => void, reconnect: () => void): Cancel;
}

interface Stored {
  history: HourlyReferencePoint[];
  live: readonly ReferencePricePoint[];
  loaded: boolean;
  historyLoaded: boolean;
}

const CLOCK_INTERVAL_MS = 5_000;
const HISTORY_POLL_MS = 30_000;
const MAX_SPARKLINE_POINTS = 60;
const toMs = (point: ReferencePricePoint): HourlyReferencePoint => ({ at: Date.parse(point.at), price: point.price });

/** Backend candle timestamps are starts; only their completed closes belong at the end of the interval. */
export function referenceSnapshotPoints(snapshot: ReferencePriceSnapshot, backend: boolean): HourlyReferencePoint[] {
  return [
    ...snapshot.points.map((point) => ({
      at: Date.parse(point.at) + (backend ? snapshot.intervalSeconds * 1_000 : 0),
      price: point.price,
    })),
    ...snapshot.ticks.map(toMs),
  ];
}

/** Owns network requests and exact window boundaries independently of React renders. */
export function watchHourlyReferences(
  targets: HourlyReferenceTarget[],
  liveMode: boolean,
  transport: HourlyReferenceTransport,
  update: (series: Record<string, HourlyReferenceSeries>) => void,
): Cancel {
  if (targets.length === 0) return () => undefined;
  let disposed = false;
  let activeSignature = "";
  let stopActive: Cancel = () => undefined;
  let cancelClock: Cancel = () => undefined;
  const stored = new Map<string, Stored>();
  const activeAt = (target: HourlyReferenceTarget, now: number) => target.opensAt <= now && now < target.closesAt;

  const publish = () => {
    if (disposed) return;
    const now = transport.now();
    const result: Record<string, HourlyReferenceSeries> = {};
    for (const target of targets) {
      if (!activeAt(target, now)) {
        result[target.id] = { state: "idle", points: [], last: null };
        continue;
      }
      const entry = stored.get(target.id);
      const points = downsampleForSparkline(pointsInWindow([
        ...(entry?.history ?? []), ...(entry?.live ?? []).map(toMs),
      ], target.opensAt, target.closesAt), MAX_SPARKLINE_POINTS);
      const last = points.at(-1) ?? null;
      const state = last ? referenceFreshness(last.at, now) === "fresh" ? "live" : "stale"
        : entry?.loaded ? "unavailable" : "loading";
      result[target.id] = { state, points, last };
    }
    update(result);
  };

  const start = (current: HourlyReferenceTarget[]): Cancel => {
    let stopped = false;
    const controllers = new Set<AbortController>();
    const cleanups: Cancel[] = [];
    const refreshers: Array<() => void> = [];
    for (const target of current) {
      if (!stored.has(target.id)) stored.set(target.id, { history: [], live: [], loaded: false, historyLoaded: false });
    }
    const enabled = current.filter((target) => liveMode || target.provider === "binance");
    for (const target of current.filter((target) => !enabled.includes(target))) stored.get(target.id)!.loaded = true;

    // Binance shares one history request per symbol. Forex history is authorized per market.
    const groups = new Map<string, HourlyReferenceTarget[]>();
    for (const target of enabled) {
      const key = target.provider === "binance" ? `binance:${target.symbol}` : target.id;
      groups.set(key, [...(groups.get(key) ?? []), target]);
    }
    for (const group of groups.values()) {
      const backend = group[0].provider === "twelvedata";
      let pending = false;
      let queued = false;
      let failures = 0;
      let cancelRetry: Cancel = () => undefined;

      const refresh = async () => {
        if (stopped || !group.some((target) => activeAt(target, transport.now()))) return;
        if (pending) { queued = true; return; }
        cancelRetry();
        pending = true;
        const controller = new AbortController();
        controllers.add(controller);
        try {
          const snapshot = await transport.history(group[0], controller.signal);
          if (stopped) return;
          const history = referenceSnapshotPoints(snapshot, backend).filter((point) => point.at <= transport.now());
          for (const target of group) {
            const entry = stored.get(target.id)!;
            // Keep ticks received during slow HTTP I/O, including same-timestamp replacements.
            entry.history = history;
            entry.historyLoaded = true;
          }
          failures = 0;
        } catch {
          if (stopped) return;
          failures += 1;
        } finally {
          controllers.delete(controller);
          pending = false;
        }
        if (stopped) return;
        group.forEach((target) => { stored.get(target.id)!.loaded = true; });
        publish();
        if (queued) {
          queued = false;
          void refresh();
        } else if (backend || failures > 0) {
          const delay = backend ? HISTORY_POLL_MS : Math.min(HISTORY_POLL_MS, 5_000 * 2 ** Math.min(failures - 1, 3));
          cancelRetry = transport.schedule(poll, delay);
        }
      };
      const poll = () => {
        if (stopped || !group.some((target) => activeAt(target, transport.now()))) return;
        const fresh = backend && group.every((target) => {
          const entry = stored.get(target.id)!;
          const last = entry.live.at(-1);
          return entry.historyLoaded && last && referenceFreshness(Date.parse(last.at), transport.now()) === "fresh";
        });
        if (fresh) cancelRetry = transport.schedule(poll, HISTORY_POLL_MS);
        else void refresh();
      };
      refreshers.push(() => { void refresh(); });
      cleanups.push(() => cancelRetry());
      void refresh();
    }

    const stopStream = transport.stream(enabled, (symbol, point) => {
      if (stopped) return;
      for (const target of enabled.filter((target) => target.symbol === symbol)) {
        const entry = stored.get(target.id)!;
        entry.live = appendReferencePriceTick(entry.live, point);
      }
      publish();
    }, () => { if (!stopped) refreshers.forEach((refresh) => refresh()); });
    return () => {
      stopped = true;
      controllers.forEach((controller) => controller.abort());
      cleanups.forEach((cancel) => cancel());
      stopStream();
    };
  };

  const reconcile = () => {
    if (disposed) return;
    const now = transport.now();
    const current = targets.filter((target) => activeAt(target, now));
    const signature = JSON.stringify(current.map((target) => target.id));
    if (signature !== activeSignature) {
      stopActive();
      activeSignature = signature;
      stopActive = start(current);
    }
    publish();
    const nextBoundary = Math.min(...targets.flatMap((target) => [target.opensAt, target.closesAt]).filter((at) => at > now));
    cancelClock = transport.schedule(reconcile, Math.min(CLOCK_INTERVAL_MS, nextBoundary - now));
  };
  // Keep initial SSR and hydration identical, and never publish a state setter synchronously from an effect.
  cancelClock = transport.schedule(reconcile, 0);
  return () => {
    disposed = true;
    cancelClock();
    stopActive();
  };
}
