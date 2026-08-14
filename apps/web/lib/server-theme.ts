import "server-only";

import { cookies } from "next/headers";
import { readStoredTheme, type Theme } from "./theme";

export async function getServerTheme(): Promise<Theme> {
  const store = await cookies();
  return readStoredTheme((name) => store.get(name)?.value);
}
