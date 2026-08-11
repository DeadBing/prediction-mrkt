"use client";

import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from "react";
import { RefreshCw } from "lucide-react";
import { fetchMarketHistory, MarketHistoryError } from "@/lib/market-history";
import type {
  MarketHistoryPoint,
  MarketHistoryRange,
  MarketHistorySnapshot,
  MarketOutcomeHistory,
  Outcome,
  PricePoint,
} from "@/lib/types";
import { useBrowserTimeReady } from "./local-date-time";

const CHART_WIDTH = 720;
const CHART_HEIGHT = 240;
const HISTORY_COALESCE_MS = 250;
const HISTORY_MAX_WAIT_MS = 2_000;
const HISTORY_MIN_REQUEST_INTERVAL_MS = 2_000;
const HISTORY_RATE_LIMIT_BACKOFF_MS = 4_000;
const rangeDurations: Partial<Record<MarketHistoryRange, number>> = {
  "1h": 60 * 60 * 1_000,
  "1d": 24 * 60 * 60 * 1_000,
  "1w": 7 * 24 * 60 * 60 * 1_000,
  "1mo": 30 * 24 * 60 * 60 * 1_000,
};
const rangeOptions: Array<{ value: MarketHistoryRange; label: string }> = [
  { value: "1h", label: "1Ч" },
  { value: "1d", label: "1Д" },
  { value: "1w", label: "1Н" },
  { value: "1mo", label: "1М" },
  { value: "all", label: "ВСЁ" },
];
const volumeFormatter = new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 2 });

interface ChartDatum {
  at: string;
  atMs: number;
  plotAtMs: number;
  open: number;
  high: number;
  low: number;
  close: number;
  volumeAtoms: number;
  tradeCount: number;
  isBaseline: boolean;
  isCarry: boolean;
  isMock: boolean;
}

interface ChartCoordinate {
  datum: ChartDatum;
  x: number;
  y: number;
}

interface ChartModel {
  points: ChartDatum[];
  coordinates: ChartCoordinate[];
  line: string;
  area: string;
  carryLine: string;
  ticks: number[];
  xTicks: number[];
  currentPrice: number;
  hasTrades: boolean;
  baselineOnly: boolean;
  isInitialBaseline: boolean;
  asOfMs: number;
}

type RequestState = "idle" | "loading" | "refreshing" | "ready" | "error";

function atomsToProbability(value: number): number {
  return value / 100;
}

function formatProbabilityValue(value: number): string {
  return `${new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 2 }).format(value)}%`;
}

