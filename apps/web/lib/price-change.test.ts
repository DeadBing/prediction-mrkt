import assert from "node:assert/strict";
import { formatPriceChange, priceChangeDirection, priceChangePeriod, priceChangePeriodLabel } from "./price-change";

const opensAt = "2026-11-05T07:00:00.000Z";
assert.equal(priceChangePeriod(null, opensAt), null);
assert.equal(priceChangePeriod("not-a-date", opensAt), null);
assert.equal(priceChangePeriod(opensAt, opensAt), "since_open");
// The same instant written differently is still the opening.
assert.equal(priceChangePeriod("2026-11-05T07:00:00Z", opensAt), "since_open");
assert.equal(priceChangePeriod("2026-11-04T08:00:00.000Z", "2026-10-01T00:00:00.000Z"), "day");

assert.equal(priceChangePeriodLabel("since_open", "ru"), "с открытия");
assert.equal(priceChangePeriodLabel("since_open", "en"), "since open");
assert.equal(priceChangePeriodLabel("day", "ru"), "за 24 ч");
assert.equal(priceChangePeriodLabel("day", "en"), "in 24h");

assert.equal(priceChangeDirection(4.1), "positive");
assert.equal(priceChangeDirection(-1.8), "negative");
assert.equal(priceChangeDirection(0), "flat");
assert.equal(priceChangeDirection(-0.04), "flat");
assert.equal(priceChangeDirection(0.04), "flat");

assert.equal(formatPriceChange(4.1, "ru"), "+4,1 п.п.");
assert.equal(formatPriceChange(-1.8, "ru"), "−1,8 п.п.");
assert.equal(formatPriceChange(12.25, "en"), "+12.3 pp");
assert.equal(formatPriceChange(0, "ru"), "0,0 п.п.");
// A change that rounds to zero carries no sign.
assert.equal(formatPriceChange(-0.04, "en"), "0.0 pp");

console.log("price-change tests passed");
