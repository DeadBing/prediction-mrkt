/**
 * Social preview URLs must use the public origin, not the Docker build default.
 * NEXT_PUBLIC_SITE_URL is baked at image build, so a live request still wins when
 * the configured value is missing or still points at localhost.
 */
export function resolveSiteUrl(input: {
  configured?: string | null;
  forwardedHost?: string | null;
  forwardedProto?: string | null;
  host?: string | null;
}): URL {
  const configured = trimOrigin(input.configured);
  const host = publicHost(input.forwardedHost ?? input.host);
  const proto = (input.forwardedProto ?? "").split(",")[0]?.trim() || undefined;

  if (configured && !isLocalhostOrigin(configured)) return new URL(configured);
  if (host && !isLocalhostHost(host)) return new URL(`${proto || "https"}://${host}`);
  if (configured) return new URL(configured);
  if (host) return new URL(`${proto || "http"}://${host}`);
  return new URL("http://localhost:8080");
}

function trimOrigin(value?: string | null): string | null {
  const trimmed = value?.trim();
  if (!trimmed) return null;
  return trimmed.replace(/\/+$/, "");
}

function publicHost(value?: string | null): string | null {
  const host = value?.split(",")[0]?.trim();
  if (!host) return null;
  return host.replace(/:(8443|443|80)$/, "");
}

function isLocalhostOrigin(origin: string): boolean {
  try {
    return isLocalhostHost(new URL(origin).hostname);
  } catch {
    return false;
  }
}

function isLocalhostHost(host: string): boolean {
  const hostname = host.replace(/:\d+$/, "").toLocaleLowerCase("en");
  return hostname === "localhost" || hostname === "127.0.0.1" || hostname === "::1";
}
