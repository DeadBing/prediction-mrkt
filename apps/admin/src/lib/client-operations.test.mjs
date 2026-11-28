import assert from "node:assert/strict";
import { canResumeEmptyEvent, marketPublicationSlug } from "./event-publication.ts";
const eventId = "01010101-0202-4303-8404-050505050505";
assert.equal(marketPublicationSlug("x".repeat(91), eventId, 1), "x".repeat(91) + "-market-1");
for (const length of [92, 99, 100]) {
  assert.equal(marketPublicationSlug("x".repeat(length), eventId, 1), `event-${eventId}-market-1`);
  assert.equal(marketPublicationSlug("x".repeat(length), eventId, 12), `event-${eventId}-market-12`);
}
assert.equal(canResumeEmptyEvent({ marketsCount: 0, grouping: "None", seriesKey: null }), true);
assert.equal(canResumeEmptyEvent({ marketsCount: 1 }), false);
assert.equal(canResumeEmptyEvent({ marketsCount: 0, grouping: "Independent" }), false);
assert.equal(canResumeEmptyEvent({ marketsCount: 0, seriesKey: "daily-weather" }), false);
import { permissionForMetricRoute } from "./admin-navigation.ts";
for (const [href, permission] of [
  ["/users?hasOpenPositions=true", "users.read"], ["/risk?status=Open", "risk.read"],
  ["/users/documents?status=Pending", "documents.read"], ["/users/support/active", "support.read"],
  ["/users/sessions#recent", "sessions.read"], ["/trading-fees", "platform.market-making"],
  ["/trading-pilot", "platform.operations"],
  ["/payments/withdrawals?status=Pending", "payments.read"], ["/unknown", undefined],
  ["https://example.test/users", undefined],
]) assert.equal(permissionForMetricRoute(href), permission);
import { refreshChatHistory, isOperationReadOnly, amountAtoms, countryFlag, dateInputValue, formQuery, queryString, operationModules, statisticViews, metricNames, statusNames, riskNames } from "./client-operations.ts";
import { hasEnglishTranslation } from "../i18n/core.ts";

assert.equal(amountAtoms("0.0001"), 1);
assert.equal(amountAtoms("123.4567"), 1234567);
assert.equal(amountAtoms("100000000"), 1000000000000);
assert.throws(() => amountAtoms("100000000.0001"));
for (const invalid of ["0", "-1", "1e5", "NaN", "1.00001", "1,5", "9007199254740993", ""]) assert.throws(() => amountAtoms(invalid));
assert.equal(countryFlag("RU"), "🇷🇺"); assert.equal(countryFlag(""), ""); assert.equal(countryFlag("RUS"), "");
const form = new FormData(); form.set("from", "2026-09-01"); form.set("to", "2026-09-23"); form.set("userId", " user ");
const query = new URLSearchParams(formQuery(form));
assert.equal(query.get("from"), "2026-09-01T00:00:00.000Z"); assert.equal(query.get("to"), "2026-09-24T00:00:00.000Z");
assert.equal(dateInputValue(query.get("to"), true), "2026-09-23"); assert.equal(query.get("userId"), "user");
assert.equal(new URLSearchParams(queryString({ direction: "Deposit" }, { direction: "Withdrawal" })).get("direction"), "Withdrawal");
const labels = [...Object.values(metricNames), ...Object.values(statusNames), ...Object.values(riskNames)];
for (const config of Object.values(operationModules)) labels.push(config.title, config.group, config.description, ...(config.notice ? [config.notice] : []), ...config.filters.map(f => f.label), ...config.columns.map(c => c.label));
for (const config of Object.values(statisticViews)) labels.push(config.title, ...config.filters.map(f => f.label));
assert.deepEqual([...new Set(labels)].filter(label => /[А-Яа-яЁё]/.test(label) && !hasEnglishTranslation(label)), [], "Every dynamic Russian label must have an exact English key");
for (const endpoint of ["payments", "documents", "sessions"]) assert.equal(isOperationReadOnly(endpoint), false, "Creation has no terminal record");
for (const status of ["Requested", "Pending"]) assert.equal(isOperationReadOnly("payments", { status }), false);
for (const status of ["Completed", "Rejected", "Cancelled", "Failed", "Refunded"]) assert.equal(isOperationReadOnly("payments", { status }), true);
for (const status of ["Pending", "Approved"]) assert.equal(isOperationReadOnly("documents", { status }), false);
for (const status of ["Expired", "Rejected", "ResubmissionRequired"]) assert.equal(isOperationReadOnly("documents", { status }), true);
assert.equal(isOperationReadOnly("sessions", { revokedAt: null }), false);
assert.equal(isOperationReadOnly("sessions", { revokedAt: "2026-09-23T00:00:00Z" }), true);
const chatPage = (start, end, next) => ({ messages: Array.from({ length: end - start + 1 }, (_, i) => ({ id: String(start + i), text: String(start + i) })), next });
const original = chatPage(1, 100, null);
const extended = refreshChatHistory(original, chatPage(2, 101, "2"));
assert.deepEqual(extended, chatPage(1, 101, null), "The 101st message keeps the first message accessible");
assert.deepEqual(refreshChatHistory(extended, chatPage(2, 101, "2")), extended, "Refresh must not duplicate messages");
assert.deepEqual(refreshChatHistory(chatPage(2, 201, "2"), chatPage(103, 202, "103")), chatPage(2, 202, "2"), "Keep loaded older pages and their cursor");
assert.deepEqual(refreshChatHistory(original, chatPage(202, 301, "202")), chatPage(202, 301, "202"), "A gap must keep a loadable server cursor");
assert.deepEqual(refreshChatHistory(original, { messages: [], next: null }), { messages: [], next: null });
assert.deepEqual(refreshChatHistory({ messages: [], next: null }, chatPage(1, 1, null)), chatPage(1, 1, null));
console.log("client-operations tests passed");
