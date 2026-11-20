import assert from "node:assert/strict";
import { REFERENCE_PRICE_FRESHNESS_MS } from "./reference-price";
import {
  downsampleForSparkline,
  hourlyReferenceSource,
  pointsInWindow,
  priceFractionDigits,
  referenceFreshness,
  resolveHourlyReferenceSeries,
  strikeComparison,
  windowLegendDateTimeOptions,
} from "./hourly-reference";

const base = { kind: "price_direction" as const, strikePrice: 100 };
const ref = (provider: string, symbol: string, interval = "1h") => ({ provider, symbol, interval });

assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("binance", "BTC-USDT") }), { provider: "binance", symbol: "BTC-USDT" });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("Binance", "ETH-USDT", " 1H ") }), { provider: "binance", symbol: "ETH-USDT" });
assert.equal(hourlyReferenceSource({ ...base, reference: ref("binance", "SOL-USDT") }), null);
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "EUR-USD") }), { provider: "twelvedata", symbol: "EUR-USD", realtime: true });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "XAU-USD") }), { provider: "twelvedata", symbol: "XAU-USD", realtime: true });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "GBP-USD") }), { provider: "twelvedata", symbol: "GBP-USD", realtime: false });
// Longer Forex/CFD windows are not hourly and keep their chart on the market detail page.
assert.equal(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "EUR-USD", "1d") }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "EUR-USD", "1mo") }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "XAU-USD", "1y") }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "EUR-USD", "") }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: ref("usgs", "JP") }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: null }), null);
assert.equal(hourlyReferenceSource({ ...base, reference: undefined }), null);
assert.equal(hourlyReferenceSource({ ...base, strikePrice: null, reference: ref("binance", "BTC-USDT") }), null);
assert.equal(hourlyReferenceSource({ ...base, strikePrice: undefined, reference: ref("binance", "BTC-USDT") }), null);
assert.equal(hourlyReferenceSource({ ...base, kind: "economic_release", reference: ref("binance", "BTC-USDT") }), null);

const opensAt = Date.parse("2026-08-12T12:00:00.000Z");
const closesAt = opensAt + 3_600_000;
assert.deepEqual(
  pointsInWindow([
    { at: closesAt, price: 9 },
    { at: opensAt + 2_000, price: 3 },
    { at: opensAt - 1, price: 1 },
    { at: opensAt, price: 2 },
    { at: opensAt + 2_000, price: 4 },
    { at: closesAt - 1, price: 5 },
    { at: Number.NaN, price: 6 },
  ], opensAt, closesAt),
  [
    { at: opensAt, price: 2 },
    { at: opensAt + 2_000, price: 4 },
    { at: closesAt - 1, price: 5 },
  ],
);
assert.deepEqual(pointsInWindow([], opensAt, closesAt), []);

const series = Array.from({ length: 1_000 }, (_, index) => ({ at: index, price: index + 1 }));
const sampled = downsampleForSparkline(series, 60);
assert.equal(sampled.length, 60);
assert.deepEqual(sampled[0], series[0]);
assert.deepEqual(sampled[59], series[999]);
assert.ok(sampled.every((point, index) => index === 0 || point.at > sampled[index - 1].at));
const few = series.slice(0, 5);
assert.deepEqual(downsampleForSparkline(few, 60), few);
assert.notEqual(downsampleForSparkline(few, 60), few);
assert.deepEqual(downsampleForSparkline(series.slice(0, 60), 60), series.slice(0, 60));
assert.equal(downsampleForSparkline(series.slice(0, 61), 60).length, 60);
assert.deepEqual(downsampleForSparkline(series, 2), [series[0], series[999]]);
assert.equal(downsampleForSparkline(series).length, 60);
assert.deepEqual(downsampleForSparkline([], 60), []);

assert.deepEqual(strikeComparison(101.5, 100), { difference: 1.5, side: "above" });
assert.deepEqual(strikeComparison(99, 100), { difference: -1, side: "below" });
// Equality is NOT_UP under the hourly contract, so it must never read as "above".
assert.deepEqual(strikeComparison(100, 100), { difference: 0, side: "at" });

const now = opensAt + 10 * 60_000;
assert.equal(referenceFreshness(now, now), "fresh");
assert.equal(referenceFreshness(now - REFERENCE_PRICE_FRESHNESS_MS + 1, now), "fresh");
assert.equal(referenceFreshness(now - REFERENCE_PRICE_FRESHNESS_MS, now), "stale");
assert.equal(referenceFreshness(null, now), "stale");

assert.equal(priceFractionDigits("BTC-USDT"), 2);
assert.equal(priceFractionDigits("XAU-USD"), 2);
assert.equal(priceFractionDigits("EUR-USD"), 5);
assert.equal(priceFractionDigits("USD-JPY"), 3);

// Series resolution distinguishes unloaded ("loading") from a clean response with 0 points ("empty") or 1 point ("live"/"stale").
const singlePoint = { at: now - 5_000, price: 101 };
assert.deepEqual(resolveHourlyReferenceSeries(undefined, { idle: true, clock: now }), { state: "idle", points: [], last: null });
assert.deepEqual(resolveHourlyReferenceSeries(undefined, { idle: false, clock: now }), { state: "loading", points: [], last: null });
assert.deepEqual(resolveHourlyReferenceSeries({ failed: true, points: [singlePoint] }, { idle: false, clock: now }), { state: "unavailable", points: [], last: null });
assert.deepEqual(resolveHourlyReferenceSeries({ failed: false, points: [] }, { idle: false, clock: now }), { state: "empty", points: [], last: null });
assert.deepEqual(resolveHourlyReferenceSeries({ failed: false, points: [singlePoint] }, { idle: false, clock: now }), { state: "live", points: [singlePoint], last: singlePoint });
assert.deepEqual(
  resolveHourlyReferenceSeries({ failed: false, points: [singlePoint] }, { idle: false, clock: singlePoint.at + REFERENCE_PRICE_FRESHNESS_MS }),
  { state: "stale", points: [singlePoint], last: singlePoint },
);

// Timeline legend switches from HH:MM to dates for multi-day Forex/CFD windows.
assert.deepEqual(windowLegendDateTimeOptions(opensAt, closesAt), { hour: "2-digit", minute: "2-digit" });
assert.deepEqual(windowLegendDateTimeOptions(opensAt, opensAt + 24 * 3_600_000), { day: "numeric", month: "short" });
assert.deepEqual(windowLegendDateTimeOptions(opensAt, opensAt + 31 * 24 * 3_600_000), { day: "numeric", month: "short" });
assert.deepEqual(windowLegendDateTimeOptions(opensAt, opensAt + 365 * 24 * 3_600_000), { day: "numeric", month: "short", year: "2-digit" });
assert.deepEqual(windowLegendDateTimeOptions(Number.NaN, closesAt), { hour: "2-digit", minute: "2-digit" });
