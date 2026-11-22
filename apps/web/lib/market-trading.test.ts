import assert from "node:assert/strict";
import { executableBookForOutcome, formatTimeLeft, initialOutcomeId, marketAcceptsOrders, marketPhase, quickOrderHasNoFill, windowElapsedPercent } from "./market-trading";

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

// The phase follows the same clock as order acceptance: before, at and after every boundary.
const at = (iso: string, offset = 0) => Date.parse(iso) + offset;
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(opensAt, -1)), { phase: "scheduled", boundaryAt: at(opensAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "trading", boundaryAt: at(tradingClosesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(tradingClosesAt, -1)), { phase: "trading", boundaryAt: at(tradingClosesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(tradingClosesAt)), { phase: "observation", boundaryAt: at(closesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(closesAt, -1)), { phase: "observation", boundaryAt: at(closesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, at(closesAt)), { phase: "awaiting_result", boundaryAt: null });
// Without an earlier cutoff, trading runs to closesAt and there is no observation tail.
assert.deepEqual(marketPhase("open", opensAt, closesAt, null, at(closesAt, -1)), { phase: "trading", boundaryAt: at(closesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, null, at(closesAt)), { phase: "awaiting_result", boundaryAt: null });
// A tradingClosesAt after closesAt is defensively clamped to closesAt so trading never outlives the market window.
const afterClose = "2026-08-12T13:15:00.000Z";
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, afterClose, at(closesAt, -1)), true);
assert.equal(marketAcceptsOrders("open", opensAt, closesAt, afterClose, at(closesAt)), false);
assert.deepEqual(marketPhase("open", opensAt, closesAt, afterClose, at(closesAt, -1)), { phase: "trading", boundaryAt: at(closesAt) });
assert.deepEqual(marketPhase("open", opensAt, closesAt, afterClose, at(closesAt)), { phase: "awaiting_result", boundaryAt: null });
// Lifecycle status wins over the clock: no countdown to a cutoff a paused or finished market will not honour.
assert.deepEqual(marketPhase("suspended", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "suspended", boundaryAt: null });
assert.deepEqual(marketPhase("scheduled", opensAt, closesAt, tradingClosesAt, at(opensAt, -1)), { phase: "scheduled", boundaryAt: at(opensAt) });
assert.deepEqual(marketPhase("scheduled", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "scheduled", boundaryAt: null });
assert.deepEqual(marketPhase("closing", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "awaiting_result", boundaryAt: null });
assert.deepEqual(marketPhase("closed", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "awaiting_result", boundaryAt: null });
assert.deepEqual(marketPhase("settled", opensAt, closesAt, tradingClosesAt, at(opensAt)), { phase: "inactive", boundaryAt: null });
assert.deepEqual(marketPhase("open", "invalid", closesAt, tradingClosesAt, at(opensAt)), { phase: "inactive", boundaryAt: null });
assert.deepEqual(marketPhase("open", opensAt, closesAt, tradingClosesAt, Number.NaN), { phase: "inactive", boundaryAt: null });
// The phase never says "trading" when order acceptance says no, and vice versa.
for (const offset of [-1, 0, 1]) {
  for (const boundary of [opensAt, tradingClosesAt, closesAt]) {
    const now = at(boundary, offset);
    assert.equal(marketPhase("open", opensAt, closesAt, tradingClosesAt, now).phase === "trading",
      marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, now));
  }
}

assert.equal(formatTimeLeft(0, "ru"), "00:00");
assert.equal(formatTimeLeft(-5_000, "en"), "00:00");
assert.equal(formatTimeLeft(59_999, "ru"), "01:00");
assert.equal(formatTimeLeft(1, "ru"), "00:01");
assert.equal(formatTimeLeft(59_000, "ru"), "00:59");
assert.equal(formatTimeLeft(42 * 60_000 + 5_000, "ru"), "42:05");
assert.equal(formatTimeLeft(3_600_000, "ru"), "1 ч 0 мин");
assert.equal(formatTimeLeft(3_600_000 - 1_000, "en"), "59:59");
assert.equal(formatTimeLeft(3_600_000 - 1, "en"), "1h 0m");
assert.equal(formatTimeLeft(3 * 3_600_000 + 24 * 60_000, "en"), "3h 24m");
assert.equal(formatTimeLeft(86_400_000, "ru"), "1 д 0 ч");
assert.equal(formatTimeLeft(2 * 86_400_000 + 5 * 3_600_000 + 59 * 60_000, "en"), "2d 5h");
assert.equal(formatTimeLeft(Number.NaN, "ru"), "00:00");

assert.equal(windowElapsedPercent(0, 100, -1), 0);
assert.equal(windowElapsedPercent(0, 100, 0), 0);
assert.equal(windowElapsedPercent(0, 100, 42), 42);
assert.equal(windowElapsedPercent(0, 100, 100), 100);
assert.equal(windowElapsedPercent(0, 100, 101), 100);
assert.equal(windowElapsedPercent(100, 100, 100), 0);
assert.equal(windowElapsedPercent(0, Number.NaN, 5), 0);

// A link that quotes one side must open that side's ticket, never the opposite contract.
assert.equal(initialOutcomeId(["yes", "no"], "no"), "no");
assert.equal(initialOutcomeId(["yes", "no"], "yes"), "yes");
assert.equal(initialOutcomeId(["yes", "no"], undefined), "yes");
assert.equal(initialOutcomeId(["yes", "no"], "unknown"), "yes");
assert.equal(initialOutcomeId([], "no"), undefined);

assert.equal(quickOrderHasNoFill(0, 25), true);
assert.equal(quickOrderHasNoFill(10, 25), false);
assert.equal(quickOrderHasNoFill(0, 0), false);

const mixedBook = {
  outcomes: [{ id: "yes" }, { id: "no" }],
  orderBooks: {
    yes: { bids: [], asks: [{ price: 0.51, quantity: 10, total: 10 }] },
    no: { bids: [{ price: 0.49, quantity: 15, participantQuantity: 5, total: 15 }], asks: [] },
  },
};
// Only five of the opposite fifteen bids can mint a set; ten belong to MM.
assert.deepEqual(executableBookForOutcome(mixedBook, "yes").asks, [
  { price: 0.51, quantity: 15, total: 15, includesImpliedLiquidity: true },
]);
mixedBook.orderBooks.no.bids[0].participantQuantity = 0;
assert.equal(executableBookForOutcome(mixedBook, "yes").asks[0].quantity, 10);
mixedBook.orderBooks.yes.asks = [];
assert.deepEqual(executableBookForOutcome(mixedBook, "yes").asks, []);
assert.equal(executableBookForOutcome(mixedBook, "no").bids[0].quantity, 15);
const legacyBook = { outcomes: mixedBook.outcomes, orderBooks: {
  yes: { bids: [], asks: [] }, no: { bids: [{ price: 0.49, quantity: 10, total: 10 }], asks: [] },
} };
assert.deepEqual(executableBookForOutcome(legacyBook, "yes").asks, []);

console.log("market-trading tests passed");

assert.equal(marketAcceptsOrders("open", opensAt, closesAt, tradingClosesAt, Date.parse(opensAt), opensAt), false);
