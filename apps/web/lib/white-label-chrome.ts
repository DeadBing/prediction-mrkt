import type { WhiteLabelPreview } from "./types";

/**
 * What the shared header and footer need in order to show a brand instead of the platform. It lives apart from
 * `white-label-request.ts` because that module is server-only, and the header is a client component.
 */
export interface BrandChrome {
  name: string;
  logoUrl: string | null;
  homeHref: string;
}

export function brandChromeOf(brand: WhiteLabelPreview, isLight: boolean): BrandChrome {
  return {
    name: brand.name,
    logoUrl: (isLight ? brand.logoUrl : brand.logoDarkUrl ?? brand.logoUrl)?.trim() || null,
    homeHref: `/white-labels/${brand.id}`,
  };
}

/** The two initials a brand mark falls back to when the brand gave no logo image. */
export function brandInitials(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean);
  if (!words.length) return "WL";
  const letters = words.length === 1 ? words[0].slice(0, 2) : `${words[0][0]}${words[1][0]}`;
  return letters.toLocaleUpperCase("ru");
}
