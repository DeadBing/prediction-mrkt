import type { MarketDetail, MarketStatus, OrderBookLevel } from "./types";

export function marketAcceptsOrders(
  status: MarketStatus,
  opensAt: string,
  closesAt: string,
  tradingClosesAt: string | null | undefined,
  nowMilliseconds = Date.now(),
  tradingEndedAt?: string | null,
): boolean {
  if (status !== "open" || tradingEndedAt != null) return false;

  const opensAtMilliseconds = Date.parse(opensAt);
  const closesAtMilliseconds = Date.parse(closesAt);
  const cutoffMilliseconds = Date.parse(tradingClosesAt ?? closesAt);
  return Number.isFinite(nowMilliseconds)
    && Number.isFinite(opensAtMilliseconds)
    && Number.isFinite(closesAtMilliseconds)
    && Number.isFinite(cutoffMilliseconds)
    && nowMilliseconds >= opensAtMilliseconds
    && nowMilliseconds < Math.min(cutoffMilliseconds, closesAtMilliseconds);
}

/**
 * Where a market stands on its own clock, for countdowns and timelines. Built on {@link marketAcceptsOrders}, so a
 * "trading" phase never disagrees with order acceptance:
 * - `scheduled` — not open yet; the boundary is `opensAt`;
 * - `trading` — orders are accepted; the boundary is `tradingClosesAt` (or `closesAt` when there is no earlier cutoff);
 * - `observation` — orders are no longer accepted but the market has not reached `closesAt` (for an hourly market this
 *   is the observation tail after the 70% cutoff); the boundary is `closesAt`;
 * - `suspended` — an operator paused the market; there is no boundary to count down to;
 * - `awaiting_result` — `closesAt` has passed, or the market is closing, resolving or settling;
 * - `inactive` — draft, settled, cancelled, or dates that cannot be read.
 * Lifecycle status alone never yields `trading`: the clock must also be inside the trading window.
 */
export type MarketPhase = "scheduled" | "trading" | "observation" | "suspended" | "awaiting_result" | "inactive";

export interface MarketPhaseState {
  phase: MarketPhase;
  /** The instant the phase is next expected to change, or null when nothing is counting down. */
  boundaryAt: number | null;
}

export function marketPhase(
  status: MarketStatus,
  opensAt: string,
  closesAt: string,
  tradingClosesAt: string | null | undefined,
  nowMilliseconds: number,
  tradingEndedAt?: string | null,
): MarketPhaseState {
  const opensAtMilliseconds = Date.parse(opensAt);
  const closesAtMilliseconds = Date.parse(closesAt);
  const cutoffMilliseconds = Date.parse(tradingClosesAt ?? closesAt);
  const readable = Number.isFinite(nowMilliseconds)
    && Number.isFinite(opensAtMilliseconds)
    && Number.isFinite(closesAtMilliseconds)
    && Number.isFinite(cutoffMilliseconds);

  switch (status) {
    case "draft":
    case "settled":
    case "cancelled":
      return { phase: "inactive", boundaryAt: null };
    case "resolving":
    case "settling":
    case "closing":
    case "closed":
      return { phase: "awaiting_result", boundaryAt: null };
    case "suspended":
      return { phase: "suspended", boundaryAt: null };
    case "scheduled":
      return readable && nowMilliseconds < opensAtMilliseconds
        ? { phase: "scheduled", boundaryAt: opensAtMilliseconds }
        : { phase: "scheduled", boundaryAt: null };
    case "open":
      if (!readable) return { phase: "inactive", boundaryAt: null };
      if (nowMilliseconds < opensAtMilliseconds) return { phase: "scheduled", boundaryAt: opensAtMilliseconds };
      if (marketAcceptsOrders(status, opensAt, closesAt, tradingClosesAt, nowMilliseconds, tradingEndedAt)) {
        return { phase: "trading", boundaryAt: Math.min(cutoffMilliseconds, closesAtMilliseconds) };
      }
      return nowMilliseconds < closesAtMilliseconds
        ? { phase: "observation", boundaryAt: closesAtMilliseconds }
        : { phase: "awaiting_result", boundaryAt: null };
  }
}

