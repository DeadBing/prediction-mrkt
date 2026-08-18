import assert from "node:assert/strict";
import { initialOutcomeId, marketAcceptsOrders, quickOrderHasNoFill } from "./market-trading";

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

// A link that quotes one side must open that side's ticket, never the opposite contract.
assert.equal(initialOutcomeId(["yes", "no"], "no"), "no");
assert.equal(initialOutcomeId(["yes", "no"], "yes"), "yes");
assert.equal(initialOutcomeId(["yes", "no"], undefined), "yes");
assert.equal(initialOutcomeId(["yes", "no"], "unknown"), "yes");
assert.equal(initialOutcomeId([], "no"), undefined);

assert.equal(quickOrderHasNoFill(0, 25), true);
assert.equal(quickOrderHasNoFill(10, 25), false);
assert.equal(quickOrderHasNoFill(0, 0), false);

console.log("market-trading tests passed");
