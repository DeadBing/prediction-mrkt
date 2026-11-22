import { browserApiFetch, browserApiPath } from "./browser-api";

const BINANCE_REST_URL = "https://data-api.binance.vision/api/v3/klines";
const BINANCE_STREAM_URL = "wss://data-stream.binance.vision:443/ws";

export type ReferencePriceSymbol = "BTC-USDT" | "ETH-USDT";
export type RealtimeReferencePriceSymbol = "EUR-USD" | "XAU-USD";
export type ReferencePriceRange = "15m" | "1h" | "4h" | "1d";

export interface ReferencePricePoint {
  at: string;
  price: number;
}

export interface ReferencePriceCandle extends ReferencePricePoint {
  open: number;
  high: number;
  low: number;
  close: number;
}

export const REFERENCE_PRICE_FRESHNESS_MS = 30_000;
export const REFERENCE_PRICE_FUTURE_SKEW_MS = 5_000;
export const REFERENCE_PRICE_TRACE_LIMIT = 3_600;

export interface ReferencePriceSnapshot {
  symbol: string;
  range: ReferencePriceRange;
  endTime: number | null;
  intervalSeconds: number;
  asOf: string;
  points: ReferencePricePoint[];
  ticks: ReferencePricePoint[];
}

export function shouldPollBackendReferenceHistory(observationEnd: number | null, asOf: string | null): boolean {
  if (observationEnd === null || asOf === null) return true;
  const asOfTime = Date.parse(asOf);
  return !Number.isFinite(asOfTime) || asOfTime < observationEnd;
}

interface BackendReferencePricePoint extends ReferencePriceCandle {
  volume: number | null;
}

export class ReferencePriceError extends Error {
  readonly status?: number;

  constructor(message: string, status?: number) {
    super(message);
    this.name = "ReferencePriceError";
    this.status = status;
  }
}

const BINANCE_SYMBOLS: Record<ReferencePriceSymbol, string> = {
  "BTC-USDT": "BTCUSDT",
  "ETH-USDT": "ETHUSDT",
};

const RANGE_CONFIG: Record<ReferencePriceRange, { interval: string; intervalSeconds: number; limit: number }> = {
  "15m": { interval: "1s", intervalSeconds: 1, limit: 900 },
  "1h": { interval: "1m", intervalSeconds: 60, limit: 61 },
  "4h": { interval: "1m", intervalSeconds: 60, limit: 241 },
  "1d": { interval: "5m", intervalSeconds: 300, limit: 289 },
};

const RANGE_DURATION_MS: Record<ReferencePriceRange, number> = {
  "15m": 15 * 60 * 1_000,
  "1h": 60 * 60 * 1_000,
  "4h": 4 * 60 * 60 * 1_000,
  "1d": 24 * 60 * 60 * 1_000,
};

function apiSymbol(symbol: ReferencePriceSymbol): string {
  const value = (BINANCE_SYMBOLS as Record<string, string | undefined>)[symbol];
  if (!value) throw new ReferencePriceError("Поддерживаются только BTC-USDT и ETH-USDT.");
  return value;
}

function rangeConfig(range: ReferencePriceRange) {
  const value = (RANGE_CONFIG as Record<string, (typeof RANGE_CONFIG)[ReferencePriceRange] | undefined>)[range];
  if (!value) throw new ReferencePriceError("Неподдерживаемый диапазон опорной цены.");
  return value;
}

function record(value: unknown, message: string): Record<string, unknown> {
  if (typeof value !== "object" || value === null || Array.isArray(value)) throw new ReferencePriceError(message);
  return value as Record<string, unknown>;
}

function timestamp(value: unknown, field: string): number {
  if (typeof value !== "number" || !Number.isSafeInteger(value) || value < 0 || !Number.isFinite(new Date(value).getTime())) {
    throw new ReferencePriceError(`Некорректное время Binance: ${field}.`);
  }
  return value;
}

function decimal(value: unknown, field: string): number {
  if (typeof value !== "string" || !/^(?:0|[1-9]\d*)(?:\.\d+)?$/.test(value)) {
    throw new ReferencePriceError(`Некорректная цена Binance: ${field}.`);
  }
  const parsed = Number(value);
  if (!Number.isFinite(parsed) || parsed <= 0) throw new ReferencePriceError(`Некорректная цена Binance: ${field}.`);
  return parsed;
}

function prices(openValue: unknown, highValue: unknown, lowValue: unknown, closeValue: unknown) {
  const open = decimal(openValue, "open");
  const high = decimal(highValue, "high");
  const low = decimal(lowValue, "low");
  const close = decimal(closeValue, "close");
  if (low > Math.min(open, close) || high < Math.max(open, close) || low > high) {
    throw new ReferencePriceError("Binance вернул противоречивый OHLC-диапазон.");
  }
  return { close };
}

