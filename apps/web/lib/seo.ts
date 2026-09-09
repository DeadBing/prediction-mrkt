import type { Metadata, MetadataRoute } from "next";
import { brandDomain, brandName } from "./brand";
import { pick, type Locale } from "./locale";

// The platform's canonical identity must not depend on an old build URL or an incoming Host header.
export const publicOrigin = `https://${brandDomain}`;
export const socialImage = `${publicOrigin}/premarex-social-preview.png`;

export function pageMetadata(path: string, title: string, description: string, locale: Locale): Metadata {
  const url = `${publicOrigin}${path}`;
  return {
    title: path === "/" ? { absolute: title } : title, description,
    alternates: { canonical: url },
    openGraph: { type: "website", url, siteName: brandName, title, description,
      locale: locale === "en" ? "en_US" : "ru_RU",
      images: [{ url: socialImage, width: 1200, height: 630, alt: title }] },
    twitter: { card: "summary_large_image", title, description, images: [socialImage] },
  };
}

export function websiteSchema(locale: Locale) {
  return {
    "@context": "https://schema.org", "@type": "WebSite",
    "@id": `${publicOrigin}/#website`, name: brandName, url: `${publicOrigin}/`,
    inLanguage: locale,
    description: pick(locale,
      "Рынки прогнозов на виртуальный баланс VUSD без денежной стоимости.",
      "Prediction markets using a virtual VUSD balance with no cash value."),
  };
}

export function jsonLd(value: unknown): string {
  return JSON.stringify(value).replace(/</g, "\\u003c");
}

export interface SitemapMarket { id: string; eventId: string; status: string }
export interface SitemapEvent { id: string; grouping: string }

export function sitemapEntries(markets: SitemapMarket[], events: SitemapEvent[]): MetadataRoute.Sitemap {
  const paths = new Set(["/", "/about", "/how-it-works", "/leaderboard"]);
  const counts = new Map<string, Set<string>>();
  const publicStatuses = new Set(["Scheduled", "Open", "Suspended", "Closing", "Closed", "Resolving", "Settling", "Settled", "Cancelled"]);
  for (const market of markets) {
    if (!publicStatuses.has(market.status)) continue;
    paths.add(`/markets/id/${encodeURIComponent(market.id)}`);
    const ids = counts.get(market.eventId) ?? new Set<string>();
    ids.add(market.id);
    counts.set(market.eventId, ids);
  }
  for (const event of events) {
    if ((event.grouping === "Independent" || event.grouping === "MutuallyExclusive") && (counts.get(event.id)?.size ?? 0) > 1) {
      paths.add(`/events/id/${encodeURIComponent(event.id)}`);
    }
  }
  return [...paths].sort().map((path) => ({ url: `${publicOrigin}${path}` }));
}
