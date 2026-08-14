import assert from "node:assert/strict";
import { brandDomain, brandName, sessionChangedEvent } from "./brand";
import { localeCookieName } from "./locale";
import { themeCookieName } from "./theme";

assert.equal(brandName, "Premarex");
assert.equal(brandDomain, "premarex.com");
assert.equal(sessionChangedEvent, "premarex:session-changed");
assert.equal(localeCookieName, "premarex_locale");
assert.equal(themeCookieName, "premarex_theme");

console.log("brand tests passed");
