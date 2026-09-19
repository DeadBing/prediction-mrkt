import type { AdminLocale } from "@/i18n/core";

type MarketLabelSource = {
  title: string;
  template?: string | null;
  rules?: string | null;
  sourceProvider?: string | null;
  sourceSymbol?: string | null;
  sourceInterval?: string | null;
  strikePrice?: number | null;
  opensAt?: string | null;
  expectedResolutionAt?: string | null;
  closesAt?: string | null;
  closeAt?: string | null;
};

type EventLabelSource = {
  title: string;
  markets?: readonly MarketLabelSource[];
};

type Period = "hour" | "day" | "month" | "year";

const instrumentNames: Record<string, string> = {
  "EUR-USD": "EUR/USD",
  "GBP-USD": "GBP/USD",
  "USD-JPY": "USD/JPY",
  "AUD-USD": "AUD/USD",
  "XAU-USD": "Gold",
  "XAG-USD": "Silver",
  "WTI-USD": "WTI Crude Oil",
  "XBR-USD": "Brent Crude Oil",
};

const instrumentLocales: Record<string, { ru: string; en: string }> = {
  Gold: { ru: "золото", en: "Gold" },
  золото: { ru: "золото", en: "Gold" },
  Silver: { ru: "серебро", en: "Silver" },
  серебро: { ru: "серебро", en: "Silver" },
  "WTI Crude Oil": { ru: "нефть WTI", en: "WTI Crude Oil" },
  "нефть WTI": { ru: "нефть WTI", en: "WTI Crude Oil" },
  "Brent Crude Oil": { ru: "нефть Brent", en: "Brent Crude Oil" },
  "нефть Brent": { ru: "нефть Brent", en: "Brent Crude Oil" },
};

function localizeInstrumentName(name: string, locale: AdminLocale): string {
  const mapped = instrumentLocales[name.trim()];
  return mapped ? mapped[locale] : name;
}

function normalizedSourceSymbol(value: string | null | undefined): string | null {
  if (!value) return null;
  const normalized = value.trim().toUpperCase().replace("/", "-");
  if (/^[A-Z0-9]{2,12}-[A-Z0-9]{2,12}$/.test(normalized)) return normalized;
  const compact = normalized.replaceAll("-", "");
  const quote = ["USDT", "USDC", "USD", "JPY", "BTC", "ETH"].find((candidate) =>
    compact.length > candidate.length + 1 && compact.endsWith(candidate));
  return quote ? `${compact.slice(0, -quote.length)}-${quote}` : null;
}

export function formatSourceSymbol(value: string | null | undefined): string | null {
  return normalizedSourceSymbol(value)?.replace("-", "/") ?? (value?.trim().toUpperCase() || null);
}

function instrumentName(value: string | null | undefined, locale: AdminLocale = "en"): string | null {
  const normalized = normalizedSourceSymbol(value);
  if (!normalized) return null;
  const english = instrumentNames[normalized] ?? normalized.replace("-", "/");
  return localizeInstrumentName(english, locale);
}

export function formatSourceProvider(value: string | null | undefined): string | null {
  const normalized = value?.trim().toLocaleLowerCase("en").replaceAll(/[\s_-]/g, "");
  if (!normalized) return null;
  if (normalized === "binance" || normalized === "binancespot") return "Binance Spot";
  if (normalized === "twelvedata") return "Twelve Data";
  return value!.trim();
}

