/**
 * White-label scope of the admin panel (ADR 0004). A white-label administrator always works inside its own white
 * label, enforced by the API. A platform administrator may narrow client views to one white label; the choice lives
 * in a cookie so server-rendered pages and browser requests apply the same filter.
 */
export const adminWhiteLabelCookie = "premarex_admin_wl";

const idPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Adds `whiteLabelId` to a query string unless one is already present or no valid filter is selected. */
export function withWhiteLabelFilter(query: string, whiteLabelId: string | null | undefined): string {
  if (!whiteLabelId || !idPattern.test(whiteLabelId)) return query;
  const params = new URLSearchParams(query);
  if (!params.has("whiteLabelId")) params.set("whiteLabelId", whiteLabelId);
  return params.toString();
}

export function browserSelectedWhiteLabel(): string | null {
  if (typeof document === "undefined") return null;
  const match = document.cookie.split(";").map((part) => part.trim()).find((part) => part.startsWith(`${adminWhiteLabelCookie}=`));
  const value = match ? decodeURIComponent(match.slice(adminWhiteLabelCookie.length + 1)) : "";
  return idPattern.test(value) ? value : null;
}

export function setBrowserSelectedWhiteLabel(whiteLabelId: string | null) {
  if (typeof document === "undefined") return;
  document.cookie = whiteLabelId
    ? `${adminWhiteLabelCookie}=${encodeURIComponent(whiteLabelId)}; path=/; samesite=lax; max-age=31536000`
    : `${adminWhiteLabelCookie}=; path=/; samesite=lax; max-age=0`;
}
