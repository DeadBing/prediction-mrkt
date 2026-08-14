import assert from "node:assert/strict";
import { brandDomain, brandName, brandOrigin, sessionChangedEvent } from "./brand";

assert.equal(brandName, "Premarex");
assert.equal(brandDomain, "premarex.com");
assert.equal(brandOrigin, "https://premarex.com");
assert.equal(sessionChangedEvent, "premarex:session-changed");
assert.doesNotMatch(brandName, /qanta/i);
assert.doesNotMatch(brandDomain, /qanta/i);
assert.doesNotMatch(sessionChangedEvent, /qanta/i);

console.log("brand tests passed");
