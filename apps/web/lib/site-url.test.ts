import assert from "node:assert/strict";
import { developmentSiteUrl, parseSiteUrl } from "./site-url";

assert.equal(parseSiteUrl("https://gototrue.com").toString(), "https://gototrue.com/");
assert.equal(parseSiteUrl("https://gototrue.com/").origin, "https://gototrue.com");
assert.equal(parseSiteUrl("  https://gototrue.com  ").origin, "https://gototrue.com");

// An unset, blank, or unusable value must not crash rendering; it falls back to the development origin.
assert.equal(parseSiteUrl(undefined).toString(), `${developmentSiteUrl}/`);
assert.equal(parseSiteUrl("").toString(), `${developmentSiteUrl}/`);
assert.equal(parseSiteUrl("   ").toString(), `${developmentSiteUrl}/`);
assert.equal(parseSiteUrl("not a url").toString(), `${developmentSiteUrl}/`);

// The production origin must win so social previews never point at a local address.
assert.notEqual(parseSiteUrl("https://gototrue.com").origin, developmentSiteUrl);

console.log("site-url tests passed");
