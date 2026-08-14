"use client";

import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from "react";
import { RefreshCw } from "lucide-react";
import {
  fetchBackendReferencePriceHistory,
  fetchReferencePriceHistory,
  isFreshReferencePricePoint,
  isReferencePriceCandle,
  parseReferencePriceStreamEvent,
  referencePriceStreamUrl,
  shouldPollBackendReferenceHistory,
  type ReferencePriceCandle,
  type ReferencePricePoint,
  type ReferencePriceRange,
  type ReferencePriceSnapshot,
} from "@/lib/reference-price";
import type { RealtimeConnectionState } from "@/lib/realtime";
import { useI18n } from "./i18n-provider";
import { useBrowserTimeReady } from "./local-date-time";

const CHART_WIDTH = 720;
const CHART_HEIGHT = 240;
const reconnectDelays = [1_000, 2_000, 5_000, 10_000, 30_000, 60_000];
const FINAL_CANDLE_GRACE_MS = 3 * 60 * 1_000;
const CANDLE_INTERVAL_MS = 15 * 60 * 1_000;
// Longer than one completed 15-minute bucket, short enough that a weekend or missing bar still breaks the path.
const SESSION_GAP_MS = 20 * 60 * 1_000;
const emptyTrace: readonly ReferencePricePoint[] = [];
const rangeDurations: Record<ReferencePriceRange, number> = {
  "15m": 15 * 60 * 1_000,
  "1h": 60 * 60 * 1_000,
  "4h": 4 * 60 * 60 * 1_000,
  "1d": 24 * 60 * 60 * 1_000,
};
const rangeOptions: Array<{ value: ReferencePriceRange; ru: string; en: string }> = [
  { value: "15m", ru: "15М", en: "15M" },
  { value: "1h", ru: "1Ч", en: "1H" },
  { value: "4h", ru: "4Ч", en: "4H" },
  { value: "1d", ru: "1Д", en: "1D" },
];

type StreamState = "connecting" | "connected" | "reconnecting" | "offline";
type RequestState = "loading" | "refreshing" | "ready" | "error";

interface ChartCoordinate {
  point: ReferencePricePoint;
  atMs: number;
  x: number;
  y: number;
}

interface CandleCoordinate {
  point: ReferencePriceCandle;
  atMs: number;
  x: number;
  width: number;
  openY: number;
  highY: number;
  lowY: number;
  closeY: number;
}

interface ChartModel {
  coordinates: ChartCoordinate[];
  candles: CandleCoordinate[];
  line: string;
  area: string;
  ticks: number[];
  xTicks: number[];
  firstPrice: number;
  currentPrice: number;
  lastPricePoint?: ChartCoordinate;
  provisionalTrace: ChartCoordinate[];
  provisional?: ChartCoordinate;
}

function priceFractionDigits(symbol: string): number {
  const quote = symbol.split("-").at(-1) ?? "";
  return quote === "JPY" ? 3 : /^(?:EUR|GBP|AUD|USD)-/.test(symbol) ? 5 : 2;
}

function formatPrice(value: number, localeTag: "ru-RU" | "en-US", symbol: string): string {
  const quote = symbol.split("-").at(-1) ?? "";
  return `${new Intl.NumberFormat(localeTag, { minimumFractionDigits: 2, maximumFractionDigits: priceFractionDigits(symbol) }).format(value)} ${quote}`;
}

