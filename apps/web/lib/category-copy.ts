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

export function localizedSubcategoryLabel(slug: string, locale: Locale, fallback: string): string {
  if (slug === "weather") return pick(locale, "Погода", "Weather");
  if (slug === "earthquakes") return pick(locale, "Землетрясения", "Earthquakes");
  return fallback;
}

export function mapCatalogSubcategories(
  children: readonly { id: string; slug: string; title: string }[] | undefined,
  locale: Locale,
) {
  return (children ?? []).map((child) => ({
    id: child.id, slug: child.slug, label: localizedSubcategoryLabel(child.slug, locale, child.title),
  }));
}
