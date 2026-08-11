import type { AdminLocale } from "@/i18n/core";

type MarketLabelSource = {
  title: string;
  template?: string | null;
  rules?: string | null;
  sourceProvider?: string | null;
  sourceSymbol?: string | null;
  sourceInterval?: string | null;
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
  if (market.template !== "PriceDirection") {
    if (locale === "en") {
      const compactSymbol = /\b(BTC|ETH)[/-]?USDT\b/i.exec(market.title)?.[0];
      if (compactSymbol && /(?:Будет|Была) ли цена закрытия|выше цены открытия/i.test(market.title)) {
        const symbol = formatSourceSymbol(compactSymbol);
        if (symbol) return `Will the ${symbol} closing price be higher than its opening price over the observation hour?`;
      }
    }
    return market.title;
  }
  const symbol = formatSourceSymbol(market.sourceSymbol);
  if (!symbol) return market.title;
  return locale === "en"
    ? `Will the ${symbol} closing price be higher than its opening price over the observation hour?`
    : `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`;
}

export function localizedMarketRules(market: MarketLabelSource, locale: AdminLocale): string {
  if (locale === "ru" || market.template !== "PriceDirection") return market.rules ?? "";
  const symbol = formatSourceSymbol(market.sourceSymbol) ?? market.sourceSymbol ?? "the selected symbol";
  const provider = market.sourceProvider?.trim() || "Binance Spot";
  const interval = market.sourceInterval?.trim() || "1h";
  return [
    `The outcome source is the final ${provider} ${interval} candle for ${symbol} over the exact published interval.`,
    "UP wins when close > open; NOT_UP wins when close <= open.",
    "The result is published only after two matching confirmations. Unavailable or conflicting data remains pending for retry and is not automatically voided.",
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
