import assert from "node:assert/strict";
import { authReturnPath, brandBasePath, brandIdFromPath, stripBrandPath, whiteLabelToken, withBrandPath } from "./white-label-path";

const id = "0b9f6d2e-1c3a-4f5b-8d7e-112233445566";
const base = `/white-labels/${id}`;
const target = "/markets/id/market-123?outcome=no-2";
assert.equal(authReturnPath(target, ""), target);
assert.equal(authReturnPath(base + target, base), base + target);
assert.equal(authReturnPath(target, base), base + "/portfolio");
assert.equal(authReturnPath(base + target, ""), "/portfolio");
for (const invalid of [undefined, "https://other.test", "//other.test", "/markets/../login", "/markets/id/%2f%2fother.test",
  "/api/auth/logout", "/markets/id/id?outcome=x&next=/login", "/markets/id/test\\next", "/markets/id/id\n"]) {
  assert.equal(authReturnPath(invalid, ""), "/portfolio");
}

assert.equal(brandIdFromPath(base), id);
assert.equal(brandIdFromPath(`${base}/markets/id/x`), id);
assert.equal(brandIdFromPath(`/white-labels/${id.toUpperCase()}/login`), id);
assert.equal(brandIdFromPath("/white-labels/constructor"), null);
assert.equal(brandIdFromPath("/markets/id/x"), null);
assert.equal(brandIdFromPath("/"), null);
assert.equal(brandIdFromPath(null), null);

assert.equal(brandBasePath(null), "");
assert.equal(brandBasePath(id), base);
assert.equal(whiteLabelToken(null), "platform");
assert.equal(whiteLabelToken(id), id);

assert.equal(withBrandPath("", "/portfolio"), "/portfolio");
assert.equal(withBrandPath(base, "/portfolio"), `${base}/portfolio`);
assert.equal(withBrandPath(base, "/"), base);
assert.equal(withBrandPath(base, "/?category=crypto"), `${base}?category=crypto`);
assert.equal(withBrandPath(base, "/leaderboard?period=week"), `${base}/leaderboard?period=week`);
assert.equal(withBrandPath(base, `${base}/login`), `${base}/login`);
assert.equal(withBrandPath(base, base), base);
assert.equal(withBrandPath(base, "/white-labels/constructor"), "/white-labels/constructor");
assert.equal(withBrandPath(base, "/api/media/x.png"), "/api/media/x.png");
assert.equal(withBrandPath(base, "https://example.com/a"), "https://example.com/a");
assert.equal(withBrandPath(base, "//cdn.example.com/a"), "//cdn.example.com/a");
assert.equal(withBrandPath(base, "#main-content"), "#main-content");

assert.equal(stripBrandPath(`${base}/portfolio`, base), "/portfolio");
assert.equal(stripBrandPath(base, base), "/");
assert.equal(stripBrandPath("/portfolio", ""), "/portfolio");

console.log("white-label-path tests passed");

const upperBrand = "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE";
const lowerBase = brandBasePath(upperBrand.toLowerCase());
assert.equal(stripBrandPath(`/white-labels/${upperBrand}/portfolio`, lowerBase), "/portfolio");
assert.equal(stripBrandPath(`${lowerBase}0/orders`, lowerBase), `${lowerBase}0/orders`);
