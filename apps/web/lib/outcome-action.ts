import { formatContractPrice, formatContractPriceNumber } from "./format";
import { pick, type Locale } from "./locale";
import type { Outcome } from "./types";

export function outcomeAction(outcome: Outcome, tradeable: boolean, locale: Locale) {
  if (!tradeable) return { action: pick(locale, "Открыть", "Open"), value: pick(locale, "Обзор", "View"), price: "" };
  if (outcome.bestAskAtoms == null) {
    return { action: pick(locale, "Разместить лимитную заявку", "Place limit order"), value: pick(locale, "Лимит", "Limit"), price: "" };
  }
  const ask = outcome.bestAskAtoms / 10_000;
  return { action: pick(locale, "Купить", "Buy"), value: formatContractPriceNumber(ask, locale), price: formatContractPrice(ask, locale) };
}
