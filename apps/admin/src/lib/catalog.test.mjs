import assert from "node:assert/strict";
import { activeEventCategories, createMockCatalog, eventCatalogError } from "./catalog.ts";
import { eventMatchesCatalogSearch } from "./catalog-localization.ts";
import { mockCategoryRows } from "./mock-catalog-data.ts";

const entries = new Map();
const storage = { getItem: (key) => entries.get(key) ?? null, setItem: (key, value) => entries.set(key, value) };
const manager = createMockCatalog(storage, mockCategoryRows);
const initial = structuredClone(mockCategoryRows);
manager.createCategory({ title: "Астрономия", subcategoryTitle: "Затмения" });
manager.createSubcategory("mock-category:астрономия", { title: "Кометы" });
// A new reader models the wizard after navigation or a full reload, with no shared React state.
const wizard = createMockCatalog(storage, mockCategoryRows);
const astronomy = activeEventCategories(wizard.read()).find((item) => item.slug === "астрономия");
assert.deepEqual(astronomy.subcategories.map((item) => item.slug), ["затмения", "кометы"]);
assert.equal(eventCatalogError(wizard.read(), astronomy.id, astronomy.subcategories[0].id), null);
assert.deepEqual(mockCategoryRows, initial, "Browser mutations must not modify server fixtures");
assert.throws(() => manager.createCategory({ title: "АСТРОНОМИЯ" }), /уже есть/);
assert.throws(() => manager.createSubcategory(astronomy.id, { title: "Кометы" }), /уже есть/);
assert.throws(() => manager.createCategory({ title: "!!!" }), /slug/);
assert.throws(() => manager.createCategory({ title: "Invalid child", subcategoryTitle: "x".repeat(121) }), /120/);
assert.ok(!wizard.read().some((item) => item.slug === "invalid-child"), "Invalid child must not partially create its parent");
manager.createCategory({ title: "No children" });
assert.equal(eventCatalogError(wizard.read(), "mock-category:no-children", null), null);
manager.createCategory({ title: "A B", subcategoryTitle: "C" });
manager.createCategory({ title: "A", subcategoryTitle: "B C" });
const compound = wizard.read().filter((item) => ["a-b", "a"].includes(item.slug));
assert.notEqual(compound[0].subcategories[0].id, compound[1].subcategories[0].id);

const catalog = [
  { id: "inactive", isActive: false, subcategories: [] },
  { id: "active", isActive: true, subcategories: [{ id: "off", isActive: false }, { id: "on", isActive: true }] },
  { id: "other", subcategories: [{ id: "foreign" }] },
];
const active = activeEventCategories(catalog);
assert.deepEqual(active.map((item) => item.id), ["active", "other"]);
assert.deepEqual(active[0].subcategories.map((item) => item.id), ["on"]);
assert.equal(catalog[1].subcategories.length, 2, "Management must retain inactive rows");
assert.equal(eventCatalogError(catalog, "inactive", null), "Категория неактивна");
assert.equal(eventCatalogError(catalog, "active", "off"), "Подкатегория неактивна");
assert.equal(eventCatalogError(catalog, "active", "foreign"), "Подкатегория не относится к выбранной категории");
assert.equal(eventCatalogError(catalog, "active", null), null);
assert.equal(eventCatalogError(catalog, "active", "on"), null);
assert.equal(eventCatalogError(catalog, "missing", null), "Категория не найдена");
assert.equal(eventCatalogError(catalog, "active", "missing"), "Подкатегория не найдена");

const london = {
  id: "london-temp",
  title: "Температура в Лондоне — 20 сентября 2026",
  category: "Природа",
  categorySlug: "natural",
  subcategory: "Погода",
  subcategorySlug: "weather",
};
assert.equal(eventMatchesCatalogSearch(london, "", "en"), true);
assert.equal(eventMatchesCatalogSearch(london, "Weather", "en"), true);
assert.equal(eventMatchesCatalogSearch(london, "weather", "en"), true);
assert.equal(eventMatchesCatalogSearch(london, "Natural", "en"), true);
assert.equal(eventMatchesCatalogSearch(london, "Earthquakes", "en"), false);
assert.equal(eventMatchesCatalogSearch(london, "Погода", "ru"), true);
assert.equal(eventMatchesCatalogSearch(london, "природа", "ru"), true);
console.log("catalog tests passed");
