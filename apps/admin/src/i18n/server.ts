import "server-only";

import { cookies } from "next/headers";
import {
  ADMIN_LOCALE_COOKIE,
  DEFAULT_ADMIN_LOCALE,
  isAdminLocale,
  translateAdmin,
  type AdminLocale,
  type TranslationValues,
} from "./core";

export async function getAdminLocale(): Promise<AdminLocale> {
  const cookieStore = await cookies();
  const value = cookieStore.get(ADMIN_LOCALE_COOKIE)?.value;
  return isAdminLocale(value) ? value : DEFAULT_ADMIN_LOCALE;
}

export async function getAdminI18n() {
  const locale = await getAdminLocale();
  return {
    locale,
    t: (message: string, values?: TranslationValues) => translateAdmin(locale, message, values),
  };
}