/** Time left until a boundary, compact and locale-aware: `2 д 5 ч`, `3 ч 24 мин`, `07:05`. Never negative. */
export function formatTimeLeft(milliseconds: number, locale: "ru" | "en"): string {
  // Rounded up: while any time is left the label never reads 00:00.
  const total = Number.isFinite(milliseconds) ? Math.max(0, Math.ceil(milliseconds / 1_000)) : 0;
  const days = Math.floor(total / 86_400);
  const hours = Math.floor((total % 86_400) / 3_600);
  const minutes = Math.floor((total % 3_600) / 60);
  const seconds = total % 60;
  if (days > 0) return locale === "ru" ? `${days} д ${hours} ч` : `${days}d ${hours}h`;
  if (hours > 0) return locale === "ru" ? `${hours} ч ${minutes} мин` : `${hours}h ${minutes}m`;
  return `${minutes.toString().padStart(2, "0")}:${seconds.toString().padStart(2, "0")}`;
}

/** Share of a window already elapsed, clamped to 0..100. Zero for an unreadable or empty window. */
export function windowElapsedPercent(startMilliseconds: number, endMilliseconds: number, nowMilliseconds: number): number {
  const span = endMilliseconds - startMilliseconds;
  if (!Number.isFinite(span) || span <= 0 || !Number.isFinite(nowMilliseconds)) return 0;
  return Math.min(100, Math.max(0, ((nowMilliseconds - startMilliseconds) / span) * 100));
}

/**
 * The outcome a market page should open on. A link that quotes one side must open that side's ticket; an unknown or
 * missing request falls back to the first outcome rather than to whatever was asked for.
 */
/** Quick/IOC should not look placeable when the book cannot fill any of the requested size. */
export function quickOrderHasNoFill(filledQuantity: number, submitQuantity: number): boolean {
  return submitQuantity > 0 && filledQuantity <= 0;
}

export function initialOutcomeId(outcomeIds: readonly string[], requested: string | undefined): string | undefined {
  if (outcomeIds.length === 0) return undefined;
  return requested !== undefined && outcomeIds.includes(requested) ? requested : outcomeIds[0];
}

export type ExecutableBookLevel = OrderBookLevel & { includesImpliedLiquidity?: boolean };
export type ExecutableBook = { bids: ExecutableBookLevel[]; asks: ExecutableBookLevel[] };

export function executableBookForOutcome(market: { outcomes: readonly { id: string }[]; orderBooks: MarketDetail["orderBooks"] }, outcomeId: string): ExecutableBook {
  const direct = market.orderBooks[outcomeId] ?? { bids: [], asks: [] };
  if (market.outcomes.length !== 2) return direct;

  const opposite = market.outcomes.find((item) => item.id !== outcomeId);
  const oppositeBook = opposite ? market.orderBooks[opposite.id] : undefined;
  if (!oppositeBook?.bids.length) return direct;

  // A resting BUY on the opposite binary outcome is executable liquidity for this BUY:
  // both participants fund one complete set, and the late taker pays the remainder to 1 VUSD.
  const levels = new Map<number, { quantity: number; includesImpliedLiquidity: boolean }>();
  for (const ask of direct.asks) {
    const atoms = Math.round(ask.price * 10_000);
    const current = levels.get(atoms) ?? { quantity: 0, includesImpliedLiquidity: false };
    current.quantity += ask.quantity;
    levels.set(atoms, current);
  }
  for (const bid of oppositeBook.bids) {
    const atoms = 10_000 - Math.round(bid.price * 10_000);
    if (atoms < 100 || atoms > 9_900) continue;
    const current = levels.get(atoms) ?? { quantity: 0, includesImpliedLiquidity: false };
    const quantity = Math.min(bid.quantity, Math.max(0, bid.participantQuantity ?? 0));
    if (!Number.isFinite(quantity) || quantity <= 0) continue;
    current.quantity += quantity;
    current.includesImpliedLiquidity = true;
    levels.set(atoms, current);
  }

  let total = 0;
  const asks = [...levels.entries()]
    .sort(([left], [right]) => left - right)
    .map(([atoms, level]) => {
      total += level.quantity;
      return {
        price: atoms / 10_000,
        quantity: level.quantity,
        total,
        includesImpliedLiquidity: level.includesImpliedLiquidity,
      };
    });
  return { bids: direct.bids, asks };
}
