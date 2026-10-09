import assert from "node:assert/strict";
import { formatTradingFeeAtoms, formatTradingFeeRate, parseTradingFeeRate, tradingFeeDraft, tradingFeeErrorMessages, tradingFeeMetricFields, tradingFeeRateFields, tradingFeeUpdate, tradingFeeVusd } from "./trading-fees.ts";
import { hasEnglishTranslation } from "../i18n/core.ts";

const snapshot = { settings: { revision: 7, takerFeeRate: 0.04, makerFeeRate: 0, canEdit: true, observedAt: "2026-10-09T00:00:00Z",
  categories: [{ categoryId: "category", slug: "crypto", title: "Криптовалюты", takerFeeRate: null, makerFeeRate: 0, effectiveTakerFeeRate: 0.04, effectiveMakerFeeRate: 0 }] }, revenue: {} };
const draft = tradingFeeDraft(snapshot);
assert.equal(draft.categories[0].takerFeeRate, "");
assert.equal(draft.categories[0].makerFeeRate, "0");
const update = tradingFeeUpdate(snapshot, draft);
assert.equal(update.expectedRevision, 7);
assert.equal(update.categories[0].takerFeeRate, null);
assert.equal(update.categories[0].makerFeeRate, 0, "explicit zero must not inherit the global rate");
for (const rate of ["0", "0.000001", "0.04", "1.000000"]) assert.equal(parseTradingFeeRate(rate), Number(rate));
for (const rate of ["", "-1", "1.000001", "0.0000001", "NaN", "1e-2", "0,04", "Infinity"]) assert.throws(() => parseTradingFeeRate(rate));
assert.equal(tradingFeeVusd(1), 0.0001);
assert.equal(formatTradingFeeAtoms(1, "en"), "0.0001 VUSD");
assert.equal(formatTradingFeeRate(0.000001, "en"), "0.0001%");
assert.throws(() => tradingFeeVusd(Number.MAX_SAFE_INTEGER + 1));
assert.throws(() => tradingFeeVusd(-1));
for (const { label, tip } of [...tradingFeeRateFields, ...tradingFeeMetricFields]) {
  assert.ok(hasEnglishTranslation(label), `missing label translation: ${label}`);
  assert.ok(hasEnglishTranslation(tip), `missing tooltip translation: ${tip}`);
}
for (const text of Object.values(tradingFeeErrorMessages)) assert.ok(hasEnglishTranslation(text), `missing error translation: ${text}`);
console.log("trading fee tests passed");
