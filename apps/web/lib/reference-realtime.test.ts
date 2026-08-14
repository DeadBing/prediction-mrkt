import assert from "node:assert/strict";
import {
  appendReferencePriceTick,
  isFreshReferencePricePoint,
  parseRealtimeReferencePriceEvent,
  realtimeReferencePriceSymbol,
  type ReferencePriceCandle,
  type ReferencePricePoint,
} from "./reference-price";
import { buildChartModel } from "../components/reference-price-chart";

assert.equal(realtimeReferencePriceSymbol("EUR-USD"), "EUR-USD");
assert.equal(realtimeReferencePriceSymbol("XAU-USD"), "XAU-USD");
assert.equal(realtimeReferencePriceSymbol("GBP-USD"), null);
assert.equal(realtimeReferencePriceSymbol("eur-usd"), null);

const receivedAt = Date.parse("2026-08-13T12:01:20.000Z");
const point = parseRealtimeReferencePriceEvent(
  {
    provider: "twelvedata",
    symbol: "EUR-USD",
    at: "2026-08-13T12:01:02+00:00",
    price: 1.167,
  },
  "EUR-USD",
  receivedAt,
);
assert.deepEqual(
  point,
  { at: "2026-08-13T12:01:02.000Z", price: 1.167 },
);
assert.equal(isFreshReferencePricePoint(point, Date.parse(point.at)), true);
assert.equal(isFreshReferencePricePoint(point, Date.parse(point.at) + 29_999), true);
assert.equal(isFreshReferencePricePoint(point, Date.parse(point.at) + 30_000), false);
assert.equal(isFreshReferencePricePoint(point, Date.parse(point.at) - 5_000), true);
assert.equal(isFreshReferencePricePoint(point, Date.parse(point.at) - 5_001), false);

assert.deepEqual(
  parseRealtimeReferencePriceEvent(
    { provider: "twelvedata", symbol: "EUR-USD", at: "2026-08-13T12:01:25Z", price: 1.168 },
    "EUR-USD",
    receivedAt,
  ),
  { at: "2026-08-13T12:01:25.000Z", price: 1.168 },
);

assert.throws(
  () => parseRealtimeReferencePriceEvent(
    { provider: "twelvedata", symbol: "EUR-USD", at: "2026-08-13T12:01:25.001Z", price: 1.168 },
    "EUR-USD",
    receivedAt,
  ),
  /stale or from the future/,
);
assert.throws(
  () => parseRealtimeReferencePriceEvent(
    { provider: "twelvedata", symbol: "EUR-USD", at: "2026-08-13T12:00:50Z", price: 1.168 },
    "EUR-USD",
    receivedAt,
  ),
  /stale or from the future/,
);
assert.throws(
  () => parseRealtimeReferencePriceEvent({
    provider: "twelvedata", symbol: "XAU-USD", at: "2026-08-13T12:01:02Z", price: 1,
  }, "EUR-USD", receivedAt),
  /does not match/,
);
assert.throws(
  () => parseRealtimeReferencePriceEvent({ provider: "twelvedata", symbol: "EUR-USD", at: "2026-08-13T16:01:02\+04:00", price: 1 }, "EUR-USD", receivedAt),
  /Invalid backend reference time/,
);

const persistedCandle: ReferencePriceCandle = {
  at: "2026-08-13T12:00:00.000Z",
  price: 1.167,
  open: 1.165,
  high: 1.169,
  low: 1.164,
  close: 1.167,
};
const liveTick = { at: "2026-08-13T12:15:00.000Z", price: 1.171 };
const liveModel = buildChartModel([persistedCandle], [liveTick], "1h", null, true);
assert.ok(liveModel);
assert.deepEqual(liveModel.candles.map((candle) => candle.point), [persistedCandle]);
assert.equal(liveModel.provisional?.point, liveTick);
assert.equal(liveModel.coordinates.filter((coordinate) => coordinate.point === liveTick).length, 1);
assert.equal(liveModel.coordinates[0].point, persistedCandle);
assert.equal(liveModel.coordinates[0].atMs, Date.parse(persistedCandle.at) + 15 * 60 * 1_000);
assert.equal(liveModel.coordinates[1].point, liveTick);
assert.equal(liveModel.lastPricePoint?.point, liveTick);
assert.equal(liveModel.firstPrice, persistedCandle.close);
assert.equal(liveModel.currentPrice, liveTick.price);
assert.equal(liveModel.line.match(/M/g)?.length, 1);
assert.equal(liveModel.line.match(/L/g)?.length, 1);