function parseHistory(value: unknown, config: ReturnType<typeof rangeConfig>): ReferencePricePoint[] {
  if (!Array.isArray(value) || value.length === 0 || value.length > config.limit) {
    throw new ReferencePriceError("Binance вернул некорректное количество свечей.");
  }

  let previousOpenTime: number | undefined;
  return value.map((row, index) => {
    if (!Array.isArray(row) || row.length < 7) throw new ReferencePriceError(`Некорректная свеча Binance: ${index}.`);
    const openTime = timestamp(row[0], `${index}.openTime`);
    const closeTime = timestamp(row[6], `${index}.closeTime`);
    if (closeTime !== openTime + config.intervalSeconds * 1_000 - 1) {
      throw new ReferencePriceError(`Некорректный интервал свечи Binance: ${index}.`);
    }
    if (previousOpenTime !== undefined && openTime !== previousOpenTime + config.intervalSeconds * 1_000) {
      throw new ReferencePriceError("Свечи Binance не образуют непрерывный временной ряд.");
    }
    previousOpenTime = openTime;
    return {
      at: new Date(openTime).toISOString(),
      price: prices(row[1], row[2], row[3], row[4]).close,
    };
  });
}

export function referencePriceHistoryUrl(symbol: ReferencePriceSymbol, range: ReferencePriceRange, endTime?: number): string {
  const config = rangeConfig(range);
  const url = new URL(BINANCE_REST_URL);
  url.searchParams.set("symbol", apiSymbol(symbol));
  url.searchParams.set("interval", config.interval);
  url.searchParams.set("limit", String(config.limit));
  if (endTime !== undefined) {
    if (!Number.isSafeInteger(endTime) || endTime < 0) throw new ReferencePriceError("Некорректная граница истории опорной цены.");
    url.searchParams.set("endTime", String(endTime));
  }
  return url.toString();
}

export function referencePriceStreamUrl(symbol: ReferencePriceSymbol): string {
  return `${BINANCE_STREAM_URL}/${apiSymbol(symbol).toLocaleLowerCase("en")}@kline_1s`;
}

export async function fetchReferencePriceHistory(
  symbol: ReferencePriceSymbol,
  range: ReferencePriceRange,
  signal: AbortSignal,
  endTime?: number,
): Promise<ReferencePriceSnapshot> {
  const config = rangeConfig(range);
  const response = await fetch(referencePriceHistoryUrl(symbol, range, endTime), {
    cache: "no-store",
    headers: { Accept: "application/json" },
    signal,
  });
  if (!response.ok) throw new ReferencePriceError(`Binance вернул HTTP ${response.status}.`, response.status);

  let payload: unknown;
  try {
    payload = await response.json() as unknown;
  } catch {
    throw new ReferencePriceError("Binance вернул некорректный JSON.", response.status);
  }

  const points = parseHistory(payload, config);
  return {
    symbol,
    range,
    endTime: endTime ?? null,
    intervalSeconds: config.intervalSeconds,
    asOf: points[points.length - 1].at,
    points,
    ticks: [],
  };
}

function backendUtc(value: unknown, field: string): { text: string; milliseconds: number } {
  if (typeof value !== "string" || !/(?:Z|\+00:00)$/.test(value)) throw new ReferencePriceError(`Invalid backend reference time: ${field}.`);
  const milliseconds = Date.parse(value);
  if (!Number.isFinite(milliseconds)) throw new ReferencePriceError(`Invalid backend reference time: ${field}.`);
  return { text: new Date(milliseconds).toISOString(), milliseconds };
}

function backendDecimal(value: unknown, field: string): number {
  if (typeof value !== "number" || !Number.isFinite(value) || value <= 0) {
    throw new ReferencePriceError(`Invalid backend reference price: ${field}.`);
  }
  return value;
}

export function realtimeReferencePriceSymbol(symbol: string | null | undefined): RealtimeReferencePriceSymbol | null {
  return symbol === "EUR-USD" || symbol === "XAU-USD" ? symbol : null;
}

export function parseRealtimeReferencePriceEvent(
  value: unknown,
  expectedSymbol: RealtimeReferencePriceSymbol,
  receivedAt = Date.now(),
): ReferencePricePoint {
  const event = record(value, "Invalid realtime reference price event.");
  if (event.provider !== "twelvedata" || event.symbol !== expectedSymbol) {
    throw new ReferencePriceError("Realtime reference price event does not match the selected market.");
  }
  const point = {
    at: backendUtc(event.at, "referencePriceEvent.at").text,
    price: backendDecimal(event.price, "referencePriceEvent.price"),
  };
  if (!isFreshReferencePricePoint(point, receivedAt)) {
    throw new ReferencePriceError("Realtime reference price event is stale or from the future.");
  }
  return point;
}

