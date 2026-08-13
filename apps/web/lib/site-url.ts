// Next.js inlines NEXT_PUBLIC_* at build time, so the public origin is read from a plain server
// variable instead. One image can then serve any environment without a rebuild.
export const developmentSiteUrl = "http://localhost:8080";

export function parseSiteUrl(configured: string | undefined): URL {
  const trimmed = configured?.trim();
  if (trimmed) {
    try {
      return new URL(trimmed);
    } catch {
      return new URL(developmentSiteUrl);
    }
  }
  return new URL(developmentSiteUrl);
}

export function siteUrl(): URL {
  return parseSiteUrl(process.env.APP_PUBLIC_URL ?? process.env.NEXT_PUBLIC_SITE_URL);
}

export function absoluteUrl(path: string): string {
  return new URL(path, siteUrl()).toString();
}
