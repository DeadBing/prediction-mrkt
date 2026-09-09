import type { MarketDetail, MarketStatus, OrderBookLevel } from "./types";

export function marketAcceptsOrders(
  status: MarketStatus,
  opensAt: string,
  closesAt: string,
  tradingClosesAt: string | null | undefined,
  nowMilliseconds = Date.now(),
): boolean {
  if (status !== "open") return false;

  const opensAtMilliseconds = Date.parse(opensAt);
  const closesAtMilliseconds = Date.parse(tradingClosesAt ?? closesAt);
  return Number.isFinite(nowMilliseconds)
    && Number.isFinite(opensAtMilliseconds)
    && Number.isFinite(closesAtMilliseconds)
    && nowMilliseconds >= opensAtMilliseconds
    && nowMilliseconds < closesAtMilliseconds;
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
