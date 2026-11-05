import assert from "node:assert/strict";
import { createSequenceDeduper } from "./realtime-sequence";

// A later commit of a lower sequence is still delivered; only exact duplicates are dropped.
const accept = createSequenceDeduper();
assert.equal(accept(101), true);
assert.equal(accept(100), true);
assert.equal(accept(101), false);
assert.equal(accept(100), false);
assert.equal(accept(102), true);

// Malformed sequences never trigger a refresh.
assert.equal(accept(Number.NaN), false);
assert.equal(accept(1.5), false);
assert.equal(accept(Number.MAX_SAFE_INTEGER + 1), false);

// Memory stays bounded: the oldest remembered sequence is forgotten first.
const bounded = createSequenceDeduper(2);
assert.equal(bounded(1), true);
assert.equal(bounded(2), true);
assert.equal(bounded(3), true);
assert.equal(bounded(1), true);
assert.equal(bounded(3), false);

console.log("realtime sequence tests passed");
