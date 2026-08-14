import "server-only";

import { cookies } from "next/headers";
import { readStoredLocale, type Locale } from "./locale";

export async function getServerLocale(): Promise<Locale> {
  const store = await cookies();
  return readStoredLocale((name) => store.get(name)?.value);
}
