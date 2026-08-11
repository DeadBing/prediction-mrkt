const BINANCE_REST_URL = "https://data-api.binance.vision/api/v3/klines";
const BINANCE_STREAM_URL = "wss://data-stream.binance.vision:443/ws";

export type ReferencePriceSymbol = "BTC-USDT" | "ETH-USDT";
export type ReferencePriceRange = "15m" | "1h" | "4h" | "1d";

export interface ReferencePricePoint {
  at: string;
  price: number;
}

export interface ReferencePriceSnapshot {
  symbol: ReferencePriceSymbol;
  range: ReferencePriceRange;
  endTime: number | null;
  intervalSeconds: number;
  asOf: string;
  points: ReferencePricePoint[];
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
