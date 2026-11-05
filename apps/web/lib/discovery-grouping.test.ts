import assert from "node:assert/strict";
import { buildDiscoveryCards, groupTotals, leadingProbability } from "./discovery-grouping";
import type { DiscoveryEvent, MarketSummary } from "./types";

function market(id: string, eventId: string, probability = 50, volume = 100, traders = 5): MarketSummary {
  return {
    id,
    slug: id,
    eventId,
    eyebrow: "Eyebrow",
    title: `Market ${id}`,
    category: "economy",
    kind: "economic_release",
    status: "open",
    opensAt: "2026-08-13T10:00:00.000Z",
    closesAt: "2026-08-13T12:25:00.000Z",
    tradingClosesAt: null,
    acceptsOrders: true,
    outcomes: [
      { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability, priceChange: null, color: "#c9ff65" },
      { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - probability, priceChange: null, color: "#ff7b72" },
    ],
    volume,
    volume24h: 0,
    priceChangeSince: null,
    traders,
    liquidity: 10,
    sparkline: [],
  };
}

function event(id: string, grouping: DiscoveryEvent["grouping"], marketCount: number): DiscoveryEvent {
  return { id, title: `Event ${id}`, grouping, seriesKey: null, marketCount };
}

// A grouped event with several markets becomes one card at the position of its first market.
{
  const markets = [market("a", "solo"), market("i", "grp", 60), market("d", "grp", 20), market("u", "grp", 20), market("z", "solo2")];
  const events = [event("solo", "none", 1), event("grp", "mutually_exclusive", 3), event("solo2", "none", 1)];

  const cards = buildDiscoveryCards(markets, events);

  assert.equal(cards.length, 3);
  assert.deepEqual(cards.map((card) => card.kind), ["market", "event", "market"]);
  assert.equal(cards[0].kind === "market" && cards[0].market.id, "a");
  assert.equal(cards[1].kind === "event" && cards[1].event.id, "grp");
  assert.deepEqual(cards[1].kind === "event" ? cards[1].markets.map((item) => item.id) : [], ["i", "d", "u"]);
  assert.equal(cards[2].kind === "market" && cards[2].market.id, "z");
}

// A container event is never a card: every automated single-question event and every legacy bucket behaves this way.
{
  const markets = [market("btc", "bucket"), market("eth", "bucket")];
  const cards = buildDiscoveryCards(markets, [event("bucket", "none", 2)]);

  assert.equal(cards.length, 2);
  assert.ok(cards.every((card) => card.kind === "market"));
}

// An independent group is still a card; only the copy differs from a mutually exclusive one.
{
  const markets = [market("one", "indep"), market("two", "indep")];
  const cards = buildDiscoveryCards(markets, [event("indep", "independent", 2)]);

  assert.equal(cards.length, 1);
  assert.equal(cards[0].kind, "event");
  assert.equal(cards[0].kind === "event" && cards[0].event.grouping, "independent");
}

// A grouped event with only one visible market collapses, so filtering to one variant still shows that market.
{
  const markets = [market("i", "grp", 60)];
  const cards = buildDiscoveryCards(markets, [event("grp", "mutually_exclusive", 3)]);

  assert.equal(cards.length, 1);
  assert.equal(cards[0].kind, "market");
  assert.equal(cards[0].kind === "market" && cards[0].market.id, "i");
}

// A market whose event is missing from the list is still shown rather than dropped.
{
  const cards = buildDiscoveryCards([market("orphan", "unknown")], []);

  assert.equal(cards.length, 1);
  assert.equal(cards[0].kind, "market");
}

// Keys are stable and unique so React never reuses a card across renders.
{
  const markets = [market("i", "grp", 60), market("d", "grp", 20), market("solo-market", "solo")];
  const cards = buildDiscoveryCards(markets, [event("grp", "mutually_exclusive", 2), event("solo", "none", 1)]);
  const keys = cards.map((card) => card.key);

  assert.equal(new Set(keys).size, keys.length);
  assert.deepEqual(keys, ["grp", "solo-market"]);
}

assert.equal(leadingProbability([market("i", "grp", 60), market("d", "grp", 20)]), 60);
assert.equal(leadingProbability([]), 0);

{
  const totals = groupTotals([market("i", "grp", 60, 100, 7), market("d", "grp", 20, 250, 3)]);

  // Volume and liquidity are additive because each market is collateralised on its own; traders are not, because
  // the same person can trade several variants of the release.
  assert.equal(totals.volume, 350);
  assert.equal(totals.liquidity, 20);
  assert.equal(totals.traders, 7);
}

console.log("discovery-grouping tests passed");
