import type { MarketStatus, MarketSummary } from "./types";

const LAST_DAY_MS = 24 * 60 * 60 * 1_000;

const LIVE_STATUSES = new Set<MarketStatus>(["scheduled", "open"]);

/**
 * Home lists only live windows. Settled, resolving, and other historical rows stay off the catalogue;
 * a participant opens them from the profile or portfolio.
 */
export function selectHomeDiscoveryMarkets(
  markets: readonly MarketSummary[],
  featuredOrder: ReadonlyMap<string, number>,
): MarketSummary[] {
  const featured = markets
    .filter((market) => featuredOrder.has(market.id) && market.status === "open")
    .sort((left, right) => (featuredOrder.get(left.id) ?? 0) - (featuredOrder.get(right.id) ?? 0));
  const featuredIds = new Set(featured.map((market) => market.id));
  const scheduled = markets
    .filter((market) => market.status === "scheduled" && !featuredIds.has(market.id))
    .sort((left, right) => Date.parse(left.opensAt) - Date.parse(right.opensAt));
  const fallbackOpen = markets
    .filter((market) => market.status === "open" && !featuredIds.has(market.id))
    .sort((left, right) => Date.parse(left.closesAt) - Date.parse(right.closesAt));
  return [...featured, ...fallbackOpen, ...scheduled].slice(0, 100);
}

/**
 * Public markets only expose lifetime `volume`. Count a row only when it opened in the last 24 hours,
 * so the total cannot include trades from an older month/year window.
 */
export function listedVolumeInLastDay(markets: readonly Pick<MarketSummary, "opensAt" | "closesAt" | "volume">[], nowMs: number): number {
  return markets.reduce((total, market) => total + (openedInLastDay(market, nowMs) ? market.volume : 0), 0);
}

function openedInLastDay(market: Pick<MarketSummary, "opensAt">, nowMs: number): boolean {
  const opensAt = Date.parse(market.opensAt);
  return Number.isFinite(opensAt) && opensAt <= nowMs && nowMs - opensAt <= LAST_DAY_MS;
}

export function isLiveDiscoveryStatus(status: MarketStatus): boolean {
  return LIVE_STATUSES.has(status);
}
