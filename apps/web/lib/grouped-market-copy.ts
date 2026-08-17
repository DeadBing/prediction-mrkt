import { economicReleaseRowLabel } from "./economic-release-copy";
import { naturalEarthquakeRowLabel, naturalWeatherRowLabel } from "./natural-copy";
import type { Locale } from "./locale";
import type { MarketSummary } from "./types";

export type GroupedMarketLabelSource = Pick<
  MarketSummary,
  "title" | "economicRelease" | "naturalEarthquake" | "naturalWeather"
>;

/**
 * The short name of one market when it sits inside a grouped event. The event heading already carries the shared
 * occurrence, so the row is composed from structured facts and never by parsing the authored title.
 *
 * A market without those facts keeps its full title: there is nothing safe to strip.
 */
export function groupedMarketRowLabel(market: GroupedMarketLabelSource, locale: Locale): string {
  if (market.economicRelease) return economicReleaseRowLabel(market.economicRelease, locale);
  if (market.naturalEarthquake) return naturalEarthquakeRowLabel(market.naturalEarthquake, locale);
  if (market.naturalWeather) return naturalWeatherRowLabel(market.naturalWeather, locale);
  return market.title;
}

/** Opens the market ticket on the quoted side. An unknown outcome id is ignored by the market page. */
export function marketOutcomeHref(marketId: string, outcomeId: string): string {
  return `/markets/id/${marketId}?outcome=${encodeURIComponent(outcomeId)}`;
}
