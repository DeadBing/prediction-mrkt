import type { MarketStatus } from "./types";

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
