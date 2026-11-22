"use client";

import { useSharedClock } from "./countdown";
import { marketAcceptsOrders } from "@/lib/market-trading";
import type { MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";

export type TradingWindowMarket = Pick<
  MarketSummary,
  "status" | "opensAt" | "closesAt" | "tradingClosesAt" | "tradingEndedAt" | "acceptsOrders"
>;

function acceptsAt(market: TradingWindowMarket, now: number | null) {
  return now === null ? market.acceptsOrders : marketAcceptsOrders(
    market.status, market.opensAt, market.closesAt, market.tradingClosesAt, now, market.tradingEndedAt);
}

export function useMarketAcceptsOrders(market: TradingWindowMarket): boolean {
  return acceptsAt(market, useSharedClock());
}

export function MarketTradingStatus({ market }: { market: TradingWindowMarket }) {
  const { t } = useI18n();
  const acceptsOrders = useMarketAcceptsOrders(market);

  if (acceptsOrders) return <>{t("Торги открыты", "Trading open")}</>;
  if (market.status === "open") return <>{t("Идёт наблюдение", "Observation in progress")}</>;
  return <>{t("Торги по расписанию", "Scheduled")}</>;
}

export function OpenMarketsCount({ markets }: { markets: TradingWindowMarket[] }) {
  const { localeTag } = useI18n();
  const now = useSharedClock();
  const count = markets.filter((market) => acceptsAt(market, now)).length;
  return <>{count.toLocaleString(localeTag)}</>;
}
