import assert from "node:assert/strict";
import {
  displayInstrumentName,
  displaySourceSymbol,
  formatDurationPhrase,
  formatStrikePrice,
  localizedInstrumentName,
  localizedPriceDirectionTitle,
  priceDirectionPeriod,
  priceDirectionRowLabel,
  priceDirectionRules,
  priceDirectionTitle,
  sourceProviderLabel,
} from "./price-direction-copy";

function compact(value: string): string {
  return value.replaceAll(/\s|\u00a0|\u202f/g, " ").trim();
}

assert.match(priceDirectionRowLabel({ strikePrice: 118500 }, "ru"), /Выше 118\s500/);
assert.equal(priceDirectionRowLabel({ strikePrice: 118500 }, "en"), "Above 118,500");
assert.equal(priceDirectionRowLabel({ strikePrice: null }, "ru"), "Вырастет");
assert.equal(priceDirectionRowLabel({}, "en"), "Rise");

assert.match(formatStrikePrice(118500, "ru"), /118\s500/);
assert.equal(formatStrikePrice(118500.12, "en"), "118,500.12");
assert.equal(formatDurationPhrase(60 * 60 * 1000, "ru"), "1 час");
assert.equal(formatDurationPhrase(5 * 60 * 1000, "ru"), "5 минут");
assert.equal(formatDurationPhrase(15 * 60 * 1000, "en"), "15 minutes");
assert.equal(
  compact(priceDirectionTitle("BTC/USDT", 118500, "USDT", "hour", "ru")),
  "Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?",
);
assert.equal(
  priceDirectionTitle("BTC/USDT", 118500, "USDT", "hour", "en"),
  "Will the BTC/USDT price be above 118,500 USDT in 1 hour?",
);

const liveCryptoTitle = localizedPriceDirectionTitle({
  template: "PriceDirection",
  title: "Будет ли цена BTC/USDT выше 118 500 USDT через 1 час?",
  sourceProvider: "binance",
  sourceSymbol: "BTC-USDT",
  sourceInterval: "1h",
  strikePrice: 118500,
  opensAt: "2026-08-12T12:00:00Z",
  expectedResolutionAt: "2026-08-12T13:00:00Z",
}, "en");
assert.equal(liveCryptoTitle, "Will the BTC/USDT price be above 118,500 USDT in 1 hour?");

const legacyTitle = localizedPriceDirectionTitle({
  template: "PriceDirection",
  title: "Будет ли цена закрытия ETH/USDT выше цены открытия за час наблюдения?",
  sourceProvider: "binance",
  sourceSymbol: "ETH-USDT",
}, "en");
assert.equal(legacyTitle, "Will the ETH/USDT closing price be higher than its opening price over the observation hour?");

const instruments = {
  "EUR-USD": ["EUR/USD", "EUR/USD"],
  "GBP-USD": ["GBP/USD", "GBP/USD"],
  "USD-JPY": ["USD/JPY", "USD/JPY"],
  "AUD-USD": ["AUD/USD", "AUD/USD"],
  "XAU-USD": ["XAU/USD", "Gold"],
  "XAG-USD": ["XAG/USD", "Silver"],
  "WTI-USD": ["WTI/USD", "WTI Crude Oil"],
  "XBR-USD": ["XBR/USD", "Brent Crude Oil"],
} as const;
for (const [symbol, [displaySymbol, instrument]] of Object.entries(instruments)) {
  assert.equal(displaySourceSymbol(symbol), displaySymbol);
  assert.equal(displayInstrumentName(symbol), instrument);
}
assert.equal(displayInstrumentName("XAU-USD", null, "ru"), "золото");
assert.equal(localizedInstrumentName("Gold", "ru"), "золото");
assert.equal(localizedInstrumentName("золото", "en"), "Gold");
assert.equal(sourceProviderLabel("twelvedata"), "Twelve Data");
assert.equal(sourceProviderLabel("Twelve_Data"), "Twelve Data");
assert.equal(sourceProviderLabel("binance"), "Binance Spot");
assert.equal(displaySourceSymbol("BTCUSDT"), "BTC/USDT");
assert.equal(displaySourceSymbol("XAUUSD"), "XAU/USD");

const monthMarket = {
  template: "PriceDirection",
  title: "Вырастет ли Gold в течение следующего месяца?",
  sourceProvider: "twelvedata",
  sourceSymbol: "XAU-USD",
  sourceInterval: "1mo",
  strikePrice: 2441.12,
  opensAt: "2026-02-01T00:00:00Z",
  expectedResolutionAt: "2026-03-01T00:00:00Z",
};
assert.equal(priceDirectionPeriod(monthMarket), "month");
assert.equal(localizedPriceDirectionTitle(monthMarket, "en"), "Will Gold rise over the next month?");
assert.equal(localizedPriceDirectionTitle(monthMarket, "ru"), "Вырастет ли золото в течение следующего месяца?");

const yearMarket = {
  ...monthMarket,
  title: "Вырастет ли Brent Crude Oil к концу 2026 года?",
  sourceSymbol: "XBR-USD",
  sourceInterval: "1y",
  opensAt: "2026-01-01T00:00:00Z",
  expectedResolutionAt: "2027-01-01T00:00:00Z",
};
assert.equal(priceDirectionPeriod(yearMarket), "year");
assert.equal(localizedPriceDirectionTitle(yearMarket, "en"), "Will Brent Crude Oil rise by the end of 2026?");

assert.equal(
  localizedPriceDirectionTitle({ title: "Вырастет ли EUR/USD в течение следующего дня?", template: "PriceDirection" }, "en"),
  "Will EUR/USD rise over the next day?",
);
assert.equal(
  localizedPriceDirectionTitle({ title: "Вырастет ли Silver к концу 2026 года?", template: "PriceDirection" }, "en"),
  "Will Silver rise by the end of 2026?",
);

const cryptoRules = priceDirectionRules({
  title: liveCryptoTitle,
  sourceProvider: "binance",
  sourceSymbol: "BTC-USDT",
  sourceInterval: "1h",
  strikePrice: 118500,
  opensAt: "2026-08-12T12:00:00Z",
  expectedResolutionAt: "2026-08-12T13:00:00Z",
}, "ru");
assert.match(cryptoRules[0], /Binance Spot/);
assert.match(cryptoRules[1], /118\s500 USDT/);
assert.match(cryptoRules[1], /«Нет»/);
assert.match(cryptoRules[2], /70%/);
assert.match(cryptoRules[2], /1 час/);

const forexRules = priceDirectionRules(monthMarket, "en");
assert.match(forexRules[0], /Twelve Data/);
assert.match(forexRules[0], /XAU\/USD/);
assert.match(forexRules[1], /2,441\.12 USD/);
assert.match(forexRules[1], /Yes wins/);
assert.match(forexRules[1], /No wins/);
assert.match(forexRules[2], /1 month/);
assert.match(forexRules[2], /available 15-minute/);
assert.match(forexRules[2], /last close/);
assert.doesNotMatch(forexRules.join(" "), /Binance|USDT|hourly/i);

console.log("price-direction-copy tests passed");
