import assert from "node:assert/strict";
import { profileEquityCurve } from "./profile-equity";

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

console.log("profile equity tests passed");
