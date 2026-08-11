"use client";

import { createContext, useContext, useMemo, type ReactNode } from "react";
import { localeTag, pick, type Locale } from "@/lib/locale";

interface I18nContextValue {
  locale: Locale;
  localeTag: "ru-RU" | "en-US";
  t: (ru: string, en: string) => string;
}

const I18nContext = createContext<I18nContextValue | null>(null);

export function I18nProvider({ locale, children }: { locale: Locale; children: ReactNode }) {
  const value = useMemo<I18nContextValue>(() => ({
    locale,
    localeTag: localeTag(locale),
    t: (ru, en) => pick(locale, ru, en),
  }), [locale]);

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nContextValue {
  const value = useContext(I18nContext);
  if (!value) throw new Error("useI18n must be used inside I18nProvider.");
  return value;
}
