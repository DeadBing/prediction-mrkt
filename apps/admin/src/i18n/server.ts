import "server-only";

import { cookies } from "next/headers";
import {
  readAdminLocaleCookie,
  translateAdmin,
  type AdminLocale,
  type TranslationValues,
} from "./core";

export async function getAdminLocale(): Promise<AdminLocale> {
  const cookieStore = await cookies();
  return readAdminLocaleCookie((name) => cookieStore.get(name)?.value);
}

export async function getAdminI18n() {
  const locale = await getAdminLocale();
  return {
    locale,
    t: (message: string, values?: TranslationValues) => translateAdmin(locale, message, values),
  };
}
