import assert from "node:assert/strict";
import {
  isFreshReferencePricePoint,
  parseRealtimeReferencePriceEvent,
  realtimeReferencePriceSymbol,
  type ReferencePriceCandle,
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

console.log("reference realtime tests passed");
