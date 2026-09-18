import "server-only";

import { cache } from "react";
import { predictionMarketApi } from "./api";
import type { WhiteLabelColorScheme, WhiteLabelPreview } from "./types";
import type { Theme } from "./theme";

/** The dynamic route passes its ID explicitly; layout, page and metadata share one read per server request. */
export const getWhiteLabelPreview = cache((id: string): Promise<WhiteLabelPreview | null> =>
  predictionMarketApi.getWhiteLabelPreview(id));

/**
 * Picks the palette a viewer should see: their own theme when the brand designed it, otherwise whatever the brand
 * does have. A brand with no palette at all still renders, on the platform's own colours.
 */
export function selectBrandScheme(brand: WhiteLabelPreview, theme: Theme): WhiteLabelColorScheme | null {
  const wanted = theme === "light" ? "Light" : "Dark";
  return brand.colorSchemes.find((scheme) => scheme.mode === wanted) ?? brand.colorSchemes[0] ?? null;
}

export { brandChromeOf, type BrandChrome } from "./white-label-chrome";
