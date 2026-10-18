import "server-only";

import { headers } from "next/headers";
import { brandBasePath, platformWhiteLabelToken, whiteLabelHeader, withBrandPath } from "./white-label-path";

/** The white label of the current page request, as named by `proxy.ts`; `platform` when it is absent. */
export async function serverWhiteLabelToken(): Promise<string> {
  try {
    return (await headers()).get(whiteLabelHeader)?.trim() || platformWhiteLabelToken;
  } catch {
    // Outside a request (build-time rendering) there is no white label but the platform.
    return platformWhiteLabelToken;
  }
}

/** Maps a platform path onto the current white label for a server redirect. */
export async function serverSitePath(path: string): Promise<string> {
  const token = await serverWhiteLabelToken();
  return withBrandPath(brandBasePath(token === platformWhiteLabelToken ? null : token), path);
}
