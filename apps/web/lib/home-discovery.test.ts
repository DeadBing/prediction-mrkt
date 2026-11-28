import assert from "node:assert/strict";
import { discoveryLocation, selectFilteredDiscoveryCards, selectHomeDiscoveryMarkets, sumVolume24h, type DiscoveryFilters } from "./home-discovery";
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
    volume24h: volume,
    priceChangeSince: opensAt,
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

assert.equal(sumVolume24h([{ volume24h: 1.25 }, { volume24h: 0 }, { volume24h: 3.0001 }]), 4.2501);
assert.equal(sumVolume24h([]), 0);
// One market from an API without the field makes the total unknown, never an undercount.
assert.equal(sumVolume24h([{ volume24h: 5 }, { volume24h: null }]), null);

const filters: DiscoveryFilters = { category: "all", family: "all", location: "all", query: "", sort: "recommended" };
const largeCatalog = Array.from({ length: 125 }, (_, i) => market(`question-${i}`, "open", "2026-08-18T06:00:00Z", i));
const discoverable = selectHomeDiscoveryMarkets(largeCatalog, new Map());
assert.equal(selectFilteredDiscoveryCards(discoverable, [], { ...filters, query: "question-124" }, "en")[0]?.key, "question-124");
assert.equal(selectFilteredDiscoveryCards(discoverable, [], { ...filters, sort: "volume" }, "en")[0]?.key, "question-124");
const catalog = (overrides: Partial<DiscoveryFilters>, locale: "ru" | "en" = "ru") =>
  selectFilteredDiscoveryCards(homeSnapshot.markets, homeSnapshot.events, { ...filters, ...overrides }, locale);

// Families and locations come from the same structured facts in live and mock models, never from title parsing.
for (const locale of ["ru", "en"] as const) {
  const weather = catalog({ category: "natural", family: "natural_weather", location: "tokyo" }, locale);
  assert.equal(weather.length, 1);
  assert.equal(weather[0].kind, "event");
  assert.ok(weather[0].kind === "event" && weather[0].markets.every((item) => item.kind === "natural_weather"));
  assert.equal(catalog({ category: "natural", family: "natural_weather", location: "JP" }, locale).length, 0);
  assert.equal(catalog({ category: "natural", family: "natural_earthquake", location: "JP" }, locale).length, 1);
  assert.equal(catalog({ category: "economy", location: "US" }, locale).length, 1);
  assert.equal(catalog({ category: "crypto", family: "natural_weather" }, locale).length, 0);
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

console.log("home-discovery tests passed");
