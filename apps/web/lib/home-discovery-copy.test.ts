import assert from "node:assert/strict";
import { homeDiscoveryCopy } from "./home-discovery-copy";

assert.deepEqual(homeDiscoveryCopy("ru"), {
  kicker: "Рынки прогнозов",
  title: "Актуальные рынки и события",
});
assert.deepEqual(homeDiscoveryCopy("en"), {
  kicker: "Prediction markets",
  title: "Current markets and events",
});

console.log("home-discovery-copy tests passed");
