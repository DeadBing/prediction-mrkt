export type PriceDirectionLocale = "ru" | "en";

export type PriceDirectionCopySource = {
  template?: string | null;
  title: string;
  sourceSymbol?: string | null;
  slug?: string | null;
  strikePrice?: number | null;
  opensAt?: string | null;
  expectedResolutionAt?: string | null;
};

const LEGACY_TITLE_PATTERN =
  /Будет ли цена закрытия|будет ли цена закрытия часа|closing price be higher than (?:its|the) opening price/i;
const STRIKE_TITLE_PATTERN =
  /Будет ли цена .+ выше .+ USDT через |Will the .+ price be above .+ USDT in /i;

export function displaySourceSymbol(sourceSymbol?: string | null, slug?: string | null): string | null {
  if (sourceSymbol) return sourceSymbol.replace("-", "/");
  const match = /^(btc|eth)-usdt/i.exec(slug ?? "");
  return match ? `${match[1].toUpperCase()}/USDT` : null;
}

export function formatStrikePrice(price: number, locale: PriceDirectionLocale): string {
  return new Intl.NumberFormat(locale === "en" ? "en-US" : "ru-RU", {
    maximumFractionDigits: 8,
  }).format(price);
}

export function formatDurationPhrase(durationMs: number, locale: PriceDirectionLocale): string {
  if (durationMs <= 0) return locale === "en" ? "the period" : "период";
  if (durationMs % 3_600_000 === 0) {
    const hours = durationMs / 3_600_000;
    return locale === "en"
      ? `${hours} ${hours === 1 ? "hour" : "hours"}`
      : `${hours} ${ruPlural(hours, "час", "часа", "часов")}`;
  }
  if (durationMs % 60_000 === 0) {
    const minutes = durationMs / 60_000;
    return locale === "en"
      ? `${minutes} ${minutes === 1 ? "minute" : "minutes"}`
      : `${minutes} ${ruPlural(minutes, "минуту", "минуты", "минут")}`;
  }
  const seconds = Math.round(durationMs / 1_000);
  return locale === "en"
    ? `${seconds} ${seconds === 1 ? "second" : "seconds"}`
    : `${seconds} ${ruPlural(seconds, "секунду", "секунды", "секунд")}`;
}

export function priceDirectionTitle(symbol: string, strikePrice: number, durationMs: number, locale: PriceDirectionLocale): string {
  const price = formatStrikePrice(strikePrice, locale);
  const duration = formatDurationPhrase(durationMs, locale);
  return locale === "en"
    ? `Will the ${symbol} price be above ${price} USDT in ${duration}?`
    : `Будет ли цена ${symbol} выше ${price} USDT через ${duration}?`;
}

export function localizedPriceDirectionTitle(market: PriceDirectionCopySource, locale: PriceDirectionLocale): string {
  if (market.template && market.template !== "PriceDirection") return market.title;
  const symbol = displaySourceSymbol(market.sourceSymbol, market.slug);
  if (typeof market.strikePrice === "number" && market.strikePrice > 0 && symbol) {
    const durationMs = observationDurationMs(market.opensAt, market.expectedResolutionAt) ?? 3_600_000;
    return priceDirectionTitle(symbol, market.strikePrice, durationMs, locale);
  }
  if (symbol && LEGACY_TITLE_PATTERN.test(market.title)) {
    return locale === "en"
      ? `Will the ${symbol} closing price be higher than its opening price over the observation hour?`
      : `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`;
  }
  if (locale === "en" && STRIKE_TITLE_PATTERN.test(market.title)) {
    const parsed = parseStoredStrikeTitle(market.title);
    if (parsed) return priceDirectionTitle(parsed.symbol, parsed.strikePrice, parsed.durationMs, locale);
  }
  return market.title;
}

export function priceDirectionRules(symbol: string, strikePrice: number | null | undefined, locale: PriceDirectionLocale): string[] {
  const price = typeof strikePrice === "number" && strikePrice > 0 ? formatStrikePrice(strikePrice, locale) : null;
  if (locale === "en") {
    return [
      `The outcome source is the final Binance Spot price for ${symbol} at the end of the published interval.`,
      price
        ? `The strike price ${price} USDT is the opening price of the in-progress hourly candle. It is captured at period start and never changes. UP wins when the final price is strictly above that strike; NOT_UP wins when the final price is lower or equal.`
        : "UP wins when the final price is strictly above the frozen strike; NOT_UP wins when the final price is lower or equal.",
      "Betting closes after 70% of the period. The result is published only after two matching Binance confirmations. Unavailable or conflicting data remains pending for retry and is not automatically voided.",
    ];
  }
  return [
    `Источник результата — окончательная цена Binance Spot ${symbol} в конце указанного периода.`,
    price
      ? `Зафиксированная в начале периода цена открытия ${price} USDT не изменяется. UP выигрывает, если итоговая цена строго выше неё; NOT_UP выигрывает, если итоговая цена ниже или равна ей.`
      : "UP выигрывает, если итоговая цена строго выше зафиксированного страйка; NOT_UP выигрывает, если итоговая цена ниже или равна ему.",
    "Приём ставок закрывается после 70% периода. Результат публикуется только после двух совпавших подтверждений Binance; недоступные или расходящиеся данные остаются на повторной проверке без автоматического void.",
  ];
}

function observationDurationMs(opensAt?: string | null, expectedResolutionAt?: string | null): number | null {
  if (!opensAt || !expectedResolutionAt) return null;
  const start = Date.parse(opensAt);
  const end = Date.parse(expectedResolutionAt);
  if (!Number.isFinite(start) || !Number.isFinite(end) || end <= start) return null;
  return end - start;
}

function parseStoredStrikeTitle(title: string): { symbol: string; strikePrice: number; durationMs: number } | null {
  const match = /Будет ли цена ([A-Z]{3,}\/USDT) выше ([0-9\s\u00a0\u202f]+(?:[.,][0-9]+)?) USDT через (.+)\?/i.exec(title);
  if (!match) return null;
  const strikePrice = Number(match[2].replaceAll(/\s|\u00a0|\u202f/g, "").replace(",", "."));
  if (!Number.isFinite(strikePrice) || strikePrice <= 0) return null;
  const durationMs = parseRussianDuration(match[3]);
  if (!durationMs) return null;
  return { symbol: match[1].toUpperCase(), strikePrice, durationMs };
}

function parseRussianDuration(value: string): number | null {
  const hours = /([0-9]+)\s*час/.exec(value);
  if (hours) return Number(hours[1]) * 3_600_000;
  const minutes = /([0-9]+)\s*минут/.exec(value);
  if (minutes) return Number(minutes[1]) * 60_000;
  return null;
}

function ruPlural(value: number, one: string, few: string, many: string): string {
  const n100 = Math.abs(value) % 100;
  const n10 = Math.abs(value) % 10;
  if (n100 >= 11 && n100 <= 14) return many;
  if (n10 === 1) return one;
  if (n10 === 2 || n10 === 3 || n10 === 4) return few;
  return many;
}
