export const supportedLocales = ["ru", "en"] as const;

export type Locale = (typeof supportedLocales)[number];

export const defaultLocale: Locale = "ru";
export const localeCookieName = "premarex_locale";
export const legacyLocaleCookieName = "qanta_locale";

export function parseLocale(value: string | null | undefined): Locale {
  return value === "en" ? "en" : defaultLocale;
}

export function readPrefixedCookie(source: string, name: string): string | undefined {
  const prefix = `${name}=`;
  const part = source.split("; ").find((item) => item.startsWith(prefix));
  return part?.slice(prefix.length);
}

export function readStoredLocale(getCookie: (name: string) => string | undefined | null): Locale {
  return parseLocale(getCookie(localeCookieName) ?? getCookie(legacyLocaleCookieName));
}

export function writeLocaleCookie(locale: Locale) {
  document.cookie = `${localeCookieName}=${locale}; Path=/; Max-Age=31536000; SameSite=Lax`;
  document.cookie = `${legacyLocaleCookieName}=; Path=/; Max-Age=0; SameSite=Lax`;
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
