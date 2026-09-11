import { localizedCategoryLabel } from "./category-copy";
import { economicReleaseFamilyEyebrow, economicReleaseRowLabel } from "./economic-release-copy";
import { footballFamilyEyebrow, footballRowLabel } from "./football-copy";
import { localeTag, type Locale } from "./locale";
import { naturalEarthquakeFamilyEyebrow, naturalEarthquakeRowLabel, naturalWeatherFamilyEyebrow, naturalWeatherRowLabel } from "./natural-copy";
import { priceDirectionRowLabel } from "./price-direction-copy";
import type { MarketSummary } from "./types";

export type GroupedMarketLabelSource = Pick<
  MarketSummary,
  "title" | "economicRelease" | "naturalEarthquake" | "naturalWeather" | "footballMatch"
>;

export type GroupedEventEyebrowSource = Pick<
  MarketSummary,
  "eyebrow" | "category" | "economicRelease" | "naturalEarthquake" | "naturalWeather" | "footballMatch"
>;

export type DiscoverySearchMarket = Pick<MarketSummary, "title" | "eyebrow"> & Partial<Pick<MarketSummary, "kind" | "strikePrice">> & GroupedMarketLabelSource;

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
  if (market.footballMatch) return footballRowLabel(market.footballMatch, locale);
  return market.title;
}

export type DiscoveryRowLabelSource = GroupedMarketLabelSource & Partial<Pick<MarketSummary, "kind" | "strikePrice">>;

/**
 * The short condition on any discovery register row. Grouped families keep their structured labels; hourly
 * crypto and Forex/CFD use the frozen strike or a rise verb so they share the same line as an economic variant.
 */
export function discoveryMarketRowLabel(market: DiscoveryRowLabelSource, locale: Locale): string {
  if (market.economicRelease || market.naturalEarthquake || market.naturalWeather || market.footballMatch) {
    return groupedMarketRowLabel(market, locale);
  }
  if (market.kind === "price_direction") return priceDirectionRowLabel(market, locale);
  return groupedMarketRowLabel(market, locale);
}

/**
 * The event-level eyebrow names the family, not the first market's variant or kind. A CPI card therefore reads
 * "Economy · Economic release" even when the first row is Increase.
 */
export function groupedEventEyebrow(market: GroupedEventEyebrowSource, locale: Locale): string {
  const family = market.economicRelease
    ? economicReleaseFamilyEyebrow(locale)
    : market.naturalEarthquake
      ? naturalEarthquakeFamilyEyebrow(locale)
      : market.naturalWeather
        ? naturalWeatherFamilyEyebrow(locale)
        : market.footballMatch
          ? footballFamilyEyebrow(locale)
          : null;
  if (!family) return market.eyebrow;
  const category = localizedCategoryLabel(market.category, locale);
  return category ? `${category} · ${family}` : family;
}

/** Title, market eyebrow, and the short row the card actually shows — so a search for the visible label hits. */
export function discoveryMarketHaystack(market: DiscoverySearchMarket, locale: Locale): string {
  return `${market.title} ${market.eyebrow} ${discoveryMarketRowLabel(market, locale)}`;
}

export function discoveryMarketMatchesQuery(
  market: DiscoverySearchMarket,
  query: string,
  locale: Locale,
): boolean {
  const normalized = query.trim().toLocaleLowerCase(localeTag(locale));
  if (!normalized) return true;
  return discoveryMarketHaystack(market, locale).toLocaleLowerCase(localeTag(locale)).includes(normalized);
}

/** Opens the market ticket on the quoted side. An unknown outcome id is ignored by the market page. */
export function marketOutcomeHref(marketId: string, outcomeId: string): string {
  return `/markets/id/${encodeURIComponent(marketId)}?outcome=${encodeURIComponent(outcomeId)}`;
}
