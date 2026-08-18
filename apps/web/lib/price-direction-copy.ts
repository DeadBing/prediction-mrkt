export type PriceDirectionLocale = "ru" | "en";

export type PriceDirectionCopySource = {
  template?: string | null;
  title: string;
  sourceProvider?: string | null;
  sourceSymbol?: string | null;
  sourceInterval?: string | null;
  slug?: string | null;
  strikePrice?: number | null;
  opensAt?: string | null;
  expectedResolutionAt?: string | null;
  closesAt?: string | null;
};

export type PriceDirectionPeriod = "hour" | "day" | "month" | "year";

const LEGACY_TITLE_PATTERN =
  /Будет ли цена закрытия|будет ли цена закрытия часа|closing price be higher than (?:its|the) opening price/i;
const STRIKE_TITLE_PATTERN =
  /Будет ли цена .+ выше .+ [A-Z]{3,5} через |Will the .+ price be above .+ [A-Z]{3,5} in /i;
const TWELVE_DATA_INSTRUMENTS: Record<string, string> = {
  "EUR-USD": "EUR/USD",
  "GBP-USD": "GBP/USD",
  "USD-JPY": "USD/JPY",
  "AUD-USD": "AUD/USD",
  "XAU-USD": "Gold",
  "XAG-USD": "Silver",
  "WTI-USD": "WTI Crude Oil",
  "XBR-USD": "Brent Crude Oil",
};

const INSTRUMENT_LOCALES: Record<string, { ru: string; en: string }> = {
  Gold: { ru: "золото", en: "Gold" },
  золото: { ru: "золото", en: "Gold" },
  Silver: { ru: "серебро", en: "Silver" },
  серебро: { ru: "серебро", en: "Silver" },
  "WTI Crude Oil": { ru: "нефть WTI", en: "WTI Crude Oil" },
  "нефть WTI": { ru: "нефть WTI", en: "WTI Crude Oil" },
  "Brent Crude Oil": { ru: "нефть Brent", en: "Brent Crude Oil" },
  "нефть Brent": { ru: "нефть Brent", en: "Brent Crude Oil" },
};

export function localizedInstrumentName(name: string, locale: PriceDirectionLocale): string {
  const mapped = INSTRUMENT_LOCALES[name.trim()];
  return mapped ? mapped[locale] : name;
}

export function normalizeSourceSymbol(value?: string | null): string | null {
  if (!value) return null;
  const normalized = value.trim().toUpperCase().replace("/", "-");
  if (/^[A-Z0-9]{2,12}-[A-Z0-9]{2,12}$/.test(normalized)) return normalized;
  const compact = normalized.replaceAll("-", "");
  const quote = ["USDT", "USDC", "USD", "JPY", "BTC", "ETH"].find((candidate) =>
    compact.length > candidate.length + 1 && compact.endsWith(candidate));
  return quote ? `${compact.slice(0, -quote.length)}-${quote}` : null;
}

export function displaySourceSymbol(sourceSymbol?: string | null, slug?: string | null): string | null {
  const normalized = normalizeSourceSymbol(sourceSymbol) ?? normalizeSourceSymbol(/^[a-z0-9]+-[a-z0-9]+/i.exec(slug ?? "")?.[0]);
  return normalized?.replace("-", "/") ?? null;
}

export function displayInstrumentName(sourceSymbol?: string | null, slug?: string | null, locale: PriceDirectionLocale = "en"): string | null {
  const normalized = normalizeSourceSymbol(sourceSymbol) ?? normalizeSourceSymbol(/^[a-z0-9]+-[a-z0-9]+/i.exec(slug ?? "")?.[0]);
  if (!normalized) return null;
  const english = TWELVE_DATA_INSTRUMENTS[normalized] ?? normalized.replace("-", "/");
  return localizedInstrumentName(english, locale);
}

export function sourceProviderLabel(provider?: string | null): string | null {
  const normalized = provider?.trim().toLocaleLowerCase("en").replaceAll(/[\s_-]/g, "");
  if (!normalized) return null;
  if (normalized === "binance" || normalized === "binancespot") return "Binance Spot";
  if (normalized === "twelvedata") return "Twelve Data";
  return provider!.trim();
}

export function isTwelveDataProvider(provider?: string | null): boolean {
  return sourceProviderLabel(provider) === "Twelve Data";
}

