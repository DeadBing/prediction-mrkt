import assert from "node:assert/strict";
import { changeDiscoverySection, discoverySubcategories, selectCatalogMarkets, discoveryLocation, listedVolumeInLastDay, selectFilteredDiscoveryCards, selectHomeDiscoveryMarkets, type DiscoveryFilters } from "./home-discovery";
import { homeSnapshot } from "./mock-data";
import type { MarketSummary } from "./types";

function market(
  id: string,
  status: MarketSummary["status"],
  closesAt: string,
  volume = 10,
  opensAt = "2026-08-18T04:00:00.000Z",
): MarketSummary {
  return {
    id,
    slug: id,
    eventId: `event-${id}`,
    eyebrow: "Crypto",
    title: id,
    category: "crypto",
    kind: "price_direction",
    status,
    opensAt,
    closesAt,
    tradingClosesAt: null,
    acceptsOrders: status === "open",
    outcomes: [],
    volume,
    traders: 1,
    liquidity: 0,
    sparkline: [],
  };
}

const now = Date.parse("2026-08-18T05:30:00.000Z");

{
  const open = market("btc-live", "open", "2026-08-18T06:00:00.000Z", 1);
  const settled = market("btc-prev", "settled", "2026-08-18T05:00:00.000Z", 12);
  const old = market("btc-old", "settled", "2026-08-16T05:00:00.000Z", 99);
  const scheduled = market("btc-next", "scheduled", "2026-08-18T07:00:00.000Z", 0, "2026-08-18T06:00:00.000Z");
  const selected = selectHomeDiscoveryMarkets(
    [old, settled, scheduled, open],
    new Map([["btc-live", 0]]),
  );
  assert.deepEqual(selected.map((item) => item.id), ["btc-live", "btc-next"]);
}

assert.equal(
  listedVolumeInLastDay([
    market("a", "settled", "2026-08-18T05:00:00.000Z", 8, "2026-08-18T04:00:00.000Z"),
    market("b", "open", "2026-08-18T06:00:00.000Z", 3, "2026-08-18T05:00:00.000Z"),
    market("c", "settled", "2026-08-16T05:00:00.000Z", 40, "2026-08-16T04:00:00.000Z"),
    market("month", "open", "2026-09-01T00:00:00.000Z", 99, "2026-08-01T00:00:00.000Z"),
  ], now),
  11,
);

const filters: DiscoveryFilters = { category: "all", subcategory: "all", location: "all", query: "", sort: "recommended" };
const catalog = (overrides: Partial<DiscoveryFilters>, locale: "ru" | "en" = "ru") =>
  selectFilteredDiscoveryCards(homeSnapshot.markets, homeSnapshot.events, { ...filters, ...overrides }, locale, homeSnapshot.categories);

// Families and locations come from the same structured facts in live and mock models, never from title parsing.
for (const locale of ["ru", "en"] as const) {
  const weather = catalog({ category: "natural", subcategory: "mock-weather", location: "tokyo" }, locale);
  assert.equal(weather.length, 1);
  assert.equal(weather[0].kind, "event");
  assert.ok(weather[0].kind === "event" && weather[0].markets.every((item) => item.kind === "natural_weather"));
  assert.equal(catalog({ category: "natural", subcategory: "mock-weather", location: "JP" }, locale).length, 0);
  assert.equal(catalog({ category: "natural", subcategory: "mock-earthquakes", location: "JP" }, locale).length, 1);
  assert.equal(catalog({ category: "economy", location: "US" }, locale).length, 1);
  assert.equal(catalog({ category: "crypto", subcategory: "mock-weather" }, locale).length, 0);
}
const weatherMarket = homeSnapshot.markets.find((item) => item.naturalWeather)!;
assert.equal(discoveryLocation(weatherMarket, "ru")?.label, "Токио");
assert.equal(discoveryLocation(weatherMarket, "en")?.label, "Tokyo");
assert.equal(catalog({ query: "no-such-market-12345" }).length, 0);

