import { localeTag, type Locale } from "./locale";

/**
 * The period an outcome's `priceChange` covers. The API starts it at the later of `opensAt` and 24 hours before the
 * read, so a market younger than a day reports the change since it opened, and an older one the change over a day.
 */
export type PriceChangePeriod = "since_open" | "day";

export function priceChangePeriod(priceChangeSince: string | null, opensAt: string): PriceChangePeriod | null {
  if (!priceChangeSince) return null;
  const since = Date.parse(priceChangeSince);
  const opened = Date.parse(opensAt);
  if (!Number.isFinite(since)) return null;
  return Number.isFinite(opened) && since === opened ? "since_open" : "day";
}

export type PriceChangeDirection = "positive" | "negative" | "flat";

/** Sign direction aligned with {@link formatPriceChange}'s 1-decimal rounding so 0.0 never renders red or green. */
export function priceChangeDirection(points: number): PriceChangeDirection {
  const tenths = Math.round(points * 10);
  return tenths > 0 ? "positive" : tenths < 0 ? "negative" : "flat";
}

export function priceChangePeriodLabel(period: PriceChangePeriod, locale: Locale): string {
  return period === "since_open"
    ? locale === "en" ? "since open" : "с открытия"
    : locale === "en" ? "in 24h" : "за 24 ч";
}

/** Percentage points with one decimal and an explicit sign: `+4,1 п.п.`, `−1,8 pp`, `0,0 п.п.`. */
export function formatPriceChange(points: number, locale: Locale): string {
  const value = new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(Math.abs(points));
  const direction = priceChangeDirection(points);
  const sign = direction === "flat" ? "" : direction === "positive" ? "+" : "−";
  return `${sign}${value} ${locale === "en" ? "pp" : "п.п."}`;
}
