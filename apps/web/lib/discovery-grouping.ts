import type { DiscoveryEvent, MarketSummary } from "./types";

export type DiscoveryCard =
  | { kind: "market"; key: string; market: MarketSummary }
  | { kind: "event"; key: string; event: DiscoveryEvent; markets: MarketSummary[] };

/**
 * Folds markets into cards for discovery.
 *
 * An event becomes one card only when it declares a grouping and actually owns more than one visible market.
 * Every other market keeps its own card, which is what automated single-question events and legacy container
 * events both need: the container has no meaning for a reader, so its markets are shown individually.
 *
 * Input order is preserved, and a grouped card takes the position of its first market.
 */
export function buildDiscoveryCards(
  markets: readonly MarketSummary[],
  events: readonly DiscoveryEvent[],
): DiscoveryCard[] {
  const groupedEvents = new Map(
    events.filter((event) => event.grouping !== "none").map((event) => [event.id, event]),
  );

  const visibleByEvent = new Map<string, MarketSummary[]>();
  for (const market of markets) {
    if (!groupedEvents.has(market.eventId)) continue;
    const bucket = visibleByEvent.get(market.eventId);
    if (bucket) bucket.push(market);
    else visibleByEvent.set(market.eventId, [market]);
  }

  const cards: DiscoveryCard[] = [];
  const emitted = new Set<string>();
  for (const market of markets) {
    const event = groupedEvents.get(market.eventId);
    const siblings = event ? visibleByEvent.get(market.eventId) ?? [] : [];
    if (!event || siblings.length < 2) {
      cards.push({ kind: "market", key: market.id, market });
      continue;
    }

    if (emitted.has(event.id)) continue;
    emitted.add(event.id);
    cards.push({ kind: "event", key: event.id, event, markets: siblings });
  }

  return cards;
}

/** The share of the card a reader should see first: the highest probability among the grouped markets. */
export function leadingProbability(markets: readonly MarketSummary[]): number {
  return markets.reduce((highest, market) => {
    const best = market.outcomes[0]?.probability ?? 0;
    return best > highest ? best : highest;
  }, 0);
}

/**
 * The combined liquidity and volume of a grouped card. Reported as a sum because each market inside is fully
 * collateralised on its own, so the totals are additive.
 */
export function groupTotals(markets: readonly MarketSummary[]): { volume: number; liquidity: number; traders: number } {
  return markets.reduce(
    (totals, market) => ({
      volume: totals.volume + market.volume,
      liquidity: totals.liquidity + market.liquidity,
      traders: Math.max(totals.traders, market.traders),
    }),
    { volume: 0, liquidity: 0, traders: 0 },
  );
}
