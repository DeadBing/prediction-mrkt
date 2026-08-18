import assert from "node:assert/strict";
import { resolveSiteUrl } from "./site-url";

assert.equal(
  resolveSiteUrl({ configured: "http://localhost:8080" }).href,
  "http://localhost:8080/",
);

assert.equal(
  resolveSiteUrl({
    configured: "http://localhost:8080",
    forwardedHost: "gototrue.com",
    forwardedProto: "https",
  }).href,
  "https://gototrue.com/",
);

assert.equal(
  resolveSiteUrl({
    configured: "http://localhost:8080",
    forwardedHost: "gototrue.com:8443",
    forwardedProto: "https",
  }).href,
  "https://gototrue.com/",
);

assert.equal(
  resolveSiteUrl({
    configured: "https://premarex.example",
    forwardedHost: "gototrue.com",
    forwardedProto: "https",
  }).href,
  "https://premarex.example/",
);

assert.equal(
  resolveSiteUrl({
    host: "127.0.0.1:8080",
    forwardedProto: "http",
  }).href,
  "http://127.0.0.1:8080/",
);

console.log("site-url tests passed");
