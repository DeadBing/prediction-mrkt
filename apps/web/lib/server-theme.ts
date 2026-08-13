import "server-only";

import { cookies } from "next/headers";
import { parseTheme, themeCookieName, type Theme } from "./theme";

export async function getServerTheme(): Promise<Theme> {
  return parseTheme((await cookies()).get(themeCookieName)?.value);
}
