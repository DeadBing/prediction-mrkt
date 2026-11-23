"use client";

import type {
  MarketHistoryPoint,
  MarketHistoryRange,
  MarketHistorySnapshot,
  MarketOutcomeHistory,
} from "./types";
import { browserApiFetch, browserApiPath } from "./browser-api";

export class MarketHistoryError extends Error {
  constructor(
    message: string,
    public readonly status?: number,
    public readonly retryAfterMs?: number,
  ) {
    super(message);
    this.name = "MarketHistoryError";
  }
}

function parseRetryAfter(value: string | null): number | undefined {
  if (!value) return undefined;
  const seconds = Number(value);
  if (Number.isFinite(seconds) && seconds >= 0) return Math.ceil(seconds * 1_000);
  const retryAt = Date.parse(value);
  return Number.isFinite(retryAt) ? Math.max(0, retryAt - Date.now()) : undefined;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function readString(value: unknown, field: string): string {
  if (typeof value !== "string" || !value.trim()) throw new MarketHistoryError(`Некорректное поле истории: ${field}.`);
  return value;
}

function readNumber(value: unknown, field: string): number {
  if (typeof value !== "number" || !Number.isFinite(value)) throw new MarketHistoryError(`Некорректное поле истории: ${field}.`);
  return value;
}

function readNonNegativeInteger(value: unknown, field: string): number {
  const number = readNumber(value, field);
  if (!Number.isSafeInteger(number) || number < 0) throw new MarketHistoryError(`Некорректное поле истории: ${field}.`);
  return number;
}

function readPriceAtoms(value: unknown, field: string): number {
  const number = readNonNegativeInteger(value, field);
  if (number < 1 || number > 9_999) throw new MarketHistoryError(`Цена вне диапазона: ${field}.`);
  return number;
}

function parsePoint(value: unknown): MarketHistoryPoint {
  if (!isRecord(value)) throw new MarketHistoryError("Некорректная точка истории.");
  const at = readString(value.at, "points.at");
  if (!Number.isFinite(Date.parse(at))) throw new MarketHistoryError("Некорректное время точки истории.");
  if (typeof value.isBaseline !== "boolean") throw new MarketHistoryError("Некорректное поле истории: points.isBaseline.");
  const point: MarketHistoryPoint = {
    at,
    openPriceAtoms: readPriceAtoms(value.openPriceAtoms, "points.openPriceAtoms"),
    highPriceAtoms: readPriceAtoms(value.highPriceAtoms, "points.highPriceAtoms"),
    lowPriceAtoms: readPriceAtoms(value.lowPriceAtoms, "points.lowPriceAtoms"),
    closePriceAtoms: readPriceAtoms(value.closePriceAtoms, "points.closePriceAtoms"),
    volumeAtoms: readNonNegativeInteger(value.volumeAtoms, "points.volumeAtoms"),
    tradeCount: readNonNegativeInteger(value.tradeCount, "points.tradeCount"),
    isBaseline: value.isBaseline,
  };
  if (point.lowPriceAtoms > Math.min(point.openPriceAtoms, point.closePriceAtoms) ||
      point.highPriceAtoms < Math.max(point.openPriceAtoms, point.closePriceAtoms) ||
      point.lowPriceAtoms > point.highPriceAtoms) {
    throw new MarketHistoryError("Некорректный OHLC-диапазон истории.");
  }
  return point;
}

function parseOutcome(value: unknown): MarketOutcomeHistory {
  if (!isRecord(value) || !Array.isArray(value.points)) throw new MarketHistoryError("Некорректная история исхода.");
  const points = value.points.map(parsePoint).sort((left, right) => Date.parse(left.at) - Date.parse(right.at));
  if (new Set(points.map((point) => Date.parse(point.at))).size !== points.length) {
    throw new MarketHistoryError("Backend вернул повторяющиеся временные buckets.");
  }
  if (points.filter((point) => point.isBaseline).length > 1 || points.slice(1).some((point) => point.isBaseline)) {
    throw new MarketHistoryError("Backend вернул baseline в некорректной позиции.");
  }
  return {
    outcomeId: readString(value.outcomeId, "outcomes.outcomeId"),
    initialPriceAtoms: readPriceAtoms(value.initialPriceAtoms, "outcomes.initialPriceAtoms"),
    points,
  };
}

function parseSnapshot(value: unknown, marketId: string, range: MarketHistoryRange): MarketHistorySnapshot {
  if (!isRecord(value) || !Array.isArray(value.outcomes)) throw new MarketHistoryError("Backend вернул некорректную историю рынка.");
  const responseMarketId = readString(value.marketId, "marketId");
  if (responseMarketId.toLocaleLowerCase("en") !== marketId.toLocaleLowerCase("en")) {
    throw new MarketHistoryError("Backend вернул историю другого рынка.");
  }
  if (value.range !== range) throw new MarketHistoryError("Backend вернул историю другого диапазона.");
  const asOf = readString(value.asOf, "asOf");
  const asOfMs = Date.parse(asOf);
  if (!Number.isFinite(asOfMs)) throw new MarketHistoryError("Backend вернул некорректное время истории.");
  if (typeof value.truncated !== "boolean") throw new MarketHistoryError("Некорректное поле истории: truncated.");
  const bucketSeconds = readNonNegativeInteger(value.bucketSeconds, "bucketSeconds");
  if (bucketSeconds === 0) throw new MarketHistoryError("Некорректный размер временного bucket.");

  const outcomes = value.outcomes.map(parseOutcome);
  if (new Set(outcomes.map((outcome) => outcome.outcomeId.toLocaleLowerCase("en"))).size !== outcomes.length) {
    throw new MarketHistoryError("Backend вернул повторяющиеся исходы.");
  }
  if (outcomes.some((outcome) => outcome.points.some((point) => Date.parse(point.at) > asOfMs))) {
    throw new MarketHistoryError("Backend вернул точку истории позднее asOf.");
  }

  return {
    marketId: responseMarketId,
    range,
    bucketSeconds,
    asOf,
    truncated: value.truncated,
    outcomes,
  };
}

export async function fetchMarketHistory(
  marketId: string,
  range: MarketHistoryRange,
  signal: AbortSignal,
): Promise<MarketHistorySnapshot> {
  const response = await browserApiFetch(browserApiPath(`/markets/${encodeURIComponent(marketId)}/history?range=${range}`), {
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
    signal,
  });
  if (!response.ok) {
    throw new MarketHistoryError(
      response.status === 404 ? "История этого рынка не найдена." : "Не удалось загрузить историю цены.",
      response.status,
      response.status === 429 ? parseRetryAfter(response.headers.get("Retry-After")) : undefined,
    );
  }
  return parseSnapshot(await response.json() as unknown, marketId, range);
}
