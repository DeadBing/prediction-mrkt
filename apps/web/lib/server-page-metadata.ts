import type { Metadata } from "next";
import { brandName } from "./brand";
import { pageMetadata } from "./seo";
import type { Locale } from "./locale";
import { serverWhiteLabelToken } from "./server-white-label";
import { brandBasePath, platformWhiteLabelToken, withBrandPath } from "./white-label-path";
import { getWhiteLabelPreview } from "./white-label-request";
import { resolveSiteUrl } from "./site-url";

async function currentBrand() {
  const id = await serverWhiteLabelToken();
  return id === platformWhiteLabelToken ? null : getWhiteLabelPreview(id);
}

export async function currentSiteName(): Promise<string> {
  return (await currentBrand())?.name ?? brandName;
}

export async function sitePageMetadata(path: string, title: string, description: string, locale: Locale): Promise<Metadata> {
  const brand = await currentBrand();
  if (!brand) return pageMetadata(path, title, description, locale);
  const url = new URL(withBrandPath(brandBasePath(brand.id), path), resolveSiteUrl(process.env.NEXT_PUBLIC_SITE_URL)).href;
  const siteTitle = ["/about", "/how-it-works", "/leaderboard"].includes(path) ? title.replaceAll(brandName, () => brand.name) : title;
  const copy = description.replaceAll(brandName, () => brand.name);
  return { title: siteTitle, description: copy, robots: { index: false, follow: false },
    alternates: { canonical: url }, applicationName: brand.name,
    openGraph: { type: "website", siteName: brand.name, title: siteTitle, description: copy, url, images: [] },
    twitter: { card: "summary", title: siteTitle, description: copy, images: [] } };
}
