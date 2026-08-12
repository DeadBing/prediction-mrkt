"use client";

import { useEffect, useState } from "react";
import { marketAcceptsOrders } from "@/lib/market-trading";
import type { MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";

export type TradingWindowMarket = Pick<
  MarketSummary,
  "status" | "opensAt" | "closesAt" | "tradingClosesAt" | "acceptsOrders"
>;

export function useMarketAcceptsOrders(market: TradingWindowMarket): boolean {
  const [acceptsOrders, setAcceptsOrders] = useState(market.acceptsOrders);

  useEffect(() => {
    const update = () => setAcceptsOrders(marketAcceptsOrders(
      market.status,
      market.opensAt,
      market.closesAt,
      market.tradingClosesAt,
    ));
    const timer = window.setInterval(update, 250);
    return () => window.clearInterval(timer);
  }, [market.closesAt, market.opensAt, market.status, market.tradingClosesAt]);

  return acceptsOrders;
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
  const [count, setCount] = useState(() => markets.filter((market) => market.acceptsOrders).length);

  useEffect(() => {
    const update = () => setCount(markets.filter((market) => marketAcceptsOrders(
      market.status,
      market.opensAt,
      market.closesAt,
      market.tradingClosesAt,
    )).length);
    const timer = window.setInterval(update, 250);
    return () => window.clearInterval(timer);
  }, [markets]);

  return <>{count.toLocaleString(localeTag)}</>;
}
