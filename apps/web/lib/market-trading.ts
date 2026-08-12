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
