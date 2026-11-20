import { REFERENCE_PRICE_FRESHNESS_MS } from "./reference-price";
import type { MarketSummary } from "./types";

export interface HourlyReferencePoint {
  /** Epoch milliseconds, UTC. */
  at: number;
  price: number;
}

/** Decimal places a reference quote is shown with: five for major FX pairs, three for JPY quotes, two otherwise. */
export function priceFractionDigits(symbol: string): number {
  const quote = symbol.split("-").at(-1) ?? "";
  return quote === "JPY" ? 3 : /^(?:EUR|GBP|AUD|USD)-/.test(symbol) ? 5 : 2;
}

export type HourlyReferenceSource =
  | { provider: "binance"; symbol: "BTC-USDT" | "ETH-USDT" }
  /** `realtime` is true only for the symbols that have live ticks over the hub (EUR-USD, XAU-USD). */
  | { provider: "twelvedata"; symbol: string; realtime: boolean };

/**
 * `idle`: the market is outside its own window (not a feed failure).
 * `empty`: the feed responded cleanly, but no quotes have fallen inside the current window yet.
 */
export type HourlyReferenceState = "idle" | "loading" | "empty" | "live" | "stale" | "unavailable";

export interface HourlyReferenceSeries {
  state: HourlyReferenceState;
  points: HourlyReferencePoint[];
  last: HourlyReferencePoint | null;
}

export interface HourlyReferenceEntry {
  failed: boolean;
  points: HourlyReferencePoint[];
}

/**
 * Eligibility for the home-card current-hour underlying mini-chart: only hourly (`1h`) price-direction markets
 * with a frozen strike. Longer Forex/CFD windows (`1d`, `1mo`, `1y`) keep their full interactive chart on the
 * market page rather than fetching a misleading 1-hour slice on home.
 */
export function hourlyReferenceSource(
  market: Pick<MarketSummary, "kind" | "strikePrice" | "reference">,
): HourlyReferenceSource | null {
  if (market.kind !== "price_direction" || market.strikePrice == null || !market.reference) return null;
  if (market.reference.interval.trim().toLocaleLowerCase("en") !== "1h") return null;
  const provider = market.reference.provider.toLocaleLowerCase("en");
  const symbol = market.reference.symbol;
  if (provider === "binance" && (symbol === "BTC-USDT" || symbol === "ETH-USDT")) return { provider: "binance", symbol };
  if (provider === "twelvedata" && symbol) {
    return { provider: "twelvedata", symbol, realtime: symbol === "EUR-USD" || symbol === "XAU-USD" };
  }
  return null;
}

/** Resolves a stored fetch result into a card-ready series without ever looping on an empty loaded window. */
export function resolveHourlyReferenceSeries(
  entry: HourlyReferenceEntry | undefined,
  options: { idle: boolean; clock: number | null },
): HourlyReferenceSeries {
  if (options.idle) return { state: "idle", points: [], last: null };
  if (!entry) return { state: "loading", points: [], last: null };
  if (entry.failed) return { state: "unavailable", points: [], last: null };
  const points = entry.points;
  const last = points.length > 0 ? points[points.length - 1] : null;
  if (!last) return { state: "empty", points: [], last: null };
  const state: HourlyReferenceState = options.clock !== null && referenceFreshness(last.at, options.clock) === "stale"
    ? "stale"
    : "live";
  return { state, points, last };
}

const DAY_MS = 24 * 60 * 60 * 1_000;
const YEAR_LIKE_MS = 300 * DAY_MS;

/** Legend timestamp format for a window timeline: HH:MM for intraday windows, dates for day/month/year windows. */
export function windowLegendDateTimeOptions(
  startMilliseconds: number,
  endMilliseconds: number,
): Intl.DateTimeFormatOptions {
  const span = endMilliseconds - startMilliseconds;
  if (!Number.isFinite(span) || span < DAY_MS) return { hour: "2-digit", minute: "2-digit" };
  if (span >= YEAR_LIKE_MS) return { day: "numeric", month: "short", year: "2-digit" };
  return { day: "numeric", month: "short" };
}

/** Keeps opensAt <= at < closesAt, sorted ascending, one point per timestamp (the last one given wins). */
export function pointsInWindow(
  points: readonly HourlyReferencePoint[],
  opensAt: number,
  closesAt: number,
): HourlyReferencePoint[] {
  const byTime = new Map<number, HourlyReferencePoint>();
  for (const point of points) {
    if (!Number.isFinite(point.at) || !Number.isFinite(point.price)) continue;
    if (point.at >= opensAt && point.at < closesAt) byTime.set(point.at, point);
  }
  return [...byTime.values()].sort((left, right) => left.at - right.at);
}

/** Evenly samples at most maxPoints points and always keeps the first and the last one. */
export function downsampleForSparkline(
  points: readonly HourlyReferencePoint[],
  maxPoints = 60,
): HourlyReferencePoint[] {
  if (points.length <= maxPoints) return [...points];
  if (maxPoints < 2) return maxPoints === 1 ? [points[points.length - 1]] : [];
  const step = (points.length - 1) / (maxPoints - 1);
  const result: HourlyReferencePoint[] = [];
  for (let index = 0; index < maxPoints - 1; index += 1) result.push(points[Math.round(index * step)]);
  result.push(points[points.length - 1]);
  return result;
}

/**
 * The hourly contract resolves Close > Strike to UP; equality belongs to NOT_UP.
 * Equality is therefore reported as "at", never as "above".
 */
export function strikeComparison(lastPrice: number, strike: number): { difference: number; side: "above" | "at" | "below" } {
  const difference = lastPrice - strike;
  return { difference, side: difference > 0 ? "above" : difference < 0 ? "below" : "at" };
}

/** A point exactly REFERENCE_PRICE_FRESHNESS_MS old is already stale, matching isFreshReferencePricePoint. */
export function referenceFreshness(lastPointAt: number | null, now: number): "fresh" | "stale" {
  if (lastPointAt === null || !Number.isFinite(lastPointAt) || !Number.isFinite(now)) return "stale";
  return now - lastPointAt < REFERENCE_PRICE_FRESHNESS_MS ? "fresh" : "stale";
}
