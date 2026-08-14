import assert from "node:assert/strict";
import { brandDomain, brandName, brandSiteUrl, sessionChangedEvent, socialPreviewPath } from "./brand";

assert.equal(brandName, "Premarex");
assert.equal(brandDomain, "premarex.com");
assert.equal(brandSiteUrl, "https://premarex.com");
assert.equal(sessionChangedEvent, "premarex:session-changed");
assert.equal(socialPreviewPath, "/premarex-social-preview.png");
assert.doesNotMatch(brandName, /qanta/i);
assert.doesNotMatch(sessionChangedEvent, /qanta/i);

console.log("brand tests passed");