function formatDelta(value: number): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${new Intl.NumberFormat("ru-RU", { maximumFractionDigits: 2 }).format(value)} п.п.`;
}

function formatVolume(value: number): string {
  return `${volumeFormatter.format(value / 10_000)} VUSD`;
}

function formatTooltipTime(value: number): string {
  return new Intl.DateTimeFormat("ru-RU", {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    timeZoneName: "short",
  }).format(new Date(value));
}

function formatAxisTime(value: number, range: MarketHistoryRange): string {
  if (range === "1h" || range === "1d") {
    return new Intl.DateTimeFormat("ru-RU", {
      hour: "2-digit",
      minute: "2-digit",
    }).format(new Date(value));
  }
  return new Intl.DateTimeFormat("ru-RU", {
    day: "numeric",
    month: "short",
    ...(range === "all" ? { year: "2-digit" as const } : {}),
  }).format(new Date(value));
}

function niceStep(value: number): number {
  if (value <= 0) return 1;
  const exponent = Math.floor(Math.log10(value));
  const fraction = value / 10 ** exponent;
  const niceFraction = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
  return niceFraction * 10 ** exponent;
}

function makeYScale(points: ChartDatum[]) {
  const values = points.flatMap((point) => [point.low, point.high]);
  const rawMin = Math.min(...values);
  const rawMax = Math.max(...values);
  const rawSpan = Math.max(0.5, rawMax - rawMin);
  const padding = Math.max(0.5, rawSpan * 0.12);
  const step = niceStep((rawSpan + padding * 2) / 3);
  let min = Math.max(0, Math.floor((rawMin - padding) / step) * step);
  let max = Math.min(100, Math.ceil((rawMax + padding) / step) * step);
  if (max - min < step) {
    min = Math.max(0, min - step);
    max = Math.min(100, max + step);
  }
  if (max <= min) {
    min = Math.max(0, rawMin - 1);
    max = Math.min(100, rawMax + 1);
  }
  const span = Math.max(0.01, max - min);
  const ticks = Array.from({ length: 4 }, (_, index) => max - (span * index) / 3);
  return { min, max, span, ticks };
}

function stepPath(coordinates: ChartCoordinate[]): string {
  if (!coordinates.length) return "";
  let path = `M${coordinates[0].x.toFixed(1)},${coordinates[0].y.toFixed(1)}`;
  for (let index = 1; index < coordinates.length; index++) {
    const previous = coordinates[index - 1];
    const current = coordinates[index];
    path += ` L${current.x.toFixed(1)},${previous.y.toFixed(1)} L${current.x.toFixed(1)},${current.y.toFixed(1)}`;
  }
  return path;
}

function chartRangeStart(asOfMs: number, range: MarketHistoryRange, firstPointMs: number, bucketSeconds: number): number {
  const duration = rangeDurations[range];
  const requestedStart = duration ? asOfMs - duration : firstPointMs;
  const actualStart = Math.max(requestedStart, firstPointMs);
  if (actualStart < asOfMs) return actualStart;
  return asOfMs - Math.max(bucketSeconds * 1_000, 60 * 60 * 1_000);
}

function appendCarry(points: ChartDatum[], asOfMs: number, range: MarketHistoryRange, bucketSeconds: number): ChartDatum[] {
  if (!points.length) return points;
  const next = points.map((point) => ({ ...point }));
  const last = next[next.length - 1];
  const needsBaselineCarry = next.length === 1 && last.isBaseline;
  if (needsBaselineCarry && last.plotAtMs >= asOfMs) {
    last.plotAtMs = chartRangeStart(asOfMs, range, last.plotAtMs, bucketSeconds);
  }
  if (last.atMs < asOfMs || needsBaselineCarry) {
    next.push({
      ...last,
      at: new Date(asOfMs).toISOString(),
      atMs: asOfMs,
      plotAtMs: asOfMs,
      open: last.close,
      high: last.close,
      low: last.close,
      volumeAtoms: 0,
      tradeCount: 0,
      isBaseline: false,
      isCarry: true,
    });
  }
  return next;
}

function liveDatum(point: MarketHistoryPoint): ChartDatum {
  const atMs = Date.parse(point.at);
  const isCarry = !point.isBaseline && point.tradeCount === 0;
  return {
    at: point.at,
    atMs,
    plotAtMs: atMs,
    open: atomsToProbability(point.openPriceAtoms),
    high: atomsToProbability(point.highPriceAtoms),
    low: atomsToProbability(point.lowPriceAtoms),
    close: atomsToProbability(point.closePriceAtoms),
    volumeAtoms: point.isBaseline || isCarry ? 0 : point.volumeAtoms,
    tradeCount: point.isBaseline ? 0 : point.tradeCount,
    isBaseline: point.isBaseline,
    isCarry,
    isMock: false,
  };
}

function filterMockHistory(history: PricePoint[], range: MarketHistoryRange) {
  const sorted = history
    .filter((point) => Number.isFinite(Date.parse(point.at)) && Number.isFinite(point.value))
    .slice()
    .sort((left, right) => Date.parse(left.at) - Date.parse(right.at));
  if (!sorted.length) return { points: [] as ChartDatum[], asOfMs: Date.now(), initialPrice: 0 };
  const asOfMs = Date.parse(sorted[sorted.length - 1].at);
  const duration = rangeDurations[range];
  let selected = sorted;
  if (duration) {
    const from = asOfMs - duration;
    const baseline = sorted.filter((point) => Date.parse(point.at) < from).at(-1);
    selected = sorted.filter((point) => Date.parse(point.at) >= from);
    if (baseline) selected = [baseline, ...selected];
    if (!selected.length) selected = [sorted[sorted.length - 1]];
  }
  const points = selected.map((point, index) => {
    const atMs = Date.parse(point.at);
    return {
      at: point.at,
      atMs,
      plotAtMs: atMs,
      open: point.value,
      high: point.value,
      low: point.value,
      close: point.value,
      volumeAtoms: 0,
      tradeCount: 0,
      isBaseline: index === 0,
      isCarry: false,
      isMock: true,
    } satisfies ChartDatum;
  });
  return { points, asOfMs, initialPrice: sorted[0].value };
}

function buildChartModel(
  outcome: Outcome,
  range: MarketHistoryRange,
  liveHistory: MarketOutcomeHistory | undefined,
  snapshot: MarketHistorySnapshot | null,
  mockHistory: PricePoint[],
  liveMode: boolean,
): ChartModel | null {
  let points: ChartDatum[];
  let asOfMs: number;
  let initialPrice: number;
  let bucketSeconds: number;

  if (liveMode) {
    if (!snapshot || !liveHistory) return null;
    asOfMs = Date.parse(snapshot.asOf);
    initialPrice = atomsToProbability(liveHistory.initialPriceAtoms);
    bucketSeconds = snapshot.bucketSeconds;
    points = liveHistory.points.map(liveDatum);
  } else {
    const mock = filterMockHistory(mockHistory, range);
    points = mock.points;
    asOfMs = mock.asOfMs;
    initialPrice = mock.initialPrice || outcome.probability;
    bucketSeconds = 60;
  }

  if (!points.length) return null;
  const rawPoints = points;
  const baselineOnly = rawPoints.every((point) => point.isBaseline);
  const hasTrades = rawPoints.some((point) => !point.isBaseline && point.tradeCount > 0);
  const isInitialBaseline = !hasTrades && rawPoints[0].isBaseline && Math.abs(rawPoints[0].close - initialPrice) < 0.001;
  const firstActualPointMs = Math.min(...rawPoints.map((point) => point.atMs));
  points = appendCarry(rawPoints, asOfMs, range, bucketSeconds);
  const xMin = chartRangeStart(asOfMs, range, firstActualPointMs, bucketSeconds);
  const xMax = Math.max(asOfMs, xMin + 1);
  const xSpan = xMax - xMin;
  const yScale = makeYScale(points);
  const coordinates = points.map((datum) => ({
    datum,
    x: Math.max(0, Math.min(CHART_WIDTH, ((datum.plotAtMs - xMin) / xSpan) * CHART_WIDTH)),
    y: CHART_HEIGHT - ((datum.close - yScale.min) / yScale.span) * CHART_HEIGHT,
  }));
  const carryCoordinate = coordinates.at(-1)?.datum.isCarry ? coordinates.at(-1) : undefined;
  const lineCoordinates = carryCoordinate ? coordinates.slice(0, -1) : coordinates;
  const line = stepPath(lineCoordinates);
  const fullLine = stepPath(coordinates);
  const area = fullLine
    ? `${fullLine} L${coordinates.at(-1)!.x.toFixed(1)},${CHART_HEIGHT} L${coordinates[0].x.toFixed(1)},${CHART_HEIGHT} Z`
    : "";
  const carryLine = carryCoordinate && coordinates.length > 1
    ? `M${coordinates.at(-2)!.x.toFixed(1)},${coordinates.at(-2)!.y.toFixed(1)} L${carryCoordinate.x.toFixed(1)},${carryCoordinate.y.toFixed(1)}`
    : "";
  return {
    points,
    coordinates,
    line,
    area,
    carryLine,
    ticks: yScale.ticks,
    xTicks: Array.from({ length: 4 }, (_, index) => xMin + (xSpan * index) / 3),
    currentPrice: points.at(-1)?.close ?? initialPrice,
    hasTrades,
    baselineOnly,
    isInitialBaseline,
    asOfMs,
  };
}

export function ProbabilityChart({
  marketId,
  outcome,
  mockHistory,
  liveMode,
  lastTradeSequence,
  historyRefreshRevision,
}: {
  marketId: string;
  outcome: Outcome;
  mockHistory: PricePoint[];
  liveMode: boolean;
  lastTradeSequence: number;
  historyRefreshRevision: number;
}) {
  const timeReady = useBrowserTimeReady();
  const [range, setRange] = useState<MarketHistoryRange>("1d");
  const [snapshot, setSnapshot] = useState<MarketHistorySnapshot | null>(null);
  const [requestState, setRequestState] = useState<RequestState>(liveMode ? "loading" : "idle");
  const [error, setError] = useState("");
  const [hoverIndex, setHoverIndex] = useState<number | null>(null);
  const loadedRequestRef = useRef("");
  const historyRefreshRef = useRef<(() => void) | null>(null);
  const lastRequestStartedAtRef = useRef<number | null>(null);

  useEffect(() => {
    if (!liveMode) {
      historyRefreshRef.current = null;
      return;
    }

    const requestKey = `${marketId.toLocaleLowerCase("en")}:${range}`;
    let disposed = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let fetchController: AbortController | undefined;
    let inFlight = false;
    let pendingSince: number | undefined;
    let trailingDueAt: number | undefined;
    let backoffUntil = 0;
    let consecutiveRateLimits = 0;

    const clearTimer = () => {
      if (timer) clearTimeout(timer);
      timer = undefined;
    };

    const nextDueAt = () => {
      if (pendingSince === undefined || trailingDueAt === undefined) return undefined;
      const lastStartedAt = lastRequestStartedAtRef.current;
      const rateDueAt = lastStartedAt === null ? 0 : lastStartedAt + HISTORY_MIN_REQUEST_INTERVAL_MS;
      const pendingDeadline = pendingSince + HISTORY_MAX_WAIT_MS;
      const cadenceDeadline = lastStartedAt !== null && pendingSince <= rateDueAt
        ? rateDueAt
        : pendingDeadline;
      return Math.max(
        Math.min(trailingDueAt, pendingDeadline, cadenceDeadline),
        rateDueAt,
        backoffUntil,
      );
    };

    const schedulePending = () => {
      if (disposed || inFlight || pendingSince === undefined) return;
      clearTimer();
      const dueAt = nextDueAt();
      if (dueAt === undefined) return;
      timer = setTimeout(() => {
        timer = undefined;
        void runFetch();
      }, Math.max(0, dueAt - Date.now()));
    };

    const signalRefresh = () => {
      if (disposed) return;
      const now = Date.now();
      pendingSince ??= now;
      trailingDueAt = now + HISTORY_COALESCE_MS;
      schedulePending();
    };

    const runFetch = async () => {
      if (disposed || inFlight || pendingSince === undefined) return;
      const dueAt = nextDueAt();
      if (dueAt !== undefined && dueAt > Date.now()) {
        schedulePending();
        return;
      }

      pendingSince = undefined;
      trailingDueAt = undefined;
      inFlight = true;
      lastRequestStartedAtRef.current = Date.now();
      const controller = new AbortController();
      fetchController = controller;
      setRequestState(loadedRequestRef.current === requestKey ? "refreshing" : "loading");
      setError("");

      try {
        const payload = await fetchMarketHistory(marketId, range, controller.signal);
        if (disposed || controller.signal.aborted) return;
        consecutiveRateLimits = 0;
        backoffUntil = 0;
        loadedRequestRef.current = requestKey;
        setSnapshot(payload);
        setRequestState("ready");
      } catch (fetchError: unknown) {
        if (disposed || controller.signal.aborted) return;
        if (fetchError instanceof MarketHistoryError && fetchError.status === 429) {
          consecutiveRateLimits += 1;
          const fallbackBackoff = Math.min(
            HISTORY_RATE_LIMIT_BACKOFF_MS * 2 ** (consecutiveRateLimits - 1),
            60_000,
          );
          backoffUntil = Date.now() + Math.max(fetchError.retryAfterMs ?? fallbackBackoff, HISTORY_MIN_REQUEST_INTERVAL_MS);
          setError("");
          setRequestState(loadedRequestRef.current === requestKey ? "ready" : "loading");
          signalRefresh();
        } else {
          consecutiveRateLimits = 0;
          backoffUntil = 0;
          setError(fetchError instanceof MarketHistoryError ? fetchError.message : "Не удалось загрузить историю цены.");
          setRequestState("error");
        }
      } finally {
        if (fetchController === controller) fetchController = undefined;
        inFlight = false;
        schedulePending();
      }
    };

    historyRefreshRef.current = signalRefresh;
    // Initial load shares the same window with a fast first JoinMarket revision.
    signalRefresh();

    return () => {
      disposed = true;
      clearTimer();
      fetchController?.abort();
      if (historyRefreshRef.current === signalRefresh) historyRefreshRef.current = null;
    };
  }, [liveMode, marketId, range]);

  useEffect(() => {
    if (!liveMode) return;
    historyRefreshRef.current?.();
  }, [liveMode, lastTradeSequence, historyRefreshRevision]);

  const activeSnapshot = liveMode && snapshot?.range === range && snapshot.marketId.toLocaleLowerCase("en") === marketId.toLocaleLowerCase("en") ? snapshot : null;
  const liveHistory = activeSnapshot?.outcomes.find((item) => item.outcomeId.toLocaleLowerCase("en") === outcome.id.toLocaleLowerCase("en"));
  const model = useMemo(
    () => buildChartModel(outcome, range, liveHistory, activeSnapshot, mockHistory, liveMode),
    [activeSnapshot, liveHistory, liveMode, mockHistory, outcome, range],
  );
  const hovered = hoverIndex === null ? undefined : model?.coordinates[hoverIndex];
  const delta = model ? model.currentPrice - model.points[0].close : 0;
  const isLoading = liveMode && (!activeSnapshot || requestState === "loading");
  const isRefreshing = liveMode && requestState === "refreshing";
  const missingOutcome = Boolean(activeSnapshot && !liveHistory);

  function selectRange(nextRange: MarketHistoryRange) {
    if (nextRange === range) return;
    setRange(nextRange);
    setHoverIndex(null);
    setError("");
    if (liveMode) setRequestState("loading");
  }

  function retry() {
    setError("");
    historyRefreshRef.current?.();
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

  const statusCopy = isLoading
    ? "загружаем реальные сделки"
    : !liveMode
      ? "демо-ряд · локальные mock-данные"
      : model && !model.hasTrades
        ? model.isInitialBaseline ? "сделок пока нет · стартовая оценка" : "сделок за период нет · последняя известная цена"
        : activeSnapshot?.truncated
          ? "показана доступная часть истории"
          : model
            ? `bucket ${activeSnapshot!.bucketSeconds >= 60 ? `${Math.round(activeSnapshot!.bucketSeconds / 60)} мин` : `${activeSnapshot!.bucketSeconds} сек`} · на ${timeReady ? formatTooltipTime(model.asOfMs) : "—"}`
            : "история недоступна";

  return (
    <section className="chart-panel" aria-labelledby="probability-chart-title">
      <div className="chart-header">
        <div>
          <span className="section-kicker">Цена последней сделки · {outcome.shortLabel}</span>
          <div className="chart-value-row">
            <h2 id="probability-chart-title">{formatProbabilityValue(model?.currentPrice ?? outcome.probability)}</h2>
            {model && (!liveMode || model.hasTrades) && !model.baselineOnly
              ? <span className={delta >= 0 ? "positive" : "negative"}>{formatDelta(delta)}</span>
              : <span>{isLoading ? "загрузка истории" : "без изменения"}</span>}
          </div>
          <span className={`chart-data-status ${liveMode ? "live" : "mock"}`}>{statusCopy}</span>
        </div>
        <div className="range-picker" role="group" aria-label="Период графика">
          {rangeOptions.map((item) => (
            <button key={item.value} type="button" className={range === item.value ? "active" : undefined} aria-pressed={range === item.value} onClick={() => selectRange(item.value)}>{item.label}</button>
          ))}
        </div>
      </div>

      {model ? (
        <div className="main-chart">
          <div className="chart-axis" aria-hidden="true">
            {model.ticks.map((tick) => <span key={tick}>{formatProbabilityValue(tick)}</span>)}
          </div>
          <div className="chart-plot">
            <svg
              viewBox={`0 0 ${CHART_WIDTH} ${CHART_HEIGHT}`}
              role="img"
              tabIndex={0}
              aria-label={`История цены исполненных контрактов исхода ${outcome.label}: сейчас ${formatProbabilityValue(model.currentPrice)}`}
              preserveAspectRatio="none"
              onPointerMove={moveTooltip}
              onPointerLeave={() => setHoverIndex(null)}
              onFocus={() => setHoverIndex(model.coordinates.length - 1)}
              onBlur={() => setHoverIndex(null)}
              onKeyDown={navigateTooltip}
            >
              <defs>
                <linearGradient id="probability-chart-fill" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor={outcome.color} stopOpacity="0.25" />
                  <stop offset="100%" stopColor={outcome.color} stopOpacity="0" />
                </linearGradient>
              </defs>
              {model.ticks.map((tick, index) => <line key={tick} x1="0" x2={CHART_WIDTH} y1={(CHART_HEIGHT * index) / 3} y2={(CHART_HEIGHT * index) / 3} className="chart-grid-line" />)}
              <path d={model.area} fill="url(#probability-chart-fill)" />
              <path d={model.line} fill="none" stroke={outcome.color} strokeWidth="3" vectorEffect="non-scaling-stroke" className="chart-price-line" />
              {model.carryLine && <path d={model.carryLine} fill="none" stroke={outcome.color} strokeWidth="2" strokeDasharray="5 5" vectorEffect="non-scaling-stroke" className="chart-carry-line" />}
              {model.coordinates.length === 1 && <circle cx={model.coordinates[0].x} cy={model.coordinates[0].y} r="5" fill={outcome.color} />}
              {hovered && <>
                <line x1={hovered.x} x2={hovered.x} y1="0" y2={CHART_HEIGHT} className="chart-crosshair" />
                <circle cx={hovered.x} cy={hovered.y} r="5" fill={outcome.color} stroke="#0a0d0f" strokeWidth="2" />
              </>}
            </svg>
            {hovered && (
              <div
                className={`chart-tooltip ${hovered.x < 125 ? "align-left" : hovered.x > 595 ? "align-right" : ""}`}
                style={{ left: `${(hovered.x / CHART_WIDTH) * 100}%`, top: `${Math.max(8, Math.min(78, (hovered.y / CHART_HEIGHT) * 100))}%` }}
                role="status"
              >
                <span>{hovered.datum.isCarry ? "Последняя известная цена" : hovered.datum.isBaseline ? model.isInitialBaseline ? "Стартовая оценка" : "Цена на начало периода" : hovered.datum.isMock ? "Демо-точка" : "Закрытие bucket"}</span>
                <strong>{formatProbabilityValue(hovered.datum.close)}</strong>
                <time dateTime={hovered.datum.at}>{timeReady ? formatTooltipTime(hovered.datum.atMs) : "—"}</time>
                <em>Объём {formatVolume(hovered.datum.volumeAtoms)} · сделок {hovered.datum.tradeCount}</em>
              </div>
            )}
            {isRefreshing && <span className="chart-refreshing" role="status"><RefreshCw size={12} /> обновляем</span>}
          </div>
          <div className="chart-dates" aria-hidden="true">
            {model.xTicks.map((tick) => <span key={tick}>{timeReady ? formatAxisTime(tick, range) : "—"}</span>)}
          </div>
          {error && requestState === "error" && <button type="button" className="chart-inline-error" onClick={retry}>{error} Повторить</button>}
        </div>
      ) : isLoading ? (
        <div className="chart-empty-state chart-loading-state" role="status"><RefreshCw className="spin" size={19} /><strong>Загружаем историю цены</strong><p>Получаем реальные сделки выбранного диапазона.</p></div>
      ) : (
        <div className="chart-empty-state chart-error-state" role="alert">
          <strong>{missingOutcome ? "История выбранного исхода отсутствует" : error || "История цены пока недоступна"}</strong>
          <p>{missingOutcome ? "Backend не вернул outcome в ответе истории." : "Текущая оценка остаётся доступной, но временной ряд загрузить не удалось."}</p>
          {liveMode && <button type="button" className="button button-ghost" onClick={retry}>Повторить запрос</button>}
        </div>
      )}
    </section>
  );
}
