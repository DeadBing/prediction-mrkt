import type { PlaceOrderInput } from "./browser-api";

export interface PendingOrder extends PlaceOrderInput {
  clientOrderId: string;
  walletId: string;
}

// Preserve a submission across ticket remounts and reloads in this tab. The user's
// wallet is tenant-specific. A late reply can clear only the command it confirms.
const memory = new Map<string, PendingOrder>();

function key(walletId: string, marketId: string) {
  return `premarex:pending-order:${walletId}:${marketId}`;
}

export function readPendingOrder(walletId: string, marketId: string): PendingOrder | null {
  const id = key(walletId, marketId);
  const cached = memory.get(id);
  if (cached) return cached;
  try {
    const raw = sessionStorage.getItem(id);
    if (!raw) return null;
    const order: PendingOrder = JSON.parse(raw);
    if (order?.marketId === marketId && order.walletId === walletId && typeof order.clientOrderId === "string" &&
        typeof order.outcomeId === "string" && (order.side === "buy" || order.side === "sell") &&
        ["IOC", "GTC", "FOK"].includes(order.timeInForce) && Number.isSafeInteger(order.quantity) &&
        order.quantity > 0 && Number.isFinite(order.priceVusd)) return order;
  } catch { /* Session storage is optional in restricted browser contexts. */ }
  return null;
}

export function savePendingOrder(order: PendingOrder) {
  const id = key(order.walletId, order.marketId);
  memory.set(id, order);
  try { sessionStorage.setItem(id, JSON.stringify(order)); } catch { /* Still retained for this page. */ }
}

export function forgetPendingOrder(order: PendingOrder) {
  if (readPendingOrder(order.walletId, order.marketId)?.clientOrderId !== order.clientOrderId) return;
  const id = key(order.walletId, order.marketId);
  memory.delete(id);
  try { sessionStorage.removeItem(id); } catch { /* Nothing else to clear in restricted storage. */ }
}