export function sourceQuoteCurrency(sourceSymbol?: string | null): string | null {
  return normalizeSourceSymbol(sourceSymbol)?.split("-")[1] ?? null;
}

/** Short register label on a discovery card: the event title already names the instrument and window. */
export function priceDirectionRowLabel(
  market: Pick<PriceDirectionCopySource, "strikePrice">,
  locale: PriceDirectionLocale,
): string {
  if (typeof market.strikePrice === "number" && market.strikePrice > 0) {
    const price = formatStrikePrice(market.strikePrice, locale);
    return locale === "en" ? `Above ${price}` : `Выше ${price}`;
  }
  return locale === "en" ? "Rise" : "Вырастет";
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

export function priceDirectionPeriod(market: Pick<PriceDirectionCopySource, "opensAt" | "expectedResolutionAt" | "closesAt" | "sourceInterval">): PriceDirectionPeriod | null {
  const start = parseDate(market.opensAt);
  const end = parseDate(market.expectedResolutionAt ?? market.closesAt);
  if (start && end && end.getTime() > start.getTime()) {
    if (shiftUtc(start, "hour").getTime() === end.getTime()) return "hour";
    if (shiftUtc(start, "day").getTime() === end.getTime()) return "day";
    if (shiftUtc(start, "month").getTime() === end.getTime()) return "month";
    if (shiftUtc(start, "year").getTime() === end.getTime()) return "year";
  }
  switch (market.sourceInterval?.trim().toLocaleLowerCase("en")) {
    case "1h": return "hour";
    case "1d": return "day";
    case "1mo": return "month";
    case "1y": return "year";
    default: return null;
  }
}

export function priceDirectionPeriodLabel(market: Pick<PriceDirectionCopySource, "opensAt" | "expectedResolutionAt" | "closesAt" | "sourceInterval">, locale: PriceDirectionLocale): string | null {
  const period = priceDirectionPeriod(market);
  if (!period) return null;
  const labels: Record<PriceDirectionPeriod, [string, string]> = {
    hour: ["1 час", "1 hour"],
    day: ["1 день", "1 day"],
    month: ["1 месяц", "1 month"],
    year: ["1 год", "1 year"],
  };
  return labels[period][locale === "en" ? 1 : 0];
}

export function priceDirectionTitle(symbol: string, strikePrice: number, quoteCurrency: string, period: PriceDirectionPeriod, locale: PriceDirectionLocale): string {
  const price = formatStrikePrice(strikePrice, locale);
  const duration = priceDirectionPeriodLabel({ sourceInterval: periodToken(period) }, locale)!;
  return locale === "en"
    ? `Will the ${symbol} price be above ${price} ${quoteCurrency} in ${duration}?`
    : `Будет ли цена ${symbol} выше ${price} ${quoteCurrency} через ${duration}?`;
}

export function localizedPriceDirectionTitle(market: PriceDirectionCopySource, locale: PriceDirectionLocale): string {
  if (market.template && market.template !== "PriceDirection") return market.title;
  const symbol = displaySourceSymbol(market.sourceSymbol, market.slug);
  const period = priceDirectionPeriod(market);

  if (isTwelveDataProvider(market.sourceProvider) && period) {
    const instrument = displayInstrumentName(market.sourceSymbol, market.slug, locale);
    if (instrument) return twelveDataTitle(instrument, period, observationYear(market), locale) ?? market.title;
  }

  if (typeof market.strikePrice === "number" && market.strikePrice > 0 && symbol && period) {
    const quoteCurrency = sourceQuoteCurrency(market.sourceSymbol) ?? symbol.split("/").at(-1);
    if (quoteCurrency) return priceDirectionTitle(symbol, market.strikePrice, quoteCurrency, period, locale);
  }
  if (symbol && LEGACY_TITLE_PATTERN.test(market.title)) {
    return locale === "en"
      ? `Will the ${symbol} closing price be higher than its opening price over the observation hour?`
      : `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`;
  }
  const storedTwelveDataTitle = localizeStoredTwelveDataTitle(market.title, locale);
  if (storedTwelveDataTitle) return storedTwelveDataTitle;
  if (STRIKE_TITLE_PATTERN.test(market.title)) {
    const parsed = parseStoredStrikeTitle(market.title);
    if (parsed) return priceDirectionTitle(parsed.symbol, parsed.strikePrice, parsed.quoteCurrency, parsed.period, locale);
  }
  return market.title;
}

export function priceDirectionRules(market: PriceDirectionCopySource, locale: PriceDirectionLocale): string[] {
  const symbol = displaySourceSymbol(market.sourceSymbol, market.slug)
    ?? (locale === "en" ? "the selected instrument" : "выбранного инструмента");
  const provider = sourceProviderLabel(market.sourceProvider)
    ?? (locale === "en" ? "the published provider" : "зафиксированный источник");
  const price = typeof market.strikePrice === "number" && market.strikePrice > 0
    ? formatStrikePrice(market.strikePrice, locale)
    : null;
  const currency = sourceQuoteCurrency(market.sourceSymbol);
  const period = priceDirectionPeriodLabel(market, locale);
  const priceWithCurrency = price ? [price, currency].filter(Boolean).join(" ") : null;
  const periodSuffix = period
    ? locale === "en" ? ` during the ${period} period` : ` за период «${period}»`
    : "";
  const isBinance = provider === "Binance Spot";

  if (locale === "en") {
    return [
      `The outcome source is the final ${provider} price for ${symbol} at the end of the published interval.`,
      priceWithCurrency
        ? `The opening price ${priceWithCurrency} is captured at period start and never changes. Yes wins when the final price is strictly above it; No wins when the final price is lower or equal.`
        : "Yes wins when the final price is strictly above the frozen opening price; No wins when the final price is lower or equal.",
      isBinance
        ? `Betting closes after 70% of the period. The result is published only after two matching Binance confirmations${periodSuffix}. Unavailable or conflicting data remains pending for retry and is not automatically voided.`
        : `Betting closes after 70% of the period. The result uses the last close in the verified set of available 15-minute ${provider} session candles${periodSuffix}; no missing interval is filled, and unavailable or conflicting data remains pending for retry.`,
    ];
  }
  return [
    `Источник результата — окончательная цена ${provider} ${symbol} в конце опубликованного интервала.`,
    priceWithCurrency
      ? `Цена открытия ${priceWithCurrency} фиксируется в начале периода и больше не изменяется. «Да» выигрывает, если итоговая цена строго выше неё; «Нет» выигрывает, если итоговая цена ниже или равна ей.`
      : "«Да» выигрывает, если итоговая цена строго выше зафиксированной цены открытия; «Нет» выигрывает, если итоговая цена ниже или равна ей.",
    isBinance
      ? `Приём ставок закрывается после 70% периода. Результат публикуется только после двух совпавших подтверждений Binance${periodSuffix}; недоступные или расходящиеся данные остаются на повторной проверке без автоматического void.`
      : `Приём ставок закрывается после 70% периода. Результат определяется по последней цене закрытия в проверенном наборе доступных 15-минутных сессионных свечей ${provider}${periodSuffix}; пропуски не заполняются, а недоступные или расходящиеся данные остаются на повторной проверке.`,
  ];
}

export function priceDirectionDescription(market: PriceDirectionCopySource, locale: PriceDirectionLocale): string {
  const instrument = displayInstrumentName(market.sourceSymbol, market.slug, locale)
    ?? displaySourceSymbol(market.sourceSymbol, market.slug)
    ?? (locale === "en" ? "the instrument" : "инструмента");
  const provider = sourceProviderLabel(market.sourceProvider)
    ?? (locale === "en" ? "the published provider" : "зафиксированного источника");
  const period = priceDirectionPeriodLabel(market, locale);
  return locale === "en"
    ? `Automatic ${period ? `${period} ` : ""}${instrument} market: the opening price is frozen at period start and the outcome is determined from the final ${provider} price.`
    : `Автоматический рынок ${instrument}${period ? ` на период «${period}»` : ""}: цена открытия фиксируется в начале периода, а исход определяется по итоговой цене ${provider}.`;
}

function twelveDataTitle(instrument: string, period: PriceDirectionPeriod, year: number | null, locale: PriceDirectionLocale): string | null {
  if (period === "year") {
    if (!year) return null;
    return locale === "en"
      ? `Will ${instrument} rise by the end of ${year}?`
      : `Вырастет ли ${instrument} к концу ${year} года?`;
  }
  const phrase = {
    hour: ["часа", "hour"],
    day: ["дня", "day"],
    month: ["месяца", "month"],
  }[period];
  return locale === "en"
    ? `Will ${instrument} rise over the next ${phrase[1]}?`
    : `Вырастет ли ${instrument} в течение следующего ${phrase[0]}?`;
}

function localizeStoredTwelveDataTitle(title: string, locale: PriceDirectionLocale): string | null {
  const ruPeriod = /^Вырастет ли (.+) в течение следующего (часа|дня|месяца)\?$/i.exec(title);
  if (ruPeriod) {
    const periods: Record<string, PriceDirectionPeriod> = { часа: "hour", дня: "day", месяца: "month" };
    return twelveDataTitle(localizedInstrumentName(ruPeriod[1], locale), periods[ruPeriod[2].toLocaleLowerCase("ru")], null, locale);
  }
  const ruYear = /^Вырастет ли (.+) к концу (\d{4}) года\?$/i.exec(title);
  if (ruYear) return twelveDataTitle(localizedInstrumentName(ruYear[1], locale), "year", Number(ruYear[2]), locale);
  const enPeriod = /^Will (.+) rise over the next (hour|day|month)\?$/i.exec(title);
  if (enPeriod) return twelveDataTitle(localizedInstrumentName(enPeriod[1], locale), enPeriod[2].toLocaleLowerCase("en") as PriceDirectionPeriod, null, locale);
  const enYear = /^Will (.+) rise by the end of (\d{4})\?$/i.exec(title);
  return enYear ? twelveDataTitle(localizedInstrumentName(enYear[1], locale), "year", Number(enYear[2]), locale) : null;
}

function parseStoredStrikeTitle(title: string): { symbol: string; strikePrice: number; quoteCurrency: string; period: PriceDirectionPeriod } | null {
  const match = /Будет ли цена ([A-Z0-9]{2,12}\/[A-Z0-9]{2,12}) выше ([0-9\s\u00a0\u202f]+(?:[.,][0-9]+)?) ([A-Z0-9]{2,12}) через (.+)\?/i.exec(title);
  if (!match) return null;
  const strikePrice = Number(match[2].replaceAll(/\s|\u00a0|\u202f/g, "").replace(",", "."));
  const period = parseRussianPeriod(match[4]);
  if (!Number.isFinite(strikePrice) || strikePrice <= 0 || !period) return null;
  return { symbol: match[1].toUpperCase(), strikePrice, quoteCurrency: match[3].toUpperCase(), period };
}

function parseRussianPeriod(value: string): PriceDirectionPeriod | null {
  if (/^1\s*час/.test(value)) return "hour";
  if (/^1\s*день/.test(value)) return "day";
  if (/^1\s*месяц/.test(value)) return "month";
  if (/^1\s*год/.test(value)) return "year";
  return null;
}

function observationYear(market: Pick<PriceDirectionCopySource, "opensAt">): number | null {
  return parseDate(market.opensAt)?.getUTCFullYear() ?? null;
}

function parseDate(value?: string | null): Date | null {
  if (!value) return null;
  const parsed = new Date(value);
  return Number.isFinite(parsed.getTime()) ? parsed : null;
}

function shiftUtc(value: Date, period: PriceDirectionPeriod): Date {
  const shifted = new Date(value.getTime());
  if (period === "hour") shifted.setUTCHours(shifted.getUTCHours() + 1);
  if (period === "day") shifted.setUTCDate(shifted.getUTCDate() + 1);
  if (period === "month") shifted.setUTCMonth(shifted.getUTCMonth() + 1);
  if (period === "year") shifted.setUTCFullYear(shifted.getUTCFullYear() + 1);
  return shifted;
}

function periodToken(period: PriceDirectionPeriod): string {
  return { hour: "1h", day: "1d", month: "1mo", year: "1y" }[period];
}

function ruPlural(value: number, one: string, few: string, many: string): string {
  const n100 = Math.abs(value) % 100;
  const n10 = Math.abs(value) % 10;
  if (n100 >= 11 && n100 <= 14) return many;
  if (n10 === 1) return one;
  if (n10 === 2 || n10 === 3 || n10 === 4) return few;
  return many;
}
