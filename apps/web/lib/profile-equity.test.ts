import assert from "node:assert/strict";
import { leaderboardEntries, profiles } from "./mock-data";
import { plotProfileEquity, profileEquityCurve } from "./profile-equity";

const joined = "2026-08-10T00:00:00.000Z";
const first = "2026-08-11T15:00:00.000Z";
const second = "2026-08-12T15:00:00.000Z";

const curve = profileEquityCurve([
  { at: second, scoreAtoms: 490_000 },
  { at: joined, scoreAtoms: 0 },
  { at: first, scoreAtoms: -10_000 },
  { at: first, scoreAtoms: 240_000 },
  { at: "", scoreAtoms: 1 },
  { at: "not-a-timestamp", scoreAtoms: 2 },
  { at: joined, scoreAtoms: Number.NaN },
]);

assert.deepEqual(curve, [
  { at: joined, value: 0 },
  { at: first, value: -1 },
  { at: first, value: 24 },
  { at: second, value: 49 },
]);

assert.deepEqual(profileEquityCurve([]), []);

const day = 86_400_000;
const start = Date.parse("2026-08-01T00:00:00.000Z");
const sameInstant = new Date(start + 10 * day).toISOString();
const settled = new Date(start + 20 * day).toISOString();
const series = [
  { at: new Date(start).toISOString(), value: 0 },
  { at: sameInstant, value: 10 },
  { at: sameInstant, value: 25 },
  { at: settled, value: 40 },
];

const monthLater = plotProfileEquity(series, start + 40 * day);
assert.ok(monthLater);
assert.equal(monthLater.endsNow, true);
assert.deepEqual(monthLater.points.map((point) => point.x), [0, 25, 25, 50, 100]);
assert.notEqual(monthLater.points[1].y, monthLater.points[2].y);
assert.equal(monthLater.points[4].value, 40);
assert.equal(monthLater.points[4].y, monthLater.points[3].y);

const exactlyAtSettlement = plotProfileEquity(series, start + 20 * day);
assert.ok(exactlyAtSettlement);
assert.equal(exactlyAtSettlement.endsNow, true);
assert.equal(exactlyAtSettlement.endsAt, settled);
assert.deepEqual(exactlyAtSettlement.points.map((point) => point.x), [0, 50, 50, 100]);

const immediatelyBeforeSettlement = plotProfileEquity(series, start + 20 * day - 1);
assert.ok(immediatelyBeforeSettlement);
assert.equal(immediatelyBeforeSettlement.endsNow, false);
assert.equal(immediatelyBeforeSettlement.endsAt, settled);
assert.deepEqual(immediatelyBeforeSettlement.points.map((point) => point.x), [0, 50, 50, 100]);

const immediatelyAfterSettlement = plotProfileEquity(series, start + 20 * day + 1);
assert.ok(immediatelyAfterSettlement);
assert.equal(immediatelyAfterSettlement.endsNow, true);
assert.ok((immediatelyAfterSettlement.points.at(-2)?.x ?? 0) < 100);
assert.equal(immediatelyAfterSettlement.points.at(-1)?.x, 100);
assert.equal(immediatelyAfterSettlement.points.at(-1)?.value, 40);

assert.equal(plotProfileEquity(series.slice(0, 1), start), null);

for (const entry of leaderboardEntries) {
  const curve = profiles[entry.handle].equityCurve;
  assert.ok(curve.length > 1, entry.handle);
  assert.equal(curve[0].value, 0, entry.handle);
  assert.equal(curve[0].at, profiles[entry.handle].joinedAt);
  assert.equal(curve.at(-1)?.value, entry.score, entry.handle);
  assert.notEqual(curve[0].value, 10_000);
}
assert.equal(profiles.northstar.equityCurve[1].at, profiles.northstar.equityCurve[2].at);
assert.notEqual(profiles.northstar.equityCurve[1].value, profiles.northstar.equityCurve[2].value);
assert.notDeepEqual(profiles.northstar.equityCurve, profiles.quietalpha.equityCurve);
assert.notDeepEqual(profiles.quietalpha.equityCurve, profiles.arcticfox.equityCurve);

console.log("profile equity tests passed");
