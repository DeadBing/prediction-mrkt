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

const collidingTick = { at: persistedCandle.at, price: 9.999 };
const collisionModel = buildChartModel([persistedCandle], [collidingTick], "1h", null, true);
assert.ok(collisionModel);
assert.deepEqual(collisionModel.candles.map((candle) => candle.point), [persistedCandle]);
assert.equal(collisionModel.coordinates[0].point, persistedCandle);
assert.equal(collisionModel.provisional, undefined);
assert.deepEqual(collisionModel.provisionalTrace, []);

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
let trace: ReferencePricePoint[] = [];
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
// The path is anchored to the newest completed candle and then follows every observed tick.
assert.equal(traceModel.provisionalLine.match(/L/g)?.length, 45);
assert.equal(traceModel.provisionalLine.startsWith("M"), true);
assert.equal(traceModel.currentPrice, trace[44].price);
assert.notEqual(traceModel.currentPrice, traceModel.firstPrice);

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

console.log("reference realtime tests passed");
