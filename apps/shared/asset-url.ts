/** Mirrors the persisted image URL contract in Domain.Common.AssetUrl, including previously stored values. */
export function safeAssetUrl(value: string | null | undefined): string | null {
  const text = value?.trim();
  if (!text || text.length > 2048 || text.includes("\\") || /\p{Cc}/u.test(text)) return null;
  if (text.startsWith("/")) {
    const path = text.split("?", 1)[0];
    if (path.startsWith("//") || path.includes("%") || path.split("/").includes("..")) return null;
    if (path.toLowerCase().startsWith("/api/") && !path.startsWith("/api/media/")) return null;
    return /\.(jpe?g|png|webp|svg|avif|ico|gif)$/i.test(path) ? text : null;
  }
  if (!/^https:\/\//i.test(text)) return null;
  try {
    const url = new URL(text);
    return url.hostname && !url.username && !url.password ? text : null;
  } catch {
    return null;
  }
}

export function safeBrandAssets<T extends { logoUrl: string | null; logoDarkUrl: string | null; faviconUrl: string | null }>(brand: T): T {
  return { ...brand, logoUrl: safeAssetUrl(brand.logoUrl), logoDarkUrl: safeAssetUrl(brand.logoDarkUrl), faviconUrl: safeAssetUrl(brand.faviconUrl) };
}
