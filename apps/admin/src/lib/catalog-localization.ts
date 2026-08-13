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
};

type EventLabelSource = {
  title: string;
  markets?: readonly MarketLabelSource[];
};

export function formatSourceSymbol(value: string | null | undefined): string | null {
  if (!value) return null;
  const normalized = value.trim().toUpperCase().replaceAll("-", "").replaceAll("/", "");
  const quote = ["USDT", "USDC", "USD", "BTC", "ETH"].find((candidate) =>
    normalized.length > candidate.length && normalized.endsWith(candidate));
  if (!quote) return value.trim().toUpperCase();
  return `${normalized.slice(0, -quote.length)}/${quote}`;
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
  const symbol = formatSourceSymbol(market.sourceSymbol) ?? formatSourceSymbol(/\b(BTC|ETH)[/-]?USDT\b/i.exec(market.title)?.[0] ?? null);
  if (typeof market.strikePrice === "number" && market.strikePrice > 0 && symbol) {
    const price = new Intl.NumberFormat(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 8 }).format(market.strikePrice);
    return locale === "en"
      ? `Will the ${symbol} price be above ${price} USDT in 1 hour?`
      : `Будет ли цена ${symbol} выше ${price} USDT через 1 час?`;
  }
  if (market.template !== "PriceDirection") {
    if (locale === "en") {
      const compactSymbol = /\b(BTC|ETH)[/-]?USDT\b/i.exec(market.title)?.[0];
      if (compactSymbol && /(?:Будет|Была) ли цена закрытия|выше цены открытия/i.test(market.title)) {
        const legacySymbol = formatSourceSymbol(compactSymbol);
        if (legacySymbol) return `Will the ${legacySymbol} closing price be higher than its opening price over the observation hour?`;
      }
      const strikeMatch = /Будет ли цена ([A-Z]{3,}\/USDT) выше (.+) USDT через (.+)\?/i.exec(market.title);
      if (strikeMatch) {
        return `Will the ${strikeMatch[1]} price be above ${strikeMatch[2]} USDT in ${strikeMatch[3]
          .replace("1 час", "1 hour")
          .replace("час", "hour")}?`;
      }
    }
    return market.title;
  }
  if (!symbol) return market.title;
  if (/(?:Будет|Была) ли цена закрытия|выше цены открытия|closing price be higher/i.test(market.title)) {
    return locale === "en"
      ? `Will the ${symbol} closing price be higher than its opening price over the observation hour?`
      : `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`;
  }
  if (locale === "en") {
    const strikeMatch = /Будет ли цена ([A-Z]{3,}\/USDT) выше (.+) USDT через (.+)\?/i.exec(market.title);
    if (strikeMatch) {
      return `Will the ${strikeMatch[1]} price be above ${strikeMatch[2]} USDT in ${strikeMatch[3]
        .replace("1 час", "1 hour")
        .replace("час", "hour")}?`;
    }
  }
  return market.title;
}

export function localizedMarketRules(market: MarketLabelSource, locale: AdminLocale): string {
  if (locale === "ru" || market.template !== "PriceDirection") return market.rules ?? "";
  const symbol = formatSourceSymbol(market.sourceSymbol) ?? market.sourceSymbol ?? "the selected symbol";
  const provider = market.sourceProvider?.trim() || "Binance Spot";
  const price = typeof market.strikePrice === "number" && market.strikePrice > 0
    ? new Intl.NumberFormat("en-US", { maximumFractionDigits: 8 }).format(market.strikePrice)
    : null;
  return [
    `The outcome source is the final ${provider} price for ${symbol} at the end of the published interval.`,
    price
      ? `The strike price ${price} USDT is the opening price of the in-progress hourly candle. It is captured at period start and never changes. UP wins when the final price is strictly above that strike; NOT_UP wins when the final price is lower or equal.`
      : "UP wins when the final price is strictly above the frozen strike; NOT_UP wins when the final price is lower or equal.",
    "Betting closes after 70% of the period. The result is published only after two matching confirmations. Unavailable or conflicting data remains pending for retry and is not automatically voided.",
  ].join(" ");
}

export function localizedEventTitle(event: EventLabelSource, locale: AdminLocale): string {
  if (event.markets?.some((market) => market.template === "EconomicRelease")) {
    if (locale === "ru") return event.title;
    const match = /^(.+) \u2014 \u043f\u0443\u0431\u043b\u0438\u043a\u0430\u0446\u0438\u044f (\d{1,2}) ([\u0430-\u044f]{3}) (\d{4})$/.exec(event.title.trim());
    if (!match) return event.title;
    const date = englishReleaseDate(match[2], match[3], match[4]);
    return date ? `${match[1]} \u2014 released ${date}` : event.title;
  }
  const automaticMarkets = event.markets?.filter((market) => market.template === "PriceDirection") ?? [];
  if (!automaticMarkets.length) return event.title;
  const symbols = [...new Set(automaticMarkets
    .map((market) => formatSourceSymbol(market.sourceSymbol))
    .filter((symbol): symbol is string => Boolean(symbol)))];
  if (!symbols.length) return event.title;
  return locale === "en"
    ? `${symbols.join(" + ")} · hourly markets`
    : `${symbols.join(" + ")} · часовые рынки`;
}

export function localizedCategoryTitle(title: string, slug: string | null | undefined, locale: AdminLocale): string {
  if (locale === "ru") return title;
  if (slug === "crypto") return "Cryptocurrency";
  if (slug === "economy") return "Economy";
  if (slug?.includes("crypto") && slug?.includes("hour")) return "Crypto · 1 hour";
  return title;
}
