import assert from "node:assert/strict";
// @ts-expect-error Node's native type stripping requires the explicit TypeScript extension.
import { formatDurationPhrase, formatStrikePrice, localizedPriceDirectionTitle, priceDirectionRules, priceDirectionTitle } from "./price-direction-copy.ts";

function compact(value: string): string {
  return value.replaceAll(/\s|\u00a0|\u202f/g, " ").trim();
}

assert.match(formatStrikePrice(118500, "ru"), /118\s500/);
assert.equal(formatStrikePrice(118500.12, "en"), "118,500.12");
assert.equal(formatDurationPhrase(60 * 60 * 1000, "ru"), "1 час");
assert.equal(formatDurationPhrase(5 * 60 * 1000, "ru"), "5 минут");
assert.equal(formatDurationPhrase(15 * 60 * 1000, "en"), "15 minutes");
assert.equal(
  compact(priceDirectionTitle("BTC/USDT", 118500, 60 * 60 * 1000, "ru")),
  "Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?",
);
assert.equal(
  priceDirectionTitle("BTC/USDT", 118500, 60 * 60 * 1000, "en"),
  "Will the BTC/USDT price be above 118,500 USDT in 1 hour?",
);

const liveTitle = localizedPriceDirectionTitle({
  template: "PriceDirection",
  title: "Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?",
  sourceSymbol: "BTC-USDT",
  strikePrice: 118500,
  opensAt: "2026-08-12T12:00:00Z",
  expectedResolutionAt: "2026-08-12T13:00:00Z",
}, "en");
assert.equal(liveTitle, "Will the BTC/USDT price be above 118,500 USDT in 1 hour?");

const legacyTitle = localizedPriceDirectionTitle({
  template: "PriceDirection",
  title: "Будет ли цена закрытия ETH/USDT выше цены открытия за час наблюдения?",
  sourceSymbol: "ETH-USDT",
}, "en");
assert.equal(legacyTitle, "Will the ETH/USDT closing price be higher than its opening price over the observation hour?");

const rules = priceDirectionRules("BTC/USDT", 118500, "ru");
assert.match(rules[1], /118\s500/);
assert.match(rules[1], /ниже или равна/);
assert.match(rules[2], /70%/);

console.log("price-direction-copy tests passed");
