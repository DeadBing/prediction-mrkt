import type { OrderBookLevel, OrderSide, OrderTimeInForce, TradingFeeProfile } from "./types";

export const ATOMS_PER_VUSD = 10_000;

export function tradingFeeAtoms(quantity: number, priceAtoms: number, feeRate: number, feeModel: TradingFeeProfile["feeModel"] = "ProbabilityWeighted"): number {
  const simple = feeModel === "ExecutedNotional";
  const numerator = BigInt(quantity) * BigInt(Math.round(feeRate * 1_000_000)) * BigInt(priceAtoms) * BigInt(simple ? 1 : ATOMS_PER_VUSD - priceAtoms);
  const denominator = BigInt(1_000_000 * (simple ? 1 : ATOMS_PER_VUSD));
  return Number((numerator + denominator - BigInt(1)) / denominator);
}

// Each contract may fill separately, so the reserve rounds each contract up at the worst permitted price.
export function maximumTradingFeeAtoms(quantity: number, limitPriceAtoms: number, side: OrderSide, profile: TradingFeeProfile): number {
  const peakPrice = profile.feeModel === "ExecutedNotional"
    ? side === "buy" ? limitPriceAtoms : 9_900
    : side === "buy" ? Math.min(limitPriceAtoms, 5_000) : Math.max(limitPriceAtoms, 5_000);
  return quantity * tradingFeeAtoms(1, peakPrice, Math.max(profile.takerFeeRate, profile.makerFeeRate), profile.feeModel);
}

export function limitPriceFeeAtoms(quantity: number, priceAtoms: number, profile: TradingFeeProfile): number {
  return quantity * tradingFeeAtoms(1, priceAtoms, Math.max(profile.takerFeeRate, profile.makerFeeRate), profile.feeModel);
}

export function buyReserveAtoms(quantity: number, limitPriceAtoms: number, profile: TradingFeeProfile): number {
  return quantity * limitPriceAtoms + maximumTradingFeeAtoms(quantity, limitPriceAtoms, "buy", profile);
}

export function quantityWithinBuyBudget(budgetAtoms: number, limitPriceAtoms: number, profile: TradingFeeProfile): number {
  return Math.max(0, Math.floor(budgetAtoms / buyReserveAtoms(1, limitPriceAtoms, profile)));
}

export function estimateFeeExecution(levels: OrderBookLevel[], side: OrderSide, limitPriceAtoms: number | undefined, requestedQuantity: number, profile: TradingFeeProfile | null, timeInForce?: OrderTimeInForce) {
  let remaining = requestedQuantity;
  let filledQuantity = 0;
  let grossAtoms = 0;
  let feeAtoms = 0;
  if (limitPriceAtoms === undefined || !profile) return { filledQuantity, grossAtoms, feeAtoms, averagePrice: null };
  for (const level of levels) {
    const priceAtoms = Math.round(level.price * ATOMS_PER_VUSD);
    if (side === "buy" ? priceAtoms > limitPriceAtoms : priceAtoms < limitPriceAtoms) break;
    const quantity = Math.min(remaining, level.quantity);
    filledQuantity += quantity;
    grossAtoms += quantity * priceAtoms;
    feeAtoms += tradingFeeAtoms(quantity, priceAtoms, profile.takerFeeRate, profile.feeModel);
    remaining -= quantity;
    if (remaining <= 0) break;
  }
  if (timeInForce === "FOK" && remaining > 0) return { filledQuantity: 0, grossAtoms: 0, feeAtoms: 0, averagePrice: null };
  return { filledQuantity, grossAtoms, feeAtoms, averagePrice: filledQuantity > 0 ? grossAtoms / filledQuantity / ATOMS_PER_VUSD : null };
}

export function positionCostAtoms(costBasisAtoms: number, positionQuantity: number, soldQuantity: number): number | null {
  if (positionQuantity <= 0 || soldQuantity > positionQuantity) return null;
  return Math.floor(costBasisAtoms * soldQuantity / positionQuantity);
}

export interface PositionCostQuote {
  outcomeId: string;
  mode: string;
  revision: number;
  quantity: number;
  costBasisAtoms: number;
}

export function currentPositionCostAtoms(quote: PositionCostQuote | null, outcomeId: string, mode: string, revision: number, soldQuantity: number): number | null {
  if (!quote || quote.outcomeId !== outcomeId || quote.mode !== mode || quote.revision !== revision) return null;
  return positionCostAtoms(quote.costBasisAtoms, quote.quantity, soldQuantity);
}