function marketPeriod(market: MarketLabelSource): Period | null {
  const start = parseDate(market.opensAt);
  const end = parseDate(market.expectedResolutionAt ?? market.closesAt ?? market.closeAt);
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

function periodLabel(period: Period, locale: AdminLocale): string {
  const labels: Record<Period, [string, string]> = {
    hour: ["1 час", "1 hour"],
    day: ["1 день", "1 day"],
    month: ["1 месяц", "1 month"],
    year: ["1 год", "1 year"],
  };
  return labels[period][locale === "en" ? 1 : 0];
}

function twelveDataTitle(instrument: string, period: Period, year: number | null, locale: AdminLocale): string | null {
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

const RU_SHORT_MONTHS = ["\u044f\u043d\u0432", "\u0444\u0435\u0432", "\u043c\u0430\u0440", "\u0430\u043f\u0440", "\u043c\u0430\u0439", "\u0438\u044e\u043d", "\u0438\u044e\u043b", "\u0430\u0432\u0433", "\u0441\u0435\u043d", "\u043e\u043a\u0442", "\u043d\u043e\u044f", "\u0434\u0435\u043a"];
const EN_SHORT_MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** Renders an authored economic-release date in English, or null when the month is not a known Russian short name. */
function englishReleaseDate(day: string, russianMonth: string, year: string): string | null {
  const index = RU_SHORT_MONTHS.indexOf(russianMonth);
  return index < 0 ? null : `${day} ${EN_SHORT_MONTHS[index]} ${year}`;
}

/**
 * The economic-calendar automation authors titles in one fixed Russian shape, so the English rendering is
 * reconstructed from its parts rather than translated word by word.
 */
function englishEconomicReleaseTitle(title: string): string | null {
  const match = /^(.+), (\d{1,2}) ([\u0430-\u044f]{3}) (\d{4}): \u043f\u043e\u043a\u0430\u0437\u0430\u0442\u0435\u043b\u044c (\u0432\u044b\u0440\u0430\u0441\u0442\u0435\u0442|\u0441\u043d\u0438\u0437\u0438\u0442\u0441\u044f|\u043d\u0435 \u0438\u0437\u043c\u0435\u043d\u0438\u0442\u0441\u044f) \u043e\u0442\u043d\u043e\u0441\u0438\u0442\u0435\u043b\u044c\u043d\u043e (.+)\?$/.exec(title.trim());
  if (!match) return null;
  const [, label, day, month, year, movement, previous] = match;
  const date = englishReleaseDate(day, month, year);
  if (!date) return null;
  const phrase = movement === "\u0432\u044b\u0440\u0430\u0441\u0442\u0435\u0442"
    ? "rise above"
    : movement === "\u0441\u043d\u0438\u0437\u0438\u0442\u0441\u044f"
      ? "fall below"
      : "stay equal to";
  return `${label}, ${date}: will the reading ${phrase} ${previous}?`;
}

export function localizedMarketTitle(market: MarketLabelSource, locale: AdminLocale): string {
  if (market.template === "EconomicRelease") {
    return locale === "en" ? englishEconomicReleaseTitle(market.title) ?? market.title : market.title;
  }
  if (isNaturalTemplate(market.template)) {
    return locale === "en" ? englishNaturalQuestion(market) ?? market.title : market.title;
  }
  const symbol = formatSourceSymbol(market.sourceSymbol)
    ?? formatSourceSymbol(/\b[A-Z0-9]{2,12}[/-][A-Z0-9]{2,12}\b/i.exec(market.title)?.[0] ?? null);
  const period = marketPeriod(market);
  if (formatSourceProvider(market.sourceProvider) === "Twelve Data" && period) {
    const instrument = instrumentName(market.sourceSymbol, locale);
    const year = parseDate(market.opensAt)?.getUTCFullYear() ?? null;
    const title = instrument ? twelveDataTitle(instrument, period, year, locale) : null;
    if (title) return title;
  }
  if (typeof market.strikePrice === "number" && market.strikePrice > 0 && symbol && period) {
    const price = formatPrice(market.strikePrice, locale);
    const currency = normalizedSourceSymbol(market.sourceSymbol)?.split("-")[1] ?? symbol.split("/").at(-1);
    return locale === "en"
      ? `Will the ${symbol} price be above ${price} ${currency} in ${periodLabel(period, locale)}?`
      : `Будет ли цена ${symbol} выше ${price} ${currency} через ${periodLabel(period, locale)}?`;
  }
  if (symbol && /(?:Будет|Была) ли цена закрытия|выше цены открытия|closing price be higher/i.test(market.title)) {
    return locale === "en"
      ? `Will the ${symbol} closing price be higher than its opening price over the observation hour?`
      : `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`;
  }
  const storedTwelveDataTitle = localizeStoredTwelveDataTitle(market.title, locale);
  if (storedTwelveDataTitle) return storedTwelveDataTitle;
  if (locale === "en") {
    const strikeMatch = /Будет ли цена ([A-Z0-9]{2,12}\/[A-Z0-9]{2,12}) выше (.+) ([A-Z0-9]{2,12}) через (.+)\?/i.exec(market.title);
    if (strikeMatch) {
      return `Will the ${strikeMatch[1]} price be above ${strikeMatch[2]} ${strikeMatch[3]} in ${translateStoredPeriod(strikeMatch[4])}?`;
    }
  }
  return market.title;
}

export function localizedMarketRules(market: MarketLabelSource, locale: AdminLocale): string {
  if (market.template !== "PriceDirection") return market.rules ?? "";
  const symbol = formatSourceSymbol(market.sourceSymbol) ?? (locale === "en" ? "the selected instrument" : "выбранного инструмента");
  const provider = formatSourceProvider(market.sourceProvider) ?? (locale === "en" ? "the published provider" : "зафиксированный источник");
  const currency = normalizedSourceSymbol(market.sourceSymbol)?.split("-")[1];
  const price = typeof market.strikePrice === "number" && market.strikePrice > 0
    ? [formatPrice(market.strikePrice, locale), currency].filter(Boolean).join(" ")
    : null;
  const period = marketPeriod(market);
  const periodSuffix = period
    ? locale === "en" ? ` during the ${periodLabel(period, locale)} period` : ` за период «${periodLabel(period, locale)}»`
    : "";
  const isBinance = provider === "Binance Spot";
  return locale === "en" ? [
    `The outcome source is the final ${provider} price for ${symbol} at the end of the published interval.`,
    price
      ? `The opening price ${price} is captured at period start and never changes. Yes wins when the final price is strictly above it; No wins when the final price is lower or equal.`
      : "Yes wins when the final price is strictly above the frozen opening price; No wins when the final price is lower or equal.",
    isBinance
      ? `Betting closes after 70% of the period. The result is published only after two matching Binance confirmations${periodSuffix}. Unavailable or conflicting data remains pending for retry and is not automatically voided.`
      : `Betting closes after 70% of the period. The result uses the last close in the verified set of available 15-minute ${provider} session candles${periodSuffix}; no missing interval is filled, and unavailable or conflicting data remains pending for retry.`,
  ].join(" ") : [
    `Источник результата — окончательная цена ${provider} ${symbol} в конце опубликованного интервала.`,
    price
      ? `Цена открытия ${price} фиксируется в начале периода и больше не изменяется. «Да» выигрывает, если итоговая цена строго выше неё; «Нет» выигрывает, если итоговая цена ниже или равна ей.`
      : "«Да» выигрывает, если итоговая цена строго выше зафиксированной цены открытия; «Нет» выигрывает, если итоговая цена ниже или равна ей.",
    isBinance
      ? `Приём ставок закрывается после 70% периода. Результат публикуется только после двух совпавших подтверждений Binance${periodSuffix}; недоступные или расходящиеся данные остаются на повторной проверке без автоматического void.`
      : `Приём ставок закрывается после 70% периода. Результат определяется по последней цене закрытия в проверенном наборе доступных 15-минутных сессионных свечей ${provider}${periodSuffix}; пропуски не заполняются, а недоступные или расходящиеся данные остаются на повторной проверке.`,
  ].join(" ");
}

const NATURAL_TEMPLATES = new Set(["NaturalEarthquake", "NaturalWeather"]);

function isNaturalTemplate(template: string | null | undefined): boolean {
  return Boolean(template && NATURAL_TEMPLATES.has(template));
}

/** Admin catalog families. Matches `GET /api/admin/events?type=` so the finished list can hide hourly windows. */
export const ADMIN_EVENT_TYPES = ["hourly", "forex", "economic", "natural", "football", "manual"] as const;
export type AdminEventType = (typeof ADMIN_EVENT_TYPES)[number];

export const isAdminEventType = (value: string | null | undefined): value is AdminEventType =>
  Boolean(value && (ADMIN_EVENT_TYPES as readonly string[]).includes(value));

function isHourlyInterval(interval: string | null | undefined): boolean {
  return interval?.trim().toLocaleLowerCase("en") === "1h";
}

export function eventTypeOf(event: {
  markets?: readonly { template?: string | null; sourceInterval?: string | null }[];
}): AdminEventType | null {
  const markets = event.markets ?? [];
  if (markets.some((market) => isNaturalTemplate(market.template))) return "natural";
  if (markets.some((market) => market.template === "FootballMatch")) return "football";
  if (markets.some((market) => market.template === "EconomicRelease")) return "economic";
  if (markets.some((market) => market.template === "PriceDirection" && isHourlyInterval(market.sourceInterval))) return "hourly";
  if (markets.some((market) => market.template === "PriceDirection")) return "forex";
  if (markets.some((market) => market.template === "ManualBinary" || market.template === "MutuallyExclusive")) return "manual";
  return null;
}

export const adminEventTypeLabel: Record<AdminEventType, string> = {
  hourly: "Часовые",
  forex: "Forex и CFD",
  economic: "Экономика",
  natural: "Природа",
  football: "Футбол",
  manual: "Ручные",
};

const RU_MONTHS_NOMINATIVE = ["январь", "февраль", "март", "апрель", "май", "июнь", "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь"];
const RU_MONTHS_PREPOSITIONAL = ["январе", "феврале", "марте", "апреле", "мае", "июне", "июле", "августе", "сентябре", "октябре", "ноябре", "декабре"];
const RU_MONTHS_GENITIVE = ["января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря"];
const EN_MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

/**
 * The natural automation composes its Russian titles from the stored locative phrase, so a title carries the inflected
 * place with its own preposition — «в Японии», but «на Филиппинах». Admin market and event rows carry only that title,
 * so the English name is recovered by looking the whole phrase up instead of inflecting or trimming anything. Both
 * lists are the seeded coverage.
 */
const RU_LOCATIVE_TO_EN_COUNTRY: Record<string, string> = {
  "в Японии": "Japan",
  "в Индонезии": "Indonesia",
  "в Чили": "Chile",
  "в Мексике": "Mexico",
  "в Турции": "Turkey",
  "на Филиппинах": "Philippines",
  "в США": "United States",
  "в Перу": "Peru",
  "в Китае": "China",
  "в Иране": "Iran",
  "в Греции": "Greece",
  "в Италии": "Italy",
  "в Новой Зеландии": "New Zealand",
  "в Эквадоре": "Ecuador",
  "в Индии": "India",
  "в Непале": "Nepal",
};

const RU_LOCATIVE_TO_EN_CITY: Record<string, string> = {
  "в Пекине": "Beijing",
  "в Нью-Дели": "New Delhi",
  "в Вашингтоне": "Washington, D.C.",
  "в Джакарте": "Jakarta",
  "в Исламабаде": "Islamabad",
  "в Абудже": "Abuja",
  "в Бразилиа": "Brasília",
  "в Дакке": "Dhaka",
  "в Москве": "Moscow",
  "в Мехико": "Mexico City",
  "в Токио": "Tokyo",
  "в Маниле": "Manila",
  "в Аддис-Абебе": "Addis Ababa",
  "в Каире": "Cairo",
  "в Ханое": "Hanoi",
  "в Киншасе": "Kinshasa",
  "в Анкаре": "Ankara",
  "в Тегеране": "Tehran",
  "в Берлине": "Berlin",
  "в Бангкоке": "Bangkok",
};

function englishMonthYear(russianMonth: string, months: string[], year: string): string | null {
  const index = months.indexOf(russianMonth.toLocaleLowerCase("ru"));
  return index < 0 ? null : `${EN_MONTHS[index]} ${year}`;
}

function englishFullDate(day: string, russianMonth: string, year: string): string | null {
  const index = RU_MONTHS_GENITIVE.indexOf(russianMonth.toLocaleLowerCase("ru"));
  return index < 0 ? null : `${EN_MONTHS[index]} ${Number(day)}, ${year}`;
}

/**
 * The specification's English question is stored verbatim in the authored rules, so it is preferred over rebuilding
 * one. Rows without rules fall back to rebuilding the question from the Russian title.
 */
function englishNaturalQuestion(market: MarketLabelSource): string | null {
  const authored = /^Исходная формулировка: (.+)$/m.exec(market.rules ?? "")?.[1]?.trim();
  if (authored) return authored;
  const magnitude = /^Произойдёт ли ((?:в|на) .+?) землетрясение магнитудой (-?\d+) или выше в ([а-яё]+) (\d{4})\?$/.exec(market.title.trim());
  if (magnitude) {
    const country = RU_LOCATIVE_TO_EN_COUNTRY[magnitude[1]];
    const period = englishMonthYear(magnitude[3], RU_MONTHS_PREPOSITIONAL, magnitude[4]);
    return country && period ? `Will an earthquake of magnitude ${magnitude[2]} or higher occur in ${country} in ${period}?` : null;
  }
  const count = /^Произойдёт ли ((?:в|на) .+?) (-?\d+) или больше землетрясений в ([а-яё]+) (\d{4})\?$/.exec(market.title.trim());
  if (count) {
    const country = RU_LOCATIVE_TO_EN_COUNTRY[count[1]];
    const period = englishMonthYear(count[3], RU_MONTHS_PREPOSITIONAL, count[4]);
    return country && period ? `Will ${count[2]} or more earthquakes occur in ${country} in ${period}?` : null;
  }
  const maximum = /^Достигнет ли максимальная температура ((?:в|на) .+?) (-?\d+) °C или выше (\d{1,2}) ([а-яё]+) (\d{4})\?$/.exec(market.title.trim());
  if (maximum) {
    const city = RU_LOCATIVE_TO_EN_CITY[maximum[1]];
    const date = englishFullDate(maximum[3], maximum[4], maximum[5]);
    return city && date ? `Will the maximum temperature in ${city} reach ${maximum[2]}°C or higher on ${date}?` : null;
  }
  const minimum = /^Опустится ли минимальная температура ((?:в|на) .+?) до (-?\d+) °C или ниже (\d{1,2}) ([а-яё]+) (\d{4})\?$/.exec(market.title.trim());
  if (minimum) {
    const city = RU_LOCATIVE_TO_EN_CITY[minimum[1]];
    const date = englishFullDate(minimum[3], minimum[4], minimum[5]);
    return city && date ? `Will the minimum temperature in ${city} fall to ${minimum[2]}°C or lower on ${date}?` : null;
  }
  return null;
}

function englishNaturalEventTitle(title: string): string | null {
  const earthquakes = /^Землетрясения ((?:в|на) .+?) — ([а-яё]+) (\d{4})$/.exec(title.trim());
  if (earthquakes) {
    const country = RU_LOCATIVE_TO_EN_COUNTRY[earthquakes[1]];
    const period = englishMonthYear(earthquakes[2], RU_MONTHS_NOMINATIVE, earthquakes[3]);
    return country && period ? `Earthquakes in ${country} — ${period}` : null;
  }
  const temperature = /^Температура ((?:в|на) .+?) — (\d{1,2}) ([а-яё]+) (\d{4})$/.exec(title.trim());
  if (temperature) {
    const city = RU_LOCATIVE_TO_EN_CITY[temperature[1]];
    const date = englishFullDate(temperature[2], temperature[3], temperature[4]);
    return city && date ? `${city} Temperature — ${date}` : null;
  }
  return null;
}

export function localizedEventTitle(event: EventLabelSource, locale: AdminLocale): string {
  if (event.markets?.some((market) => isNaturalTemplate(market.template))) {
    return locale === "en" ? englishNaturalEventTitle(event.title) ?? event.title : event.title;
  }
  if (event.markets?.some((market) => market.template === "EconomicRelease")) {
    if (locale === "ru") return event.title;
    const match = /^(.+) \u2014 \u043f\u0443\u0431\u043b\u0438\u043a\u0430\u0446\u0438\u044f (\d{1,2}) ([\u0430-\u044f]{3}) (\d{4})$/.exec(event.title.trim());
    if (!match) return event.title;
    const date = englishReleaseDate(match[2], match[3], match[4]);
    return date ? `${match[1]} \u2014 released ${date}` : event.title;
  }
  const automaticMarkets = event.markets?.filter((market) => market.template === "PriceDirection") ?? [];
  if (!automaticMarkets.length) return event.title;
  const instruments = [...new Set(automaticMarkets
    .map((market) => instrumentName(market.sourceSymbol, locale))
    .filter((instrument): instrument is string => Boolean(instrument)))];
  if (!instruments.length) return event.title;
  const periods = [...new Set(automaticMarkets
    .map(marketPeriod)
    .filter((period): period is Period => Boolean(period))
    .map((period) => periodLabel(period, locale)))];
  return `${instruments.join(" + ")}${periods.length ? ` · ${periods.join(" + ")}` : ""}`;
}

export function localizedCategoryTitle(title: string, slug: string | null | undefined, locale: AdminLocale): string {
  if (slug === "forex") return locale === "en" ? "Forex & CFDs" : "Forex и CFD";
  if (locale === "ru") return title;
  if (slug === "crypto") return "Cryptocurrency";
  if (slug === "economy") return "Economy";
  if (slug === "natural") return "Natural";
  if (slug === "politics") return "Politics";
  if (slug === "sports" || slug === "sport") return "Sports";
  if (slug?.includes("crypto") && slug?.includes("hour")) return "Crypto · 1 hour";
  return title;
}

export function localizedSubcategoryTitle(title: string, slug: string | null | undefined, locale: AdminLocale): string {
  if (locale === "ru") return title;
  if (slug === "weather") return "Weather";
  if (slug === "earthquakes") return "Earthquakes";
  return title;
}

export function catalogPathLabel(
  categoryTitle: string,
  categorySlug: string | null | undefined,
  subcategoryTitle: string | null | undefined,
  subcategorySlug: string | null | undefined,
  locale: AdminLocale,
): string {
  const category = localizedCategoryTitle(categoryTitle, categorySlug, locale);
  if (!subcategoryTitle && !subcategorySlug) return category;
  return `${category} · ${localizedSubcategoryTitle(subcategoryTitle ?? "", subcategorySlug, locale)}`;
}

type EventSearchSource = EventLabelSource & {
  id: string;
  category: string;
  categorySlug?: string | null;
  subcategory?: string | null;
  subcategorySlug?: string | null;
};

/** Matches the events table haystack: stored titles/slugs plus the localized catalog path. */
export function eventMatchesCatalogSearch(event: EventSearchSource, query: string, locale: AdminLocale): boolean {
  const tag = locale === "en" ? "en-US" : "ru-RU";
  const needle = query.trim().toLocaleLowerCase(tag);
  if (!needle) return true;
  return [
    event.title,
    localizedEventTitle(event, locale),
    event.id,
    event.category,
    event.categorySlug ?? "",
    event.subcategory ?? "",
    event.subcategorySlug ?? "",
    localizedCategoryTitle(event.category, event.categorySlug, locale),
    localizedSubcategoryTitle(event.subcategory ?? "", event.subcategorySlug, locale),
    catalogPathLabel(event.category, event.categorySlug, event.subcategory, event.subcategorySlug, locale),
  ].join(" ").toLocaleLowerCase(tag).includes(needle);
}

function localizeStoredTwelveDataTitle(title: string, locale: AdminLocale): string | null {
  const ruPeriod = /^Вырастет ли (.+) в течение следующего (часа|дня|месяца)\?$/i.exec(title);
  if (ruPeriod) {
    const periods: Record<string, Period> = { часа: "hour", дня: "day", месяца: "month" };
    return twelveDataTitle(localizeInstrumentName(ruPeriod[1], locale), periods[ruPeriod[2].toLocaleLowerCase("ru")], null, locale);
  }
  const ruYear = /^Вырастет ли (.+) к концу (\d{4}) года\?$/i.exec(title);
  if (ruYear) return twelveDataTitle(localizeInstrumentName(ruYear[1], locale), "year", Number(ruYear[2]), locale);
  const enPeriod = /^Will (.+) rise over the next (hour|day|month)\?$/i.exec(title);
  if (enPeriod) return twelveDataTitle(localizeInstrumentName(enPeriod[1], locale), enPeriod[2].toLocaleLowerCase("en") as Period, null, locale);
  const enYear = /^Will (.+) rise by the end of (\d{4})\?$/i.exec(title);
  return enYear ? twelveDataTitle(localizeInstrumentName(enYear[1], locale), "year", Number(enYear[2]), locale) : null;
}

function translateStoredPeriod(value: string): string {
  return value.replace("1 час", "1 hour").replace("1 день", "1 day").replace("1 месяц", "1 month").replace("1 год", "1 year");
}

function formatPrice(value: number, locale: AdminLocale): string {
  return new Intl.NumberFormat(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 8 }).format(value);
}

function parseDate(value?: string | null): Date | null {
  if (!value) return null;
  const parsed = new Date(value);
  return Number.isFinite(parsed.getTime()) ? parsed : null;
}

function shiftUtc(value: Date, period: Period): Date {
  const shifted = new Date(value.getTime());
  if (period === "hour") shifted.setUTCHours(shifted.getUTCHours() + 1);
  if (period === "day") shifted.setUTCDate(shifted.getUTCDate() + 1);
  if (period === "month") shifted.setUTCMonth(shifted.getUTCMonth() + 1);
  if (period === "year") shifted.setUTCFullYear(shifted.getUTCFullYear() + 1);
  return shifted;
}