// Sort by the whole event's volume, retaining its questions and the source order.
{
  const a = { ...market("one", "open", "2026-08-18T08:00:00Z", 6), eventId: "group" };
  const b = { ...market("two", "open", "2026-08-18T08:00:00Z", 6), eventId: "group" };
  const single = { ...market("single", "open", "2026-08-18T09:00:00Z", 10), tradingClosesAt: "2026-08-18T05:42:00Z" };
  const input = [single, a, b];
  const events = [{ id: "group", title: "Group", grouping: "independent" as const, marketCount: 2, seriesKey: null }];
  const sorted = selectFilteredDiscoveryCards(input, events, { ...filters, sort: "volume" }, "ru");
  assert.deepEqual(sorted.map((item) => item.key), ["group", "single"]);
  assert.deepEqual(selectFilteredDiscoveryCards(input, events, { ...filters, sort: "closing" }, "ru").map((item) => item.key), ["single", "group"]);
  assert.deepEqual(input.map((item) => item.id), ["single", "one", "two"]);
  assert.equal(sorted[0].kind === "event" && sorted[0].markets.length, 2);
  const searched = selectFilteredDiscoveryCards(input, events, { ...filters, query: "one" }, "en");
  assert.equal(searched.length, 1);
  assert.equal(searched[0].kind, "market");
  assert.equal(searched[0].key, "one");
}

// Manual and grouped markets follow their event's catalog assignment, irrespective of template.
{
  const categories = homeSnapshot.categories;
  const manual = { ...market("london", "open", "2026-09-20T23:00:00Z"), category: "natural", kind: "manual" as const };
  const sibling = { ...manual, id: "london-low" };
  const event = { id: manual.eventId, title: "London", grouping: "independent" as const, marketCount: 2, seriesKey: null, subcategoryId: "mock-weather" };
  const selected = { ...filters, category: "natural", subcategory: "mock-weather" };
  const cards = selectFilteredDiscoveryCards([manual, sibling], [event], selected, "en", categories);
  assert.equal(cards.length, 1);
  assert.equal(cards[0].kind, "event");
  assert.equal(selectFilteredDiscoveryCards([manual], [event], { ...selected, subcategory: "mock-earthquakes" }, "en", categories).length, 0);
  assert.equal(selectFilteredDiscoveryCards([manual], [{ ...event, subcategoryId: null }], selected, "en", categories).length, 0);
  assert.equal(selectFilteredDiscoveryCards([manual], [{ ...event, subcategoryId: null }], { ...selected, subcategory: "all" }, "en", categories).length, 1);

  const legacy = { ...weatherMarket, eventId: "legacy" };
  const legacyEvent = { ...event, id: "legacy", subcategoryId: null };
  assert.equal(selectCatalogMarkets([manual, legacy], [event, legacyEvent], categories, "natural", "mock-weather").length, 2);
  assert.equal(selectCatalogMarkets([legacy], [{ ...legacyEvent, subcategoryId: "mock-earthquakes" }], categories, "natural", "mock-weather").length, 0);
  const oldCatalog = categories.map((item) => ({ ...item, subcategories: [] }));
  const oldWeather = discoverySubcategories(oldCatalog.find((item) => item.slug === "natural"), "en").find((item) => item.slug === "weather")!;
  assert.equal(selectCatalogMarkets([legacy], [legacyEvent], oldCatalog, "natural", oldWeather.id).length, 1);
  assert.equal(discoverySubcategories(categories.find((item) => item.slug === "natural"), "en").length, 2, "No duplicate legacy/catalog filters");

  const sports = { id: "sports", slug: "sports", label: "Sports", count: 1, subcategories: [{ id: "tennis", slug: "tennis", label: "Tennis" }] };
  const tennis = { ...manual, category: "sports" };
  assert.equal(selectCatalogMarkets([tennis], [{ ...event, subcategoryId: "tennis" }], [sports], "sports", "tennis").length, 1);
  assert.equal(selectCatalogMarkets([tennis], [{ ...event, subcategoryId: "tennis" }], [sports], "sports", "missing").length, 0);
  assert.equal(selectCatalogMarkets([tennis], [{ ...event, subcategoryId: "tennis" }], [...categories, sports], "natural", "tennis").length, 0);
  assert.deepEqual(changeDiscoverySection({ ...selected, location: "tokyo", query: "London" }, "sports"), { ...filters, category: "sports", query: "London" });
  assert.equal(changeDiscoverySection({ ...selected, location: "tokyo" }, "natural", "mock-earthquakes").location, "all");
}

console.log("home-discovery tests passed");
