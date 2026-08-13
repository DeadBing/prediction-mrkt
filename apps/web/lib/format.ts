import { localeTag, pick, type Locale } from "./locale";

function vusdFormatter(locale: Locale) {
  return new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 0, maximumFractionDigits: 2 });
}

function compactFormatter(locale: Locale) {
  return new Intl.NumberFormat(localeTag(locale), { notation: "compact", maximumFractionDigits: 1 });
}

export function formatPoints(value: number, locale: Locale): string {
  return `${vusdFormatter(locale).format(value)} VUSD`;
}

// Russian needs three forms for a counted noun, so "43 контрактов" has to become "43 контракта".
export function formatContractCount(quantity: number, locale: Locale): string {
  if (locale === "en") return `${quantity} ${quantity === 1 ? "contract" : "contracts"}`;
  const form = new Intl.PluralRules("ru-RU").select(quantity);
  const noun = form === "one" ? "контракт" : form === "few" ? "контракта" : "контрактов";
  return `${quantity} ${noun}`;
}

export function formatCompactPoints(value: number, locale: Locale): string {
  return `${compactFormatter(locale).format(value)} VUSD`;
}

export function formatSignedPoints(value: number, locale: Locale): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${vusdFormatter(locale).format(value)} VUSD`;
}

export function formatContractPrice(value: number, locale: Locale): string {
  return `${new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)} VUSD`;
}

export function formatProbability(value: number): string {
  return `${Math.round(value)}%`;
}

export function formatSignedPercent(value: number, locale: Locale): string {
  const sign = value > 0 ? "+" : "";
  const formatted = new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(value);
  return `${sign}${formatted} ${pick(locale, "п.п.", "pp")}`;
}
