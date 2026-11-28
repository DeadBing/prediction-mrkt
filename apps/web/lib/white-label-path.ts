/**
 * Brand-scoped navigation (ADR 0004). A visitor on `/white-labels/{id}/…` stays on that white label: every internal
 * link and redirect keeps the prefix, and every API request names the white label it is made for. A custom domain
 * will later resolve to the same identifier, and these helpers then see an empty prefix.
 */

export const whiteLabelHeader = "X-Premarex-White-Label";
export const platformWhiteLabelToken = "platform";

const brandIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The brand identifier of a `/white-labels/{id}` path, or `null` on a platform route. */
export function brandIdFromPath(pathname: string | null | undefined): string | null {
  if (!pathname) return null;
  const segments = pathname.split("?")[0].split("/");
  if (segments[1] !== "white-labels") return null;
  const candidate = segments[2] ?? "";
  return brandIdPattern.test(candidate) ? candidate.toLowerCase() : null;
}

export function brandBasePath(brandId: string | null | undefined): string {
  return brandId ? `/white-labels/${brandId}` : "";
}

/** The header value an API request carries: the brand ID, or the platform token. */
export function whiteLabelToken(brandId: string | null | undefined): string {
  return brandId ?? platformWhiteLabelToken;
}

/**
 * Prefixes an internal absolute path with the brand base path. External, protocol-relative and API URLs, and links
 * that already address a white label, are returned unchanged.
 */
export function withBrandPath(basePath: string, href: string): string {
  if (!basePath || !href.startsWith("/") || href.startsWith("//")) return href;
  if (href === basePath || href.startsWith(`${basePath}/`) || href.startsWith(`${basePath}?`) || href.startsWith(`${basePath}#`)) return href;
  if (href.startsWith("/api/") || href === "/api" || href.startsWith("/white-labels/") || href === "/white-labels") return href;
  if (href === "/") return basePath;
  if (href.startsWith("/?") || href.startsWith("/#")) return `${basePath}${href.slice(1)}`;
  return `${basePath}${href}`;
}

/** The platform-relative path of a brand page, for active-link checks shared with the platform. */
export function stripBrandPath(pathname: string, basePath: string): string {
  if (!basePath || pathname.slice(0, basePath.length).toLowerCase() !== basePath.toLowerCase() ||
      (pathname.length > basePath.length && !"/?#".includes(pathname[basePath.length]))) return pathname;
  const rest = pathname.slice(basePath.length);
  return rest === "" ? "/" : rest;
}

/** A ticket can return only to a market in the same tenant. Rebuild the destination from known route fields. */
export function authReturnPath(value: string | undefined, base: string): string {
  const fallback = withBrandPath(base, "/portfolio");
  if (!value || value.length > 2048 || !value.startsWith("/") || /[%\\#\s]/.test(value)) return fallback;
  const route = stripBrandPath(value, base);
  if (base && route === value) return fallback;
  const match = /^\/markets\/(id\/)?([A-Za-z0-9_-]+)(?:\?outcome=([A-Za-z0-9_-]+))?$/.exec(route);
  if (!match) return fallback;
  return withBrandPath(base, `/markets/${match[1] ?? ""}${match[2]}${match[3] ? `?outcome=${match[3]}` : ""}`);
}