export function isFreshReferencePricePoint(
  point: ReferencePricePoint | null | undefined,
  now: number,
  maximumAge = REFERENCE_PRICE_FRESHNESS_MS,
): point is ReferencePricePoint {
  if (!point || !Number.isFinite(now) || !Number.isFinite(maximumAge) || maximumAge <= 0) return false;
  const at = Date.parse(point.at);
  const age = now - at;
  return Number.isFinite(at) && age >= -REFERENCE_PRICE_FUTURE_SKEW_MS && age < maximumAge;
}

/**
 * Accumulates observed transient ticks into a bounded last-price trace using the same ordering rules the relay
 * applies: a strictly older provider timestamp is rejected, an equal timestamp keeps the last received price, and
 * nothing is appended when the tick changes neither the timestamp nor the price. The trace stays free of OHLC
 * fields, so the last-price line can never be mistaken for a completed candle.
 */
export function appendReferencePriceTick(
  trace: readonly ReferencePricePoint[],
  point: ReferencePricePoint,
  limit = REFERENCE_PRICE_TRACE_LIMIT,
): readonly ReferencePricePoint[] {
  if (!Number.isSafeInteger(limit) || limit < 1) throw new ReferencePriceError("Invalid reference price trace limit.");
  const at = Date.parse(point.at);
  if (!Number.isFinite(at) || !Number.isFinite(point.price) || point.price <= 0) return trace;

  const last = trace.at(-1);
  if (last) {
    const lastAt = Date.parse(last.at);
    if (at < lastAt) return trace;
    if (at === lastAt) {
      if (last.price === point.price) return trace;
      return [...trace.slice(0, -1), point];
    }
  }
  return [...trace, point].slice(-limit);
}

export function isReferencePriceCandle(point: ReferencePricePoint): point is ReferencePriceCandle {
  const candle = point as Partial<ReferencePriceCandle>;
  return typeof candle.open === "number"
    && typeof candle.high === "number"
    && typeof candle.low === "number"
    && typeof candle.close === "number";
}

function parseBackendTick(value: unknown, index: number): ReferencePricePoint {
  const point = record(value, `Invalid backend reference tick: ${index}.`);
  const at = backendUtc(point.at, `ticks[${index}].at`).text;
  const price = backendDecimal(point.price, `ticks[${index}].price`);
  if (point.open !== undefined || point.high !== undefined || point.low !== undefined || point.close !== undefined) {
    throw new ReferencePriceError(`Backend reference tick ${index} must not carry OHLC fields.`);
  }
  return { at, price };
}

function parseBackendPoint(value: unknown, index: number): BackendReferencePricePoint {
  const point = record(value, `Invalid backend reference candle: ${index}.`);
  const at = backendUtc(point.at, `points[${index}].at`).text;
  const open = backendDecimal(point.open, `points[${index}].open`);
  const high = backendDecimal(point.high, `points[${index}].high`);
  const low = backendDecimal(point.low, `points[${index}].low`);
  const close = backendDecimal(point.close, `points[${index}].close`);
  if (low > Math.min(open, close) || high < Math.max(open, close) || low > high) {
    throw new ReferencePriceError(`Invalid backend OHLC range: ${index}.`);
  }
  if (point.volume !== null && (typeof point.volume !== "number" || !Number.isFinite(point.volume) || point.volume < 0)) {
    throw new ReferencePriceError(`Invalid backend reference volume: ${index}.`);
  }
  return { at, price: close, open, high, low, close, volume: point.volume as number | null };
}

export function backendReferencePriceHistoryUrl(
  marketId: string,
  range: ReferencePriceRange,
  toTime: number = Date.now(),
): string {
  if (!marketId.trim()) throw new ReferencePriceError("Market id is required for backend reference history.");
  if (!Number.isSafeInteger(toTime) || toTime < 0 || !Number.isFinite(new Date(toTime).getTime())) {
    throw new ReferencePriceError("Invalid backend reference history boundary.");
  }
  const duration = (RANGE_DURATION_MS as Record<string, number | undefined>)[range];
  if (!duration) throw new ReferencePriceError("Unsupported backend reference history range.");
  const fromTime = Math.floor(toTime / (15 * 60 * 1_000)) * (15 * 60 * 1_000) - duration;
  const query = new URLSearchParams({
    interval: "15m",
    from: new Date(fromTime).toISOString(),
    to: new Date(toTime).toISOString(),
  });
  return browserApiPath(`/markets/${encodeURIComponent(marketId)}/reference-history?${query.toString()}`);
}

