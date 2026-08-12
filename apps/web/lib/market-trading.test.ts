import assert from "node:assert/strict";
import { marketAcceptsOrders } from "./market-trading";

const opensAt = "2026-08-12T12:00:00.000Z";
const tradingClosesAt = "2026-08-12T12:42:00.000Z";
const closesAt = "2026-08-12T13:00:00.000Z";

assert.equal(marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, Date.parse(opensAt)), true);
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, Date.parse(tradingClosesAt) - 1), true);
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, Date.parse(tradingClosesAt)), false);
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, Date.parse(closesAt) - 1), false);
assert.equal(marketAcceptsOrders("closed", opensAt, closesAt, tradingClosesAt, Date.parse(opensAt)), false);
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, null, Date.parse(closesAt) - 1), true);
assert.equal(marketAcceptsOrders("open", "invalid", closesAt, tradingClosesAt, Date.parse(opensAt)), false);

console.log("market-trading tests passed");
