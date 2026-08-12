import "server-only";

import { cookies } from "next/headers";
import { localeCookieName, parseLocale, type Locale } from "./locale";

export async function getServerLocale(): Promise<Locale> {
  return parseLocale((await cookies()).get(localeCookieName)?.value);
}