const collidingTick = { at: persistedCandle.at, price: 9.999 };
const collisionModel = buildChartModel([persistedCandle], [collidingTick], "1h", null, true);
assert.ok(collisionModel);
assert.deepEqual(collisionModel.candles.map((candle) => candle.point), [persistedCandle]);
assert.equal(collisionModel.coordinates[0].point, persistedCandle);
assert.equal(collisionModel.coordinates[0].atMs, Date.parse(persistedCandle.at) + 15 * 60 * 1_000);
assert.equal(collisionModel.provisional, undefined);
assert.deepEqual(collisionModel.provisionalTrace, []);
assert.equal(collisionModel.firstPrice, persistedCandle.close);
assert.equal(collisionModel.currentPrice, persistedCandle.close);

const first = { at: "2026-08-13T12:15:01.000Z", price: 1.1701 };
const second = { at: "2026-08-13T12:15:02.000Z", price: 1.1702 };
assert.deepEqual(appendReferencePriceTick([], first), [first]);
assert.deepEqual(appendReferencePriceTick([first], second), [first, second]);
// A strictly older provider timestamp is rejected, matching the relay's ordering rule.
const rejected = [second];
assert.equal(appendReferencePriceTick(rejected, first), rejected);
// An equal provider timestamp keeps the last received price without growing the trace.
assert.deepEqual(
  appendReferencePriceTick([first, second], { at: second.at, price: 1.1709 }),
  [first, { at: second.at, price: 1.1709 }],
);
const unchanged = [first, second];
assert.equal(appendReferencePriceTick(unchanged, { at: second.at, price: second.price }), unchanged);
assert.equal(appendReferencePriceTick(unchanged, { at: "not-a-date", price: 1.17 }), unchanged);
assert.equal(appendReferencePriceTick(unchanged, { at: second.at, price: 0 }), unchanged);
assert.deepEqual(appendReferencePriceTick([first, second], { at: "2026-08-13T12:15:03.000Z", price: 1.1703 }, 2), [
  second,
  { at: "2026-08-13T12:15:03.000Z", price: 1.1703 },
]);
assert.throws(() => appendReferencePriceTick([], first, 0), /Invalid reference price trace limit/);

// Every observed tick stays on the chart as a provisional trace, so a Forex market shows intra-candle movement
// instead of a single marker that replaces itself.
const traceStart = Date.parse("2026-08-13T12:15:00.000Z");
let trace: readonly ReferencePricePoint[] = [];
for (let index = 1; index <= 45; index++) {
  trace = appendReferencePriceTick(trace, {
    at: new Date(traceStart + index * 1_000).toISOString(),
    price: 1.167 + index * 0.00001,
  });
}
assert.equal(trace.length, 45);
const traceModel = buildChartModel([persistedCandle], trace, "1h", null, true);
assert.ok(traceModel);
assert.deepEqual(traceModel.candles.map((candle) => candle.point), [persistedCandle]);
assert.equal(traceModel.provisionalTrace.length, 45);
assert.equal(traceModel.provisional?.point, trace[44]);
assert.equal(traceModel.currentPrice, trace[44].price);
assert.equal(traceModel.firstPrice, persistedCandle.close);
assert.notEqual(traceModel.currentPrice, traceModel.firstPrice);
// Hover follows the drawn last-price path: candle close at the window end, then every live tick.
assert.equal(traceModel.coordinates[0].point, persistedCandle);
assert.equal(traceModel.coordinates[0].atMs, Date.parse(persistedCandle.at) + 15 * 60 * 1_000);
assert.equal(traceModel.coordinates.at(-1)?.point, trace[44]);
assert.equal(traceModel.line.match(/M/g)?.length, 1);
assert.equal(traceModel.line.match(/L/g)?.length, 45);
assert.equal(traceModel.lastPricePoint?.point, trace[44]);

