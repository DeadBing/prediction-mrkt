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

export function formatAtomAmount(atoms: number, locale: Locale): string {
  return `${new Intl.NumberFormat(localeTag(locale), { maximumFractionDigits: 4 }).format(atoms / 10_000)} VUSD`;
}

export function formatCompactPoints(value: number, locale: Locale): string {
  return `${compactFormatter(locale).format(value)} VUSD`;
}

export function formatSignedPoints(value: number, locale: Locale): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${vusdFormatter(locale).format(value)} VUSD`;
}

export function formatContractPriceNumber(value: number, locale: Locale): string {
  return new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value);
}

export function formatContractPrice(value: number, locale: Locale): string {
  return `${formatContractPriceNumber(value, locale)} VUSD`;
}

export function formatProbability(value: number): string {
  return `${Math.round(value)}%`;
}

export function formatSignedPercent(value: number, locale: Locale): string {
  const sign = value > 0 ? "+" : "";
  const formatted = new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(value);
  return `${sign}${formatted} ${pick(locale, "п.п.", "pp")}`;
}
