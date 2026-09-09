import "server-only";

import { cache } from "react";
import { headers } from "next/headers";
import { predictionMarketApi } from "./api";
import type { WhiteLabelColorScheme, WhiteLabelPreview } from "./types";
import type { Theme } from "./theme";

/** Must match the header `proxy.ts` sets; kept here so a server read and the proxy cannot drift apart. */
const requestPathHeader = "x-premarex-path";

const brandPath = /^\/white-labels\/([0-9a-fA-F-]{36})\/?$/;

/**
 * The brand this request renders, or null for the platform itself. Only the brand route sets the path header, so
 * every other page skips the lookup entirely.
 *
 * Cached per request because both the layout's metadata and its body need the brand, and the adapter reads with
 * `no-store` — without this the same brand would be fetched twice for one render.
 */
export const resolveRequestBrand = cache(async (): Promise<WhiteLabelPreview | null> => {
  const path = (await headers()).get(requestPathHeader);
  const id = path?.match(brandPath)?.[1];
  if (!id) return null;
  return predictionMarketApi.getWhiteLabelPreview(id);
});

/**
 * Picks the palette a viewer should see: their own theme when the brand designed it, otherwise whatever the brand
 * does have. A brand with no palette at all still renders, on the platform's own colours.
 */
export function selectBrandScheme(brand: WhiteLabelPreview, theme: Theme): WhiteLabelColorScheme | null {
  const wanted = theme === "light" ? "Light" : "Dark";
  return brand.colorSchemes.find((scheme) => scheme.mode === wanted) ?? brand.colorSchemes[0] ?? null;
}

export { brandChromeOf, type BrandChrome } from "./white-label-chrome";