// A lapse in observation is not movement: the provisional path breaks instead of bridging minutes the browser
// never observed, while the segment from the newest completed candle to the first observed tick is kept.
let gapped: readonly ReferencePricePoint[] = [];
for (const offsetSeconds of [0, 1, 2, 600, 601, 602]) {
  gapped = appendReferencePriceTick(gapped, {
    at: new Date(Date.parse("2026-08-13T12:15:00.000Z") + offsetSeconds * 1_000).toISOString(),
    price: 1.167 + offsetSeconds * 0.000001,
  });
}
assert.equal(gapped.length, 6);
const gapModel = buildChartModel([persistedCandle], gapped, "1h", null, true);
assert.ok(gapModel);
assert.equal(gapModel.provisionalTrace.length, 6);
// A quiet 10-minute Forex interval still follows the last-price line; only a missing session bar breaks it.
assert.equal(gapModel.line.match(/M/g)?.length, 1);
assert.ok((gapModel.line.match(/L/g)?.length ?? 0) >= 6);
assert.equal(gapModel.area.match(/Z/g)?.length, 1);

const contiguous = buildChartModel([persistedCandle], gapped.slice(0, 3), "1h", null, true);
assert.ok(contiguous);
assert.equal(contiguous.line.match(/M/g)?.length, 1);
assert.equal(contiguous.line.match(/L/g)?.length, 3);

// The plot span stays positive even for a candle whose OHLC extrema are degenerate, so no coordinate becomes NaN.
const degenerateCandle: ReferencePriceCandle = {
  at: "2026-08-13T12:00:00.000Z",
  price: 1.167,
  open: 0,
  high: 0,
  low: 0,
  close: 0,
};
const degenerate = buildChartModel([degenerateCandle], [], "1h", null, true);
assert.ok(degenerate);
assert.ok(degenerate.candles.every((candle) =>
  [candle.openY, candle.highY, candle.lowY, candle.closeY].every(Number.isFinite)));
assert.ok(degenerate.ticks.every(Number.isFinite));

// The vertical scale is relative to the quote: an hour of EUR/USD movement must fill the plot instead of being
// flattened by a fixed 0.01 floor that only ever mattered to crypto-sized quotes.
const forexCandles: ReferencePriceCandle[] = [0, 1, 2, 3].map((index) => ({
  at: new Date(Date.parse("2026-08-13T12:00:00.000Z") + index * 15 * 60 * 1_000).toISOString(),
  price: 1.1538 + index * 0.0004,
  open: 1.1538 + index * 0.0004,
  high: 1.1540 + index * 0.0004,
  low: 1.1536 + index * 0.0004,
  close: 1.1538 + index * 0.0004,
}));
const forexScale = buildChartModel(forexCandles, [], "1h", null, true);
assert.ok(forexScale);
const forexDataSpan = 1.1552 - 1.1536;
const forexAxisSpan = forexScale.ticks[0] - forexScale.ticks[3];
assert.ok(forexAxisSpan < forexDataSpan * 3, `Forex axis span ${forexAxisSpan} flattens a ${forexDataSpan} move`);
const forexDrawn = Math.max(...forexScale.candles.map((candle) => candle.lowY))
  - Math.min(...forexScale.candles.map((candle) => candle.highY));
assert.ok(forexDrawn > 240 * 0.4, `Forex candles use only ${forexDrawn} of 240 plot pixels`);

