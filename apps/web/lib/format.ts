import { localeTag, type Locale } from "./locale";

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
  return new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(value);
}

export function formatContractPrice(value: number, locale: Locale): string {
  return `${formatContractPriceNumber(value, locale)} VUSD`;
}

export function formatProbability(value: number): string {
  return `${Math.round(value)}%`;
}

export function marketsLabel(count: number, locale: "ru" | "en"): string {
  if (locale === "en") return `${count} ${count === 1 ? "market" : "markets"}`;
  const tens = count % 100;
  const ones = count % 10;
  const word = tens >= 11 && tens <= 14 ? "рынков" : ones === 1 ? "рынок" : ones >= 2 && ones <= 4 ? "рынка" : "рынков";
  return `${count} ${word}`;
}
