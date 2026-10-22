import assert from "node:assert/strict";
import { marketMakerStatus, marketMakerValuationExpired, savedMarketMakerConfig } from "./mm-state.ts";

const now = Date.parse("2026-09-09T12:00:00Z");
assert.equal(marketMakerValuationExpired(new Date(now).toISOString(), now - 1), false);
assert.equal(marketMakerValuationExpired(new Date(now).toISOString(), now), true);
assert.equal(marketMakerValuationExpired(new Date(now).toISOString(), now + 1), true);
assert.equal(marketMakerValuationExpired(new Date(now).toISOString(), 0), false);
assert.equal(marketMakerValuationExpired(undefined, now), false);
assert.equal(marketMakerValuationExpired("invalid", now), true);
const snapshot = {
  config: { systemAccountId: "mm", enabled: true, killSwitch: false, spreadAtoms: 200,
    levels: 3, levelSpacingAtoms: 100, quoteSize: 10, maxCashBudgetAtoms: 100000, maxInventoryPerOutcome: 100 },
  state: { lastRefreshAt: new Date(now).toISOString(), lastError: null, consecutiveErrors: 0 },
  runtimeEnabled: true, acceptsOrders: true, activeQuotes: 12, reservedQuoteAtoms: 10000,
  fairValueValidUntil: new Date(now + 900000).toISOString(),
  refreshSeconds: 5, inventories: [], observedAt: new Date(now).toISOString(),
};
assert.equal(marketMakerStatus(snapshot, now), "Котирование активно");
assert.equal(marketMakerStatus(snapshot, now + 14999), "Котирование активно");
assert.equal(marketMakerStatus(snapshot, now + 15000), "Нет свежего подтверждения Worker");
assert.equal(marketMakerStatus(snapshot, now + 15001), "Нет свежего подтверждения Worker");
assert.equal(marketMakerStatus(snapshot, now - 1), "Нет свежего подтверждения Worker");
assert.equal(marketMakerStatus({ ...snapshot, fairValueValidUntil: null }, now), "Нет действующей оценки MM");
assert.equal(marketMakerStatus({ ...snapshot, fairValueValidUntil: new Date(now).toISOString() }, now), "Нет действующей оценки MM");
assert.equal(marketMakerStatus({ ...snapshot, activeQuotes: 0 }, now), "Котировки отсутствуют");
assert.equal(marketMakerStatus({ ...snapshot, acceptsOrders: false }, now), "Торговое окно закрыто");
assert.equal(marketMakerStatus({ ...snapshot, runtimeEnabled: false }, now), "Отключён на запуске");
assert.equal(marketMakerStatus({ ...snapshot, state: { ...snapshot.state, lastError: "placement failed" } }, now), "Ошибка котирования");
assert.equal(marketMakerStatus({ ...snapshot, config: { ...snapshot.config, killSwitch: true } }, now), "Kill switch активен");
assert.equal(marketMakerStatus({ ...snapshot, state: null }, now), "Нет свежего подтверждения Worker");
assert.equal(marketMakerStatus(null, now), "MM не настроен");
const disabled = { ...snapshot, config: { ...snapshot.config, enabled: false } };
const draft = savedMarketMakerConfig(disabled.config);
draft.enabled = true;
assert.equal(marketMakerStatus(disabled, now), "Котирование остановлено");
assert.equal("killSwitch" in draft, false);
console.log("mm-state tests passed");
