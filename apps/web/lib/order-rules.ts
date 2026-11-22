import type { MarketDetail } from "./types";

export type MarketOrderRules = Pick<MarketDetail, "tradingMode" | "minimumOrderAtoms" | "maximumOrderAtoms" | "priceTickAtoms">;

export function effectiveOrderRules(market: MarketOrderRules) {
  return {
    tradingMode: market.tradingMode ?? "ClassicMm",
    minimumOrderAtoms: market.minimumOrderAtoms ?? 100,
    maximumOrderAtoms: market.maximumOrderAtoms ?? 250_000,
    priceTickAtoms: market.priceTickAtoms ?? 1,
  };
}

export function normalizeOrderPrice(value: number, tickAtoms: number): number {
  const safe = Number.isFinite(value) ? value : 0.01;
  return Math.max(Math.ceil(100 / tickAtoms) * tickAtoms,
    Math.min(Math.floor(9900 / tickAtoms) * tickAtoms, Math.round(safe * 10_000 / tickAtoms) * tickAtoms)) / 10_000;
}

export function protectedOrderPrice(anchorAtoms: number, guardAtoms: number, tickAtoms: number, side: "buy" | "sell"): number | undefined {
  const limitAtoms = side === "buy"
    ? Math.floor(Math.min(9900, anchorAtoms + guardAtoms) / tickAtoms) * tickAtoms
    : Math.ceil(Math.max(100, anchorAtoms - guardAtoms) / tickAtoms) * tickAtoms;
  return limitAtoms >= 100 && limitAtoms <= 9900 ? limitAtoms / 10_000 : undefined;
}

export function orderRuleError(priceAtoms: number | undefined, quantity: number, rules: ReturnType<typeof effectiveOrderRules>): "size" | "tick" | null {
  if (priceAtoms === undefined || !Number.isSafeInteger(priceAtoms) || priceAtoms < 100 || priceAtoms > 9900 || priceAtoms % rules.priceTickAtoms !== 0) return "tick";
  const notional = priceAtoms * quantity;
  return !Number.isSafeInteger(quantity) || quantity <= 0 || !Number.isSafeInteger(notional) ||
    notional < rules.minimumOrderAtoms || notional > rules.maximumOrderAtoms ? "size" : null;
}

/** Text fields keep unfinished input. Only exactly representable ticket values reach the API. */
export function ticketNumber(text: string, fractionalDigits: number): number {
  const match = /^(\d+)(?:[.,](\d*))?$/.exec(text);
  if (!match || (match[2]?.length ?? 0) > fractionalDigits || (fractionalDigits === 0 && match[2] !== undefined)) return 0;
  const value = Number(text.replace(",", "."));
  return Number.isSafeInteger(Math.round(value * 10 ** fractionalDigits)) ? value : 0;
}