function formatDelta(value: number, percent: number, localeTag: "ru-RU" | "en-US", symbol: string): string {
  const valueSign = value > 0 ? "+" : "";
  const percentSign = percent > 0 ? "+" : "";
  const valueFormatter = new Intl.NumberFormat(localeTag, { minimumFractionDigits: 2, maximumFractionDigits: priceFractionDigits(symbol) });
  const percentFormatter = new Intl.NumberFormat(localeTag, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  return `${valueSign}${valueFormatter.format(value)} · ${percentSign}${percentFormatter.format(percent)}%`;
}

function formatTime(value: number, localeTag: "ru-RU" | "en-US"): string {
  return new Intl.DateTimeFormat(localeTag, {
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    timeZoneName: "short",
  }).format(new Date(value));
}

function formatAxisTime(value: number, range: ReferencePriceRange, localeTag: "ru-RU" | "en-US"): string {
  return new Intl.DateTimeFormat(localeTag, {
    ...(range === "1d" ? { day: "numeric", month: "short" } : {}),
    hour: "2-digit",
    minute: "2-digit",
  }).format(new Date(value));
}

function plotX(atMs: number, xStart: number, xSpan: number): number {
  return ((atMs - xStart) / xSpan) * CHART_WIDTH;
}

function candleLayout(atMs: number, xStart: number, xSpan: number): { x: number; width: number } {
  // Pinning the body to the window-start stamp left a thin orphan at the left of a 15-minute gap while the
  // last-price line started at the close. The body occupies the UTC [start, end) bucket so it meets that close.
  const startX = plotX(atMs, xStart, xSpan);
  const endX = plotX(atMs + CANDLE_INTERVAL_MS, xStart, xSpan);
  const spanPx = Math.max(0, endX - startX);
  return {
    x: (startX + endX) / 2,
    width: Math.max(3, Math.min(spanPx * 0.72, Math.max(3, spanPx - 2))),
  };
}

function plotY(price: number, max: number, ySpan: number): number {
  return ((max - price) / ySpan) * CHART_HEIGHT;
}

function pathCommands(points: readonly ChartCoordinate[], maxGapMs: number): string {
  if (!points.length) return "";
  return points.map((point, index) => {
    const gap = index > 0 && point.atMs - points[index - 1].atMs > maxGapMs;
    return `${index === 0 || gap ? "M" : "L"}${point.x.toFixed(1)},${point.y.toFixed(1)}`;
  }).join(" ");
}

function areaFrom(points: readonly ChartCoordinate[]): string {
  if (!points.length) return "";
  const line = points.map((point, index) => `${index === 0 ? "M" : "L"}${point.x.toFixed(1)},${point.y.toFixed(1)}`).join(" ");
  return `${line} L${points[points.length - 1].x.toFixed(1)},${CHART_HEIGHT} L${points[0].x.toFixed(1)},${CHART_HEIGHT} Z`;
}

function splitSegments(points: readonly ChartCoordinate[], maxGapMs: number): ChartCoordinate[][] {
  const segments: ChartCoordinate[][] = [];
  let current: ChartCoordinate[] = [];
  for (const point of points) {
    if (current.length && point.atMs - current[current.length - 1].atMs > maxGapMs) {
      segments.push(current);
      current = [];
    }
    current.push(point);
  }
  if (current.length) segments.push(current);
  return segments;
}

function areasFrom(points: readonly ChartCoordinate[], maxGapMs: number): string {
  return splitSegments(points, maxGapMs).map(areaFrom).filter(Boolean).join(" ");
}

function lastPriceCoordinates(
  candles: readonly CandleCoordinate[],
  ticks: readonly ChartCoordinate[],
  xStart: number,
  xSpan: number,
  max: number,
  ySpan: number,
): ChartCoordinate[] {
  // Close is plotted at the end of the completed 15-minute window so the last-price line meets the next live tick
  // instead of jumping from the candle's start stamp. A tick at that exact instant is kept after the close so the
  // completed price remains the first-price/delta basis and the live price still updates.
  const closes = candles.map((candle) => {
    const atMs = candle.atMs + CANDLE_INTERVAL_MS;
    return {
      point: candle.point,
      atMs,
      x: plotX(atMs, xStart, xSpan),
      y: plotY(candle.point.close, max, ySpan),
    };
  });
  return [...closes, ...ticks].sort((left, right) =>
    left.atMs - right.atMs
    || Number(isReferencePriceCandle(right.point)) - Number(isReferencePriceCandle(left.point)));
}

export function buildChartModel(
  history: readonly ReferencePricePoint[],
  live: readonly ReferencePricePoint[],
  range: ReferencePriceRange,
  endTime: number | null,
  candlesticks = false,
): ChartModel | null {
  const byTime = new Map<number, ReferencePricePoint>();
  const liveTimes = new Set(live.map((point) => Date.parse(point.at)));
  for (const point of candlesticks ? [...live, ...history] : [...history, ...live]) {
    const atMs = Date.parse(point.at);
    if (Number.isFinite(atMs) && (endTime === null || atMs <= endTime) && Number.isFinite(point.price) && point.price > 0) byTime.set(atMs, point);
  }
  const ordered = [...byTime.entries()].sort(([left], [right]) => left - right);
  if (!ordered.length) return null;

  const latestAt = ordered[ordered.length - 1][0];
  // Last-price closes sit at the end of each 15-minute window. Cut the visible range from that plot end so a 1h
  // picker stays an hour instead of growing by a trailing empty bucket. Flooring still keeps the candle that
  // contains the cutoff, so a live tick cannot push the newest bar out of view.
  const lastOrderedCandleEnd = candlesticks
    ? ordered.reduce((end, [at, point]) => isReferencePriceCandle(point) ? Math.max(end, at + CANDLE_INTERVAL_MS) : end, latestAt)
    : latestAt;
  const plotEnd = candlesticks ? Math.max(latestAt, lastOrderedCandleEnd) : latestAt;
  const rawCutoff = plotEnd - rangeDurations[range];
  const cutoff = candlesticks ? Math.floor(rawCutoff / CANDLE_INTERVAL_MS) * CANDLE_INTERVAL_MS : rawCutoff;
  const visible = ordered.filter(([at]) => at >= cutoff);
  const points = visible.map(([, point]) => point);
  const times = visible.map(([at]) => at);
  const prices = points.map((point) => point.price);
  const firstAt = times[0];
  const lastAt = times[times.length - 1];
  const candlePoints = candlesticks ? points.filter(isReferencePriceCandle) : [];
  const xStart = candlesticks ? cutoff : firstAt === lastAt ? lastAt - rangeDurations[range] : firstAt;
  const xSpan = Math.max(1, plotEnd - xStart);
  const extrema = candlesticks
    ? points.flatMap((point) => isReferencePriceCandle(point) ? [point.low, point.high] : [point.price])
    : prices;
  const rawMin = Math.min(...extrema);
  const rawMax = Math.max(...extrema);
  const rawSpan = rawMax - rawMin;
  // Padding is relative to the quote. A fixed 0.01 floor is invisible on a crypto quote but is an order of magnitude
  // wider than an hour of EUR/USD movement, which flattened every Forex trace into a straight line. It is scaled by
  // a close price rather than an OHLC extreme because only the close prices are validated positive above, which is
  // what keeps the padding, and therefore the span, greater than zero.
  const padding = Math.max(Math.max(...prices) * 0.0004, rawSpan * 0.12);
  const min = rawMin - padding;
  const max = rawMax + padding;
  const ySpan = max - min;
  const coordinates = points.map((point, index) => ({
    point,
    atMs: times[index],
    x: plotX(times[index], xStart, xSpan),
    y: plotY(point.price, max, ySpan),
  }));
  const candles = candlePoints.map((point) => {
    const atMs = Date.parse(point.at);
    const layout = candleLayout(atMs, xStart, xSpan);
    return {
      point,
      atMs,
      x: layout.x,
      width: layout.width,
      openY: plotY(point.open, max, ySpan),
      highY: plotY(point.high, max, ySpan),
      lowY: plotY(point.low, max, ySpan),
      closeY: plotY(point.close, max, ySpan),
    };
  });
  // Every observed tick stays on the chart as a provisional trace: it keeps its non-OHLC shape and never becomes
  // an in-progress candle. The visible last-price line is the crypto-style path through candle closes plus ticks.
  const provisionalTrace = candlesticks
    ? coordinates.filter((coordinate) => liveTimes.has(coordinate.atMs) && !isReferencePriceCandle(coordinate.point))
    : [];
  const provisional = provisionalTrace.at(-1);
  const lastPrice = candlesticks
    ? lastPriceCoordinates(candles, provisionalTrace, xStart, xSpan, max, ySpan)
    : coordinates;
  const line = candlesticks
    ? pathCommands(lastPrice, SESSION_GAP_MS)
    : lastPrice.map((coordinate, index) => `${index === 0 ? "M" : "L"}${coordinate.x.toFixed(1)},${coordinate.y.toFixed(1)}`).join(" ");
  const area = candlesticks
    ? areasFrom(lastPrice, SESSION_GAP_MS)
    : `${line} L${coordinates[coordinates.length - 1].x.toFixed(1)},${CHART_HEIGHT} L${coordinates[0].x.toFixed(1)},${CHART_HEIGHT} Z`;

  return {
    // Hover and keyboard follow the drawn last-price path, not the candle-start stamps used only to place bodies.
    coordinates: lastPrice,
    candles,
    line,
    area,
    ticks: Array.from({ length: 4 }, (_, index) => max - (ySpan * index) / 3),
    xTicks: [xStart, xStart + xSpan / 2, plotEnd],
    firstPrice: lastPrice[0]?.point.price ?? points[0].price,
    currentPrice: lastPrice[lastPrice.length - 1]?.point.price ?? points[points.length - 1].price,
    lastPricePoint: lastPrice.at(-1),
    provisionalTrace,
    provisional,
  };
}

export function ReferencePriceChart({
  marketId,
  provider = "binance",
  symbol,
  observationEndsAt,
  livePoint = null,
  liveTrace = emptyTrace,
  realtimeState = "disabled",
}: {
  marketId?: string;
  provider?: string;
  symbol: string;
  observationEndsAt: string | null;
  livePoint?: ReferencePricePoint | null;
  liveTrace?: readonly ReferencePricePoint[];
  realtimeState?: RealtimeConnectionState;
}) {
  const { localeTag, t } = useI18n();
  const timeReady = useBrowserTimeReady();
  const [range, setRange] = useState<ReferencePriceRange>("1h");
  const [snapshot, setSnapshot] = useState<ReferencePriceSnapshot | null>(null);
  const snapshotRef = useRef<ReferencePriceSnapshot | null>(null);
  const [livePoints, setLivePoints] = useState<ReferencePricePoint[]>([]);
  const [requestState, setRequestState] = useState<RequestState>("loading");
  const [streamState, setStreamState] = useState<StreamState>("connecting");
  const [binanceLastUpdateAt, setBinanceLastUpdateAt] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [retryRevision, setRetryRevision] = useState(0);
  const [hoverIndex, setHoverIndex] = useState<number | null>(null);
  const [clock, setClock] = useState(() => Date.now());
  const backendMode = provider.toLocaleLowerCase("en") === "twelvedata";
  const binanceSymbol = symbol === "BTC-USDT" || symbol === "ETH-USDT" ? symbol : null;
  const providerLabel = backendMode ? "Twelve Data" : "Binance Spot";
  const parsedObservationEnd = observationEndsAt ? Date.parse(observationEndsAt) : Number.NaN;
  const observationEnd = Number.isFinite(parsedObservationEnd) ? parsedObservationEnd : null;
  const observationComplete = observationEnd !== null && clock >= observationEnd;
  const historyEndTime = observationComplete ? observationEnd - (backendMode ? 0 : 1) : null;
  const binanceStreamActive = observationEnd === null || clock < observationEnd + FINAL_CANDLE_GRACE_MS;
  const backendPollingActive = shouldPollBackendReferenceHistory(observationEnd, snapshot?.asOf ?? null);
  const backendLivePoint = backendMode
    && !observationComplete
    && isFreshReferencePricePoint(livePoint, clock)
    && (observationEnd === null || Date.parse(livePoint.at) < observationEnd)
    ? livePoint
    : null;
  // The relay owns tick ordering and retention; the chart only drops what falls outside the observation period.
  const backendTrace = useMemo(
    () => !backendMode || observationComplete
      ? emptyTrace
      : observationEnd === null
        ? liveTrace
        : liveTrace.filter((point) => Date.parse(point.at) < observationEnd),
    [backendMode, liveTrace, observationComplete, observationEnd],
  );
  const lastObservedTick = backendTrace.at(-1);
  const lastPersistedTick = snapshot?.ticks.at(-1);
  const lastUpdateAt = backendMode
    ? backendLivePoint
      ? Date.parse(backendLivePoint.at)
      : lastObservedTick
        ? Date.parse(lastObservedTick.at)
        : lastPersistedTick
          ? Date.parse(lastPersistedTick.at)
          : null
    : binanceLastUpdateAt;

  useEffect(() => {
    const timer = window.setInterval(() => setClock(Date.now()), 1_000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const current = snapshotRef.current;
    setRequestState(current?.range === range && current.symbol === symbol && current.endTime === historyEndTime ? "refreshing" : "loading");
    setError("");
    const request = backendMode && marketId
      ? fetchBackendReferencePriceHistory(marketId, symbol, range, controller.signal, historyEndTime ?? undefined)
      : binanceSymbol
        ? fetchReferencePriceHistory(binanceSymbol, range, controller.signal, historyEndTime ?? undefined)
        : Promise.reject(new Error("Unsupported reference price source."));
    void request
      .then((next) => {
        snapshotRef.current = next;
        setSnapshot(next);
        setRequestState("ready");
      })
      .catch((reason: unknown) => {
        if (reason instanceof DOMException && reason.name === "AbortError") return;
        setError(t(`Не удалось загрузить котировки ${providerLabel}.`, `Could not load ${providerLabel} quotes.`));
        setRequestState("error");
      });
    return () => controller.abort();
  }, [backendMode, binanceSymbol, historyEndTime, marketId, providerLabel, range, retryRevision, symbol, t]);

  useEffect(() => {
    if (!backendMode || !backendPollingActive) return;
    const timer = window.setInterval(() => setRetryRevision((value) => value + 1), 30_000);
    return () => window.clearInterval(timer);
  }, [backendMode, backendPollingActive]);

  useEffect(() => {
    if (backendMode || !binanceSymbol || !binanceStreamActive) return;
    const streamSymbol = binanceSymbol;
    let disposed = false;
    let socket: WebSocket | null = null;
    let reconnectTimer: ReturnType<typeof setTimeout> | undefined;
    let retryIndex = 0;
    let refreshHistoryAfterReconnect = false;

    const reconnect = () => {
      if (disposed) return;
      setStreamState("offline");
      refreshHistoryAfterReconnect = true;
      const baseDelay = reconnectDelays[Math.min(retryIndex, reconnectDelays.length - 1)];
      const delay = baseDelay + Math.floor(Math.random() * Math.min(1_000, baseDelay * 0.2));
      retryIndex += 1;
      reconnectTimer = setTimeout(connect, delay);
    };

    function connect() {
      if (disposed) return;
      setStreamState(retryIndex === 0 ? "connecting" : "reconnecting");
      let nextSocket: WebSocket;
      try {
        nextSocket = new WebSocket(referencePriceStreamUrl(streamSymbol));
      } catch {
        reconnect();
        return;
      }
      socket = nextSocket;
      nextSocket.onopen = () => {
        if (!disposed) setStreamState("connected");
      };
      nextSocket.onmessage = (event) => {
        if (disposed || typeof event.data !== "string") return;
        try {
          const point = parseReferencePriceStreamEvent(event.data, streamSymbol);
          const pointAt = Date.parse(point.at);
          if (observationEnd !== null && pointAt >= observationEnd) return;
          if (refreshHistoryAfterReconnect) {
            refreshHistoryAfterReconnect = false;
            setRetryRevision((value) => value + 1);
          }
          retryIndex = 0;
          setLivePoints((current) => {
            const next = current[current.length - 1]?.at === point.at
              ? [...current.slice(0, -1), point]
              : [...current, point];
            return next.slice(-3_600);
          });
          setBinanceLastUpdateAt(Date.parse(point.at));
        } catch {
          // Ignore malformed upstream events; a later valid kline keeps the chart live.
        }
      };
      nextSocket.onerror = () => nextSocket.close();
      nextSocket.onclose = reconnect;
    }

    connect();
    return () => {
      disposed = true;
      if (reconnectTimer) clearTimeout(reconnectTimer);
      socket?.close();
    };
  }, [backendMode, binanceStreamActive, binanceSymbol, observationEnd]);

  const activeSnapshot = snapshot?.range === range && snapshot.symbol === symbol && snapshot.endTime === historyEndTime ? snapshot : null;
  const model = useMemo(
    () => backendMode
      ? buildChartModel(
        activeSnapshot?.points ?? [],
        [...(activeSnapshot?.ticks ?? emptyTrace), ...backendTrace],
        range,
        historyEndTime,
        true,
      )
      : activeSnapshot
        ? buildChartModel(activeSnapshot.points, livePoints, range, historyEndTime)
        : null,
    [activeSnapshot, backendMode, backendTrace, historyEndTime, livePoints, range],
  );
  const hovered = hoverIndex === null || !model ? undefined : model.coordinates[Math.min(hoverIndex, model.coordinates.length - 1)];
  const delta = model ? model.currentPrice - model.firstPrice : 0;
  const deltaPercent = model && model.firstPrice > 0 ? (delta / model.firstPrice) * 100 : 0;
  const isLoading = requestState === "loading" && !model;
  const isWaitingForCandles = requestState === "ready"
    && (activeSnapshot?.points.length ?? 0) === 0
    && (activeSnapshot?.ticks.length ?? 0) === 0
    && backendTrace.length === 0;
  const isRefreshing = requestState === "refreshing";
  const updateAge = lastUpdateAt === null ? null : clock - lastUpdateAt;
  const isFresh = backendMode
    ? backendLivePoint !== null
    : updateAge !== null && updateAge >= 0 && updateAge < 5_000;
  const latestKnownAt = lastUpdateAt ?? (activeSnapshot ? Date.parse(activeSnapshot.asOf) : null);
  const referenceRealtimeEnabled = backendMode && realtimeState !== "disabled";
  const statusCopy = backendMode
    ? observationComplete
      ? latestKnownAt
        ? t(`период завершён · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `period complete · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
        : t("период наблюдения завершён", "observation period complete")
      : referenceRealtimeEnabled && realtimeState === "connected" && isFresh
        ? t(`live · линия цены · обновлено ${timeReady ? formatTime(lastUpdateAt!, localeTag) : "—"}`, `live · price line · updated ${timeReady ? formatTime(lastUpdateAt!, localeTag) : "—"}`)
        : referenceRealtimeEnabled && realtimeState === "connected"
          ? latestKnownAt
            ? t(`поток подключён · ждём новую цену · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `stream connected · waiting for a new price · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
            : t("поток подключён · ждём новую цену", "stream connected · waiting for a new price")
          : referenceRealtimeEnabled && (realtimeState === "connecting" || realtimeState === "reconnecting")
            ? t("подключаем серверный realtime", "connecting server realtime")
            : referenceRealtimeEnabled && realtimeState === "disconnected"
              ? latestKnownAt
                ? t(`realtime недоступен · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `realtime unavailable · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
                : t("серверный realtime временно недоступен", "server realtime is temporarily unavailable")
              : latestKnownAt
                ? t(`серверные котировки · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `server quotes · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
                : t("ждём первую завершённую свечу", "waiting for the first completed candle")
    : observationComplete
      ? latestKnownAt
        ? t(`период завершён · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `period complete · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
        : t("период наблюдения завершён", "observation period complete")
      : streamState === "connected" && isFresh
        ? t(`live · обновлено ${timeReady ? formatTime(lastUpdateAt!, localeTag) : "—"}`, `live · updated ${timeReady ? formatTime(lastUpdateAt!, localeTag) : "—"}`)
        : streamState === "connected"
          ? t("поток подключён · ждём новую цену", "stream connected · waiting for a new price")
          : streamState === "reconnecting" || streamState === "connecting"
            ? t("подключаем realtime Binance", "connecting Binance realtime")
            : latestKnownAt
              ? t(`поток недоступен · данные на ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`, `stream unavailable · data as of ${timeReady ? formatTime(latestKnownAt, localeTag) : "—"}`)
              : t("поток Binance временно недоступен", "Binance stream is temporarily unavailable");
  const statusTone = observationComplete
    ? "complete"
    : backendMode
      ? realtimeState === "connected" && isFresh
        ? "live"
        : realtimeState === "disconnected"
          ? "offline"
          : "stale"
      : streamState === "connected" && isFresh
        ? "live"
        : streamState === "offline"
          ? "offline"
          : "stale";

  function selectRange(nextRange: ReferencePriceRange) {
    if (nextRange === range) return;
    setRange(nextRange);
    setHoverIndex(null);
    setError("");
  }

  function moveTooltip(event: PointerEvent<SVGSVGElement>) {
    if (!model?.coordinates.length) return;
    const rect = event.currentTarget.getBoundingClientRect();
    const pointerX = ((event.clientX - rect.left) / Math.max(1, rect.width)) * CHART_WIDTH;
    let closest = 0;
    for (let index = 1; index < model.coordinates.length; index++) {
      if (Math.abs(model.coordinates[index].x - pointerX) < Math.abs(model.coordinates[closest].x - pointerX)) closest = index;
    }
    setHoverIndex(closest);
  }

  function navigateTooltip(event: KeyboardEvent<SVGSVGElement>) {
    if (!model?.coordinates.length || (event.key !== "ArrowLeft" && event.key !== "ArrowRight")) return;
    event.preventDefault();
    const direction = event.key === "ArrowRight" ? 1 : -1;
    setHoverIndex((current) => Math.max(0, Math.min(model.coordinates.length - 1, (current ?? model.coordinates.length - 1) + direction)));
  }

  const idSuffix = `${marketId ?? symbol}-${symbol}`.toLocaleLowerCase("en").replace(/[^a-z0-9-]/g, "-");
  const titleId = `reference-price-chart-${idSuffix}`;
  const gradientId = `reference-price-fill-${idSuffix}`;

  return (
    <section className="chart-panel reference-price-chart" aria-labelledby={titleId}>
      <div className="chart-header">
        <div>
          <span className="section-kicker">{t("Базовый актив", "Underlying asset")} · {symbol.replace("-", "/")}</span>
          <div className="chart-value-row">
            <h2 id={titleId}>{model ? formatPrice(model.currentPrice, localeTag, symbol) : "—"}</h2>
            {model && <span className={delta > 0 ? "positive" : delta < 0 ? "negative" : undefined}>{formatDelta(delta, deltaPercent, localeTag, symbol)}</span>}
          </div>
          <span className={`chart-data-status ${statusTone}`}>{statusCopy}</span>
        </div>
        <div className="reference-chart-controls">
          <span>{providerLabel} · {t("не цена контракта", "not the contract price")}</span>
          <div className="range-picker" role="group" aria-label={t("Период графика базового актива", "Underlying asset chart range")}>
            {rangeOptions.map((item) => <button key={item.value} type="button" className={range === item.value ? "active" : undefined} aria-pressed={range === item.value} onClick={() => selectRange(item.value)}>{t(item.ru, item.en)}</button>)}
          </div>
        </div>
      </div>

      {model ? (
        <div className="main-chart">
          <div className="chart-axis" aria-hidden="true">
            {model.ticks.map((tick) => <span key={tick}>{new Intl.NumberFormat(localeTag, { minimumFractionDigits: 2, maximumFractionDigits: priceFractionDigits(symbol) }).format(tick)}</span>)}
          </div>
          <div className="chart-plot">
            <svg
              viewBox={`0 0 ${CHART_WIDTH} ${CHART_HEIGHT}`}
              role="img"
              tabIndex={0}
              aria-label={t(`Цена ${providerLabel} ${symbol.replace("-", "/")}: сейчас ${formatPrice(model.currentPrice, localeTag, symbol)}, изменение за выбранный период ${formatDelta(delta, deltaPercent, localeTag, symbol)}${model.provisional ? "; линия цены включает предварительную live-цену, это не завершённая свеча" : ""}`, `${providerLabel} ${symbol.replace("-", "/")} price: currently ${formatPrice(model.currentPrice, localeTag, symbol)}, change over selected range ${formatDelta(delta, deltaPercent, localeTag, symbol)}${model.provisional ? "; the price line includes a provisional live price that is not a completed candle" : ""}`)}
              preserveAspectRatio="none"
              onPointerMove={moveTooltip}
              onPointerLeave={() => setHoverIndex(null)}
              onFocus={() => setHoverIndex(model.coordinates.length - 1)}
              onBlur={() => setHoverIndex(null)}
              onKeyDown={navigateTooltip}
            >
              <defs>
                <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor="var(--cyan)" stopOpacity="0.24" />
                  <stop offset="100%" stopColor="var(--cyan)" stopOpacity="0" />
                </linearGradient>
              </defs>
              {model.ticks.map((tick, index) => <line key={tick} x1="0" x2={CHART_WIDTH} y1={(CHART_HEIGHT * index) / 3} y2={(CHART_HEIGHT * index) / 3} className="chart-grid-line" />)}
              {backendMode ? <>
                {model.area && <path d={model.area} fill={`url(#${gradientId})`} />}
                {model.line && <path d={model.line} fill="none" className="reference-price-line" vectorEffect="non-scaling-stroke" />}
                {model.candles.map((candle) => {
                  const bodyTop = Math.min(candle.openY, candle.closeY);
                  const bodyHeight = Math.max(1.5, Math.abs(candle.openY - candle.closeY));
                  return <g
                    key={candle.point.at}
                    className={`reference-candle reference-candle-backdrop ${candle.point.close >= candle.point.open ? "up" : "down"}`}
                  >
                    <line x1={candle.x} x2={candle.x} y1={candle.highY} y2={candle.lowY} />
                    <rect x={candle.x - candle.width / 2} y={bodyTop - (bodyHeight === 1.5 ? 0.75 : 0)} width={candle.width} height={bodyHeight} rx="1" />
                  </g>;
                })}
                {model.lastPricePoint && <circle cx={model.lastPricePoint.x} cy={model.lastPricePoint.y} r={model.provisional ? 5 : 4} className="reference-live-point" />}
              </> : <>
                <path d={model.area} fill={`url(#${gradientId})`} />
                <path d={model.line} fill="none" className="reference-price-line" vectorEffect="non-scaling-stroke" />
                {model.coordinates.length === 1 && <circle cx={model.coordinates[0].x} cy={model.coordinates[0].y} r="5" className="reference-live-point" />}
                {model.coordinates.length > 1 && <circle cx={model.coordinates[model.coordinates.length - 1].x} cy={model.coordinates[model.coordinates.length - 1].y} r="4" className="reference-live-point" />}
              </>}
              {hovered && <>
                <line x1={hovered.x} x2={hovered.x} y1="0" y2={CHART_HEIGHT} className="chart-crosshair" />
                <circle cx={hovered.x} cy={hovered.y} r="5" className="reference-hover-point" />
              </>}
            </svg>
            {hovered && <div className={`chart-tooltip ${hovered.x < 125 ? "align-left" : hovered.x > 595 ? "align-right" : ""}`} style={{ left: `${(hovered.x / CHART_WIDTH) * 100}%`, top: `${Math.max(8, Math.min(78, (hovered.y / CHART_HEIGHT) * 100))}%` }} role="status">
              <span>{providerLabel} · {symbol.replace("-", "/")}</span>
              <strong>{formatPrice(hovered.point.price, localeTag, symbol)}</strong>
              <time dateTime={new Date(hovered.atMs).toISOString()}>{timeReady ? formatTime(hovered.atMs, localeTag) : "—"}</time>
              {isReferencePriceCandle(hovered.point) && <em>
                O {formatPrice(hovered.point.open, localeTag, symbol)} · H {formatPrice(hovered.point.high, localeTag, symbol)}<br />
                L {formatPrice(hovered.point.low, localeTag, symbol)} · C {formatPrice(hovered.point.close, localeTag, symbol)}
              </em>}
              {backendMode && !isReferencePriceCandle(hovered.point) && <em>{t("Предварительная live-цена — не завершённая свеча", "Provisional live price — not a completed candle")}</em>}
            </div>}
            {isRefreshing && <span className="chart-refreshing" role="status"><RefreshCw size={12} /> {t("обновляем", "refreshing")}</span>}
          </div>
          <div className="chart-dates" aria-hidden="true">
            {model.xTicks.map((tick) => <span key={tick}>{timeReady ? formatAxisTime(tick, range, localeTag) : "—"}</span>)}
          </div>
          {error && requestState === "error" && <button type="button" className="chart-inline-error" onClick={() => setRetryRevision((value) => value + 1)}>{error} {t("Повторить", "Retry")}</button>}
        </div>
      ) : isLoading || isWaitingForCandles ? (
        <div className="chart-empty-state chart-loading-state" role="status"><RefreshCw className="spin" size={19} /><strong>{isWaitingForCandles ? t("Ждём завершённую свечу", "Waiting for a completed candle") : t(`Загружаем цену ${symbol.replace("-", "/")}`, `Loading ${symbol.replace("-", "/")} price`)}</strong><p>{isWaitingForCandles ? t("График появится после сохранения первых данных.", "The chart will appear after the first data is stored.") : backendMode ? t("Получаем котировки через наш сервер.", "Fetching quotes through our server.") : t("Получаем публичные котировки Binance Spot.", "Fetching public Binance Spot quotes.")}</p></div>
      ) : (
        <div className="chart-empty-state chart-error-state" role="alert">
          <strong>{error || t(`Котировки ${providerLabel} пока недоступны`, `${providerLabel} quotes are currently unavailable`)}</strong>
          <p>{t("Цена контракта остаётся доступной в соседнем режиме графика.", "The contract price remains available in the adjacent chart mode.")}</p>
          <button type="button" className="button button-ghost" onClick={() => setRetryRevision((value) => value + 1)}>{t("Повторить запрос", "Retry request")}</button>
        </div>
      )}
    </section>
  );
}
