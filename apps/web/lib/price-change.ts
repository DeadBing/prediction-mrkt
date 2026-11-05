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

/** Percentage points with one decimal and an explicit sign: `+4,1 п.п.`, `−1,8 pp`, `0,0 п.п.`. */
export function formatPriceChange(points: number, locale: Locale): string {
  const value = new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(Math.abs(points));
  const rounded = Math.round(Math.abs(points) * 10);
  const sign = rounded === 0 ? "" : points > 0 ? "+" : "−";
  return `${sign}${value} ${locale === "en" ? "pp" : "п.п."}`;
}
