"use client";

import { createContext, useContext, useMemo, type ReactNode } from "react";
import { translateAdmin, type AdminLocale, type TranslationValues } from "./core";

interface AdminI18nValue {
  locale: AdminLocale;
  t: (message: string, values?: TranslationValues) => string;
}

const AdminI18nContext = createContext<AdminI18nValue | null>(null);

export function AdminI18nProvider({ locale, children }: { locale: AdminLocale; children: ReactNode }) {
  const value = useMemo<AdminI18nValue>(() => ({
    locale,
    t: (message, values) => translateAdmin(locale, message, values),
  }), [locale]);

  return <AdminI18nContext.Provider value={value}>{children}</AdminI18nContext.Provider>;
}

export function useAdminI18n(): AdminI18nValue {
  const value = useContext(AdminI18nContext);
  if (!value) throw new Error("AdminI18nProvider is missing");
  return value;
}
