export const supportedLocales = ["ru", "en"] as const;

export type Locale = (typeof supportedLocales)[number];

export const defaultLocale: Locale = "ru";
export const localeCookieName = "premarex_locale";

export function parseLocale(value: string | null | undefined): Locale {
  return value === "en" ? "en" : defaultLocale;
}

export function localeTag(locale: Locale): "ru-RU" | "en-US" {
  return locale === "en" ? "en-US" : "ru-RU";
}

export function pick(locale: Locale, ru: string, en: string): string {
  return locale === "en" ? en : ru;
}

export function interpolate(template: string, values: Record<string, string | number>): string {
  return template.replace(/\{(\w+)\}/g, (match, key: string) => String(values[key] ?? match));
}
