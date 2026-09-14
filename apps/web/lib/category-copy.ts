import { pick, type Locale } from "./locale";

/**
 * The four catalog slugs the product localises. An unknown slug keeps the authored title so a future category
 * still has a label instead of disappearing.
 */
export function localizedCategoryLabel(
  slug: string | undefined,
  locale: Locale,
  fallback?: string,
): string | undefined {
  if (slug === "crypto") return pick(locale, "Криптовалюты", "Cryptocurrency");
  if (slug === "forex") return pick(locale, "Forex и CFD", "Forex & CFDs");
  if (slug === "economy") return pick(locale, "Экономика", "Economy");
  if (slug === "natural") return pick(locale, "Природа", "Natural");
  if (slug === "sports") return pick(locale, "Спорт", "Sports");
  return fallback;
}
