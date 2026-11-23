"use client";

import { Timer } from "lucide-react";
import { useSyncExternalStore } from "react";
import { formatTimeLeft, marketPhase, type MarketPhase } from "@/lib/market-trading";
import type { MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";

/**
 * One clock for the whole page. Every countdown subscribes to the same one-second ticker instead of starting its
 * own interval, and the server snapshot is `null`, so the server render and the first client render agree; the
 * real time appears only after hydration.
 */
let clockNow: number | null = null;
let clockTimer: number | null = null;
const clockListeners = new Set<() => void>();

function subscribeClock(listener: () => void) {
  clockListeners.add(listener);
  if (clockTimer === null) {
    clockNow = Date.now();
    clockTimer = window.setInterval(() => {
      clockNow = Date.now();
      clockListeners.forEach((notify) => notify());
    }, 1_000);
  }
  return () => {
    clockListeners.delete(listener);
    if (clockListeners.size === 0 && clockTimer !== null) {
      window.clearInterval(clockTimer);
      clockTimer = null;
      clockNow = null;
    }
  };
}

const clientClock = () => clockNow;
const serverClock = () => null;

export function useSharedClock(): number | null {
  return useSyncExternalStore(subscribeClock, clientClock, serverClock);
}

export type CountdownMarket = Pick<MarketSummary, "status" | "opensAt" | "closesAt" | "tradingClosesAt" | "tradingEndedAt">;

const URGENT_MS = 60 * 60 * 1_000;

export function usePhase(market: CountdownMarket): { now: number | null; phase: MarketPhase | null; boundaryAt: number | null } {
  const now = useSharedClock();
  if (now === null) return { now, phase: null, boundaryAt: null };
  const state = marketPhase(market.status, market.opensAt, market.closesAt, market.tradingClosesAt, now, market.tradingEndedAt);
  return { now, ...state };
}

/**
 * A compact status chip for a market or an event card: time left to bet, time to open, or what the market waits for.
 * It renders a neutral placeholder until the browser clock is available, so hydration never mismatches.
 */
export function MarketCountdown({ market }: { market: CountdownMarket }) {
  const { locale, t } = useI18n();
  const { now, phase, boundaryAt } = usePhase(market);

  // Draft and cancelled markets never count anything down; render nothing on the server and the client alike.
  if (market.status === "draft" || market.status === "cancelled") return null;
  if (now === null || phase === null) return <span className="countdown-chip is-pending" aria-hidden="true"><Timer size={14} />—</span>;
  const left = boundaryAt === null ? null : formatTimeLeft(boundaryAt - now, locale);
  const urgent = phase === "trading" && boundaryAt !== null && boundaryAt - now < URGENT_MS;

  switch (phase) {
    case "trading":
      return <span className={`countdown-chip${urgent ? " is-urgent" : ""}`}><Timer size={14} aria-hidden="true" />{t("Ставки ещё", "Bets close in")} <strong>{left}</strong></span>;
    case "scheduled":
      return <span className="countdown-chip"><Timer size={14} aria-hidden="true" />{left ? <>{t("Откроется через", "Opens in")} <strong>{left}</strong></> : t("Торги по расписанию", "Scheduled")}</span>;
    case "observation":
      return <span className="countdown-chip is-muted"><Timer size={14} aria-hidden="true" />{t("Ставки закрыты", "Bets closed")}</span>;
    case "suspended":
      return <span className="countdown-chip is-muted"><Timer size={14} aria-hidden="true" />{t("Торги приостановлены", "Trading paused")}</span>;
    case "awaiting_result":
      return <span className="countdown-chip is-muted"><Timer size={14} aria-hidden="true" />{t("Ожидает результата", "Awaiting result")}</span>;
    case "inactive":
      return market.status === "settled" ? <span className="countdown-chip is-muted">{t("Рассчитан", "Settled")}</span> : null;
  }
}

/** The earliest betting deadline among markets that accept orders right now, counted down on the shared clock. */
export function NextBettingClose({ markets }: { markets: CountdownMarket[] }) {
  const { locale } = useI18n();
  const now = useSharedClock();
  if (now === null) return <>—</>;
  const deadlines = markets
    .map((market) => marketPhase(market.status, market.opensAt, market.closesAt, market.tradingClosesAt, now, market.tradingEndedAt))
    .filter((state) => state.phase === "trading" && state.boundaryAt !== null)
    .map((state) => state.boundaryAt as number);
  if (!deadlines.length) return <>—</>;
  const left = Math.min(...deadlines) - now;
  return <span className={left < URGENT_MS ? "is-urgent" : undefined}>{formatTimeLeft(left, locale)}</span>;
}
