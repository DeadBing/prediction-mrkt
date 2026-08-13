import { cookies } from "next/headers";

export const sessionCookieName = "prediction_market_session";

const internalApiBaseUrl = process.env.INTERNAL_API_BASE_URL?.trim().replace(/\/+$/, "");

// A present cookie is not proof of an active session: an expired one would bounce the visitor
// between /login and /portfolio forever. The session is therefore confirmed against the API,
// and any failure resolves to "signed out" so an auth page is never unreachable.
export async function hasActiveSession(): Promise<boolean> {
  if (!internalApiBaseUrl) return false;
  const store = await cookies();
  if (!store.get(sessionCookieName)) return false;
  try {
    const response = await fetch(`${internalApiBaseUrl}/auth/me`, {
      headers: { Accept: "application/json", Cookie: store.toString() },
      cache: "no-store",
      signal: AbortSignal.timeout(5_000),
    });
    return response.ok;
  } catch {
    return false;
  }
}