// A crypto-sized quote keeps the 0.04% padding that already dominated its scale.
const cryptoScale = buildChartModel(
  [0, 1, 2].map((index) => ({
    at: new Date(Date.parse("2026-08-13T12:00:00.000Z") + index * 60_000).toISOString(),
    price: 100_000 + index * 5,
  })),
  [],
  "1h",
  null,
);
assert.ok(cryptoScale);
assert.equal(Math.round(cryptoScale.ticks[0] - cryptoScale.ticks[3]), 90);

// A tick that moves past `latest - range` must not push the candle it belongs to out of the window.
const fifteenMinuteModel = buildChartModel(
  [persistedCandle],
  [{ at: "2026-08-13T12:15:09.000Z", price: 1.171 }],
  "15m",
  null,
  true,
);
assert.ok(fifteenMinuteModel);
assert.deepEqual(fifteenMinuteModel.candles.map((candle) => candle.point), [persistedCandle]);
assert.equal(fifteenMinuteModel.xTicks[0], Date.parse(persistedCandle.at));
const fifteenMinuteCandle = fifteenMinuteModel.candles[0];
const fifteenMinuteClose = fifteenMinuteModel.coordinates[0];
assert.equal(fifteenMinuteClose.atMs, Date.parse(persistedCandle.at) + 15 * 60 * 1_000);
// The body sits in the 15-minute bucket. A pin on the start stamp is the orphan candle that appeared on a
// 15M Forex view while the last-price line continued from the close.
assert.ok(fifteenMinuteCandle.x > 0);
assert.ok(fifteenMinuteCandle.x < fifteenMinuteClose.x);
assert.ok(fifteenMinuteCandle.width > fifteenMinuteClose.x * 0.5);
assert.ok(fifteenMinuteCandle.x - fifteenMinuteCandle.width / 2 >= -1);
assert.ok(fifteenMinuteCandle.x + fifteenMinuteCandle.width / 2 <= fifteenMinuteClose.x + 1);

// A reload seeds the last-price line from persisted display ticks before any new live event arrives.
const reloadedTicks = [0, 1, 2, 3, 4].map((index) => ({
  at: new Date(Date.parse("2026-08-13T12:15:01.000Z") + index * 1_000).toISOString(),
  price: 1.1671 + index * 0.0001,
}));
const reloaded = buildChartModel([persistedCandle], reloadedTicks, "1h", null, true);
assert.ok(reloaded);
assert.equal(reloaded.provisionalTrace.length, 5);
assert.equal(reloaded.line.match(/M/g)?.length, 1);
assert.ok((reloaded.line.match(/L/g)?.length ?? 0) >= 5);
assert.equal(reloaded.currentPrice, reloadedTicks[4].price);
assert.equal(reloaded.firstPrice, persistedCandle.close);

// Completed closes alone already draw a last-price line, so a Forex market is not a set of disconnected candles.
const closeLine = buildChartModel(forexCandles, [], "1h", null, true);
assert.ok(closeLine);
assert.equal(closeLine.line.match(/M/g)?.length, 1);
assert.equal(closeLine.line.match(/L/g)?.length, 3);
assert.equal(closeLine.firstPrice, forexCandles[0].close);
assert.equal(closeLine.currentPrice, forexCandles[3].close);
assert.equal(closeLine.lastPricePoint?.atMs, Date.parse(forexCandles[3].at) + 15 * 60 * 1_000);
assert.equal(closeLine.xTicks[2] - closeLine.xTicks[0], 60 * 60 * 1_000);

// A missing 15-minute session (weekend / holiday gap) is not drawn as movement.
const sessionGap = buildChartModel(
  [forexCandles[0], { ...forexCandles[3], at: "2026-08-13T12:45:00.000Z" }],
  [],
  "4h",
  null,
  true,
);
assert.ok(sessionGap);
assert.equal(sessionGap.line.match(/M/g)?.length, 2);
assert.equal(sessionGap.area.match(/Z/g)?.length, 2);

console.log("reference realtime tests passed");
