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

export function localizedMarketTitle(market: MarketLabelSource, locale: AdminLocale): string {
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
  if (slug?.includes("crypto") && slug?.includes("hour")) return "Crypto · 1 hour";
  return title;
}
