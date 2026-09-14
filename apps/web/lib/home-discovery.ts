import type { MarketStatus, MarketSummary } from "./types";
import type { DiscoveryEvent } from "./types";
import { buildDiscoveryCards, groupTotals } from "./discovery-grouping";
import { discoveryMarketMatchesQuery } from "./grouped-market-copy";
import { pick, type Locale } from "./locale";

export type DiscoveryFilters = {
  category: string;
  family: "all" | "natural_weather" | "natural_earthquake";
  location: string;
  query: string;
  sort: "recommended" | "volume" | "closing";
};

export function discoveryLocation(market: MarketSummary, locale: Locale): { value: string; label: string } | null {
  const weather = market.naturalWeather;
  if (weather) return { value: weather.cityCode, label: pick(locale, weather.cityNameRu, weather.cityNameEn) };
  const earthquake = market.naturalEarthquake;
  if (earthquake) return { value: earthquake.countryCode, label: pick(locale, earthquake.countryNameRu, earthquake.countryNameEn) };
  const country = market.economicRelease?.country;
  if (country) return { value: country, label: new Intl.DisplayNames([locale], { type: "region" }).of(country) ?? country };
  const football = market.footballMatch;
  if (football) {
    return {
      value: football.sportKey,
      label: pick(locale, football.leagueTitleRu, football.leagueTitleEn),
    };
  }
  return null;
}

export function selectFilteredDiscoveryCards(
  markets: readonly MarketSummary[], events: readonly DiscoveryEvent[], filters: DiscoveryFilters, locale: Locale,
) {
  // Filter before folding: matching a single question must still open that specific market.
  const visible = markets.filter((market) =>
    (filters.category === "all" || market.category === filters.category)
    && (filters.family === "all" || market.kind === filters.family)
    && (filters.location === "all" || discoveryLocation(market, locale)?.value === filters.location)
    && discoveryMarketMatchesQuery(market, filters.query, locale));
  const cards = buildDiscoveryCards(visible, events);
  const rows = (card: typeof cards[number]) => card.kind === "event" ? card.markets : [card.market];
  if (filters.sort === "volume") cards.sort((a, b) => groupTotals(rows(b)).volume - groupTotals(rows(a)).volume);
  if (filters.sort === "closing") {
    const closing = (card: typeof cards[number]) => Math.min(...rows(card).map((market) => Date.parse(market.tradingClosesAt ?? market.closesAt)));
    cards.sort((a, b) => closing(a) - closing(b));
  }
  return cards;
}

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
