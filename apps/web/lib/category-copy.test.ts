import assert from "node:assert/strict";
import { localizedCategoryLabel, mapCatalogSubcategories } from "./category-copy";

assert.equal(localizedCategoryLabel("economy", "ru"), "Экономика");
assert.equal(localizedCategoryLabel("economy", "en"), "Economy");
assert.equal(localizedCategoryLabel("natural", "ru"), "Природа");
assert.equal(localizedCategoryLabel("natural", "en"), "Natural");
assert.equal(localizedCategoryLabel("crypto", "en"), "Cryptocurrency");
assert.equal(localizedCategoryLabel("forex", "ru"), "Forex и CFD");
assert.equal(localizedCategoryLabel("sports", "ru"), "Спорт");
assert.equal(localizedCategoryLabel("sports", "en"), "Sports");
assert.equal(localizedCategoryLabel("politics", "en", "Politics"), "Politics");
assert.equal(localizedCategoryLabel(undefined, "en", "Other"), "Other");
assert.equal(localizedCategoryLabel("politics", "ru"), undefined);

assert.deepEqual(mapCatalogSubcategories(undefined, "en"), []);
assert.deepEqual(mapCatalogSubcategories([
  { id: "weather", slug: "weather", title: "Погода" },
  { id: "tennis", slug: "tennis", title: "Tennis" },
], "en"), [
  { id: "weather", slug: "weather", label: "Weather" },
  { id: "tennis", slug: "tennis", label: "Tennis" },
]);
assert.equal(mapCatalogSubcategories([{ id: "weather", slug: "weather", title: "Weather" }], "ru")[0].label, "Погода");
console.log("category-copy tests passed");
