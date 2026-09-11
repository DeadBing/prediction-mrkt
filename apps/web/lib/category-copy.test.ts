import assert from "node:assert/strict";
import { localizedCategoryLabel } from "./category-copy";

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

console.log("category-copy tests passed");