export async function fetchBackendReferencePriceHistory(
  marketId: string,
  symbol: string,
  range: ReferencePriceRange,
  signal: AbortSignal,
  toTime?: number,
): Promise<ReferencePriceSnapshot> {
  const effectiveTo = toTime ?? Date.now();
  const duration = (RANGE_DURATION_MS as Record<string, number | undefined>)[range];
  if (!duration) throw new ReferencePriceError("Unsupported backend reference history range.");
  const fromTime = Math.floor(effectiveTo / (15 * 60 * 1_000)) * (15 * 60 * 1_000) - duration;
  const response = await browserApiFetch(backendReferencePriceHistoryUrl(marketId, range, effectiveTo), {
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
    signal,
  });
  if (!response.ok) throw new ReferencePriceError(`Reference history backend returned HTTP ${response.status}.`, response.status);

  let payload: unknown;
  try {
    payload = await response.json() as unknown;
  } catch {
    throw new ReferencePriceError("Reference history backend returned invalid JSON.", response.status);
  }
  const snapshot = record(payload, "Reference history backend returned an invalid response.");
  if (typeof snapshot.marketId !== "string" || snapshot.marketId.toLocaleLowerCase("en") !== marketId.toLocaleLowerCase("en")) {
    throw new ReferencePriceError("Reference history backend returned a different market.");
  }
  if (typeof snapshot.provider !== "string" || snapshot.provider.toLocaleLowerCase("en") !== "twelvedata") {
    throw new ReferencePriceError("Reference history backend returned a different provider.");
  }
  if (typeof snapshot.symbol !== "string" || snapshot.symbol.toLocaleUpperCase("en") !== symbol.toLocaleUpperCase("en")) {
    throw new ReferencePriceError("Reference history backend returned a different symbol.");
  }
  if (snapshot.interval !== "15m" || !Array.isArray(snapshot.points)) {
    throw new ReferencePriceError("Reference history backend returned an invalid interval or point list.");
  }
  if (snapshot.ticks !== undefined && !Array.isArray(snapshot.ticks)) {
    throw new ReferencePriceError("Reference history backend returned an invalid tick list.");
  }
  const asOf = backendUtc(snapshot.asOf, "asOf");
  const candles = snapshot.points.map(parseBackendPoint);
  let previousAt: number | undefined;
  for (const [index, candle] of candles.entries()) {
    const at = backendUtc(candle.at, `points[${index}].at`).milliseconds;
    if (at < fromTime || at >= effectiveTo || at % (15 * 60 * 1_000) !== 0 || (previousAt !== undefined && at <= previousAt)) {
      throw new ReferencePriceError("Reference history backend returned out-of-range or unordered candles.");
    }
    previousAt = at;
  }
  const ticks = (snapshot.ticks ?? []).map(parseBackendTick);
  let previousTickAt: number | undefined;
  for (const [index, tick] of ticks.entries()) {
    const at = backendUtc(tick.at, `ticks[${index}].at`).milliseconds;
    if (at < fromTime || at >= effectiveTo || (previousTickAt !== undefined && at <= previousTickAt)) {
      throw new ReferencePriceError("Reference history backend returned out-of-range or unordered ticks.");
    }
    previousTickAt = at;
  }

  return {
    symbol,
    range,
    endTime: toTime ?? null,
    intervalSeconds: 15 * 60,
    asOf: asOf.text,
    points: candles.map((point) => ({
      at: point.at,
      price: point.close,
      open: point.open,
      high: point.high,
      low: point.low,
      close: point.close,
    })),
    ticks,
  };
}

export function parseReferencePriceStreamEvent(value: unknown, symbol: ReferencePriceSymbol): ReferencePricePoint {
  let payload: unknown = value;
  if (typeof value === "string") {
    try {
      payload = JSON.parse(value) as unknown;
    } catch {
      throw new ReferencePriceError("Binance stream вернул некорректный JSON.");
    }
  }

  const event = record(payload, "Некорректное событие Binance stream.");
  const expectedSymbol = apiSymbol(symbol);
  if (event.e !== "kline" || event.s !== expectedSymbol) throw new ReferencePriceError("Событие Binance не соответствует выбранному рынку.");
  timestamp(event.E, "eventTime");

  const kline = record(event.k, "Событие Binance не содержит свечу.");
  if (kline.s !== expectedSymbol || kline.i !== "1s") throw new ReferencePriceError("Событие Binance содержит неверный символ или интервал.");
  const openTime = timestamp(kline.t, "kline.openTime");
  const closeTime = timestamp(kline.T, "kline.closeTime");
  if (closeTime !== openTime + 999) throw new ReferencePriceError("Binance stream вернул неверный интервал свечи.");

  return {
    at: new Date(openTime).toISOString(),
    price: prices(kline.o, kline.h, kline.l, kline.c).close,
  };
}
