import assert from "node:assert/strict";
import { publicOrigin } from "./seo";
import { resolveSiteUrl } from "./site-url";

assert.equal(resolveSiteUrl("https://brand.example/catalog").href, "https://brand.example/");
assert.equal(resolveSiteUrl("http://localhost:8080").href, "http://localhost:8080/");
for (const value of [undefined, "", "invalid", "file:///preview", "https://account@brand.example"]) {
  assert.equal(resolveSiteUrl(value).origin, publicOrigin);
}
