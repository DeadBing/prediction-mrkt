import { publicOrigin } from "./seo";

/** Metadata origins come only from deployment configuration. */
export function resolveSiteUrl(configured?: string): URL {
  try {
    const url = new URL(configured ?? publicOrigin);
    if (["https:", "http:"].includes(url.protocol) && !url.username && !url.password) return new URL(url.origin);
  } catch { /* Fall back to the canonical domain for incomplete deployment configuration. */ }
  return new URL(publicOrigin);
}
