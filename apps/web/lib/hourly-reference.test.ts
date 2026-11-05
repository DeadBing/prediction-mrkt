import assert from "node:assert/strict";
import { REFERENCE_PRICE_FRESHNESS_MS } from "./reference-price";
import {
  downsampleForSparkline,
  hourlyReferenceSource,
  pointsInWindow,
  priceFractionDigits,
  referenceFreshness,
  strikeComparison,
} from "./hourly-reference";

const base = { kind: "price_direction" as const, strikePrice: 100 };
const ref = (provider: string, symbol: string) => ({ provider, symbol, interval: "1h" });

assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("binance", "BTC-USDT") }), { provider: "binance", symbol: "BTC-USDT" });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("Binance", "ETH-USDT") }), { provider: "binance", symbol: "ETH-USDT" });
assert.equal(hourlyReferenceSource({ ...base, reference: ref("binance", "SOL-USDT") }), null);
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "EUR-USD") }), { provider: "twelvedata", symbol: "EUR-USD", realtime: true });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "XAU-USD") }), { provider: "twelvedata", symbol: "XAU-USD", realtime: true });
assert.deepEqual(hourlyReferenceSource({ ...base, reference: ref("twelvedata", "GBP-USD") }), { provider: "twelvedata", symbol: "GBP-USD", realtime: false });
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
assert.equal(referenceFreshness(now + 5_000, now), "fresh");
assert.equal(referenceFreshness(now + 5_001, now), "stale");

assert.equal(priceFractionDigits("BTC-USDT"), 2);
assert.equal(priceFractionDigits("XAU-USD"), 2);
assert.equal(priceFractionDigits("EUR-USD"), 5);
assert.equal(priceFractionDigits("USD-JPY"), 3);
