import assert from "node:assert/strict";
import { changedMmParameters, increasesMmRisk, mapMarketMakingSnapshot, marketMakingDraft, marketMakingUpdate, mmAtomsToVusd, mmErrorMessages, mmLimitFields, mmMetricFields, mmQuoteFields, mmUsagePercent, mmUtcPeriods, mmVusdToAtoms } from "./market-making.ts";
import { hasEnglishTranslation, translateAdmin } from "../i18n/core.ts";

const limits = { capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 500_000, dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, maxOrderSizeAtoms: 100_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000 };
const remote = { settings: { mode: "EXCHANGE_ONLY", revision: 7, limits, quoteLevels: 3, baseQuoteSize: 4 },
  metrics: { status: "OFF", availableCapitalAtoms: 4_999_999, currentRiskAtoms: 100_000, dailyVolumeAtoms: 1_234_567, monthlyVolumeAtoms: 4_000_000, dailyPnlAtoms: -1, monthlyPnlAtoms: -150_000, activeMmOrders: 2, dailyPeriodStart: "2026-10-09T00:00:00Z", monthlyPeriodStart: "2026-10-01T00:00:00Z" },
  categories: [{ categoryId: "crypto", slug: "crypto", title: "Crypto", enabled: true,
    overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, key === "eventRiskLimit" ? 250_000 : null])), effectiveLimits: { ...limits, eventRiskLimitAtoms: 250_000 },
    currentRiskAtoms: 100_000, dailyVolumeAtoms: 1_234_567, monthlyVolumeAtoms: 4_000_000, dailyPnlAtoms: -1, monthlyPnlAtoms: -150_000, activeMmOrders: 2, stopReason: "mm_daily_stop_loss_reached", dailyPausedUntil: "2026-10-10T00:00:00Z" }],
  activationBlockers: [], runtimeEnabled: true, canManage: false, updatedAt: "2026-10-09T23:59:59Z" };
const snapshot = mapMarketMakingSnapshot(remote);
assert.equal(snapshot.metrics.availableCapital, 499.9999);
assert.equal(snapshot.metrics.dailyVolume, 123.4567);
assert.equal(snapshot.metrics.dailyPnl, -0.0001);
assert.equal(snapshot.categories[0].overrides.capital, null);
assert.equal(snapshot.categories[0].effectiveLimits.eventRiskLimit, 25);
assert.equal(snapshot.categories[0].stopReason, "mm_daily_stop_loss_reached");
assert.equal(snapshot.canManage, false);
assert.equal(snapshot.metrics.dailyPeriodStart, "2026-10-09T00:00:00Z");
assert.deepEqual(mmUtcPeriods(snapshot.updatedAt), { day: "2026-10-09", month: "2026-10" });
assert.equal(mmVusdToAtoms("0.0001"), 1);
assert.equal(mmVusdToAtoms("123.4567"), 1_234_567);
assert.equal(mmVusdToAtoms(" 0 "), 0);
assert.throws(() => mmAtomsToVusd(Number.MAX_SAFE_INTEGER + 1));
assert.throws(() => mmAtomsToVusd(0.5));
for (const invalid of ["", "0.00001", "-1", "1e4", "NaN", "1,25", "900719925474.0992"]) assert.throws(() => mmVusdToAtoms(invalid));
const draft = marketMakingDraft(snapshot);
assert.deepEqual(changedMmParameters(snapshot, draft), []);
assert.equal(increasesMmRisk(snapshot, draft), false);
const input = marketMakingUpdate(snapshot, draft, "  reviewed risk  ", true);
assert.equal(input.expectedRevision, 7);
assert.equal(input.reason, "reviewed risk");
assert.equal(input.limits.dailyVolumeLimitAtoms, 10_000_000);
assert.equal(input.categories[0].overrides.capitalAtoms, null);
assert.equal(input.categories[0].overrides.eventRiskLimitAtoms, 250_000);
assert.equal(input.confirmActivation, false);
assert.equal(input.confirmRiskIncrease, true);
draft.limits.eventRiskLimit = "49.0000";
assert.equal(increasesMmRisk(snapshot, draft), false);
assert.deepEqual(changedMmParameters(snapshot, draft), [{ label: "Лимит риска события", before: "50", after: "49.0000", categoryId: undefined }]);
draft.categories[0].overrides.eventRiskLimit = "";
assert.equal(increasesMmRisk(snapshot, draft), true, "clearing an override increases effective risk up to the global ceiling");
draft.categories[0].overrides.eventRiskLimit = "10000";
draft.limits.eventRiskLimit = "20";
assert.equal(increasesMmRisk(snapshot, draft), false, "global limit overrides a higher category limit");
draft.mode = "EXCHANGE_WITH_MM";
assert.equal(marketMakingUpdate(snapshot, draft, "activate", true).confirmActivation, true);
assert.equal(marketMakingUpdate(snapshot, draft, "activate", false).confirmActivation, false);
for (const invalid of ["0", "1.5", "-1", "9007199254740992"]) assert.throws(() => marketMakingUpdate(snapshot, { ...draft, quoteLevels: invalid }, "review"));
assert.throws(() => marketMakingUpdate(snapshot, { ...draft, quoteLevels: "11" }, "review"));
assert.throws(() => marketMakingUpdate(snapshot, { ...draft, baseQuoteSize: "1000001" }, "review"));
assert.equal(mmUsagePercent(5, 10), 50);
assert.equal(mmUsagePercent(5, 0), 100);
assert.equal(mmUsagePercent(0, 0), 0);
assert.equal(mmUsagePercent(12, 10), 120);
assert.equal(mmMetricFields.length, 8);
for (const { label, tip } of [...mmLimitFields, ...mmMetricFields, ...mmQuoteFields]) {
  assert.ok(hasEnglishTranslation(label), `missing label translation: ${label}`);
  assert.ok(hasEnglishTranslation(tip), `missing tooltip translation: ${tip}`);
  assert.notEqual(translateAdmin("en", tip), tip);
}
for (const reason of Object.values(mmErrorMessages)) assert.ok(hasEnglishTranslation(reason), `missing error translation: ${reason}`);
console.log("market-making tests passed");
