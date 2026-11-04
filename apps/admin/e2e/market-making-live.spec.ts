import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { expect, test } from "@playwright/test";
import { mmLimitFields, type BackendMarketMakingSnapshot, type MarketMakingUpdate, type MmAtomOverrides } from "../src/lib/market-making";
import { createMockTradingFeeSnapshot, applyMockTradingFeeUpdate } from "../src/lib/trading-fees-mock";
import type { TradingFeeSnapshot, TradingFeeUpdate } from "../src/lib/trading-fees";
import type { MarketMakerCapitalRequest, MarketMakerCapitalSnapshot, MarketMakerResponse } from "../src/lib/admin-types";
import { marketMonitor } from "../src/lib/mock-data";

import { createMockAutomaticSnapshot, applyMockAutomaticSettings } from "../src/lib/automatic-market-making-mock";
import type { AutomaticSettingsRequest, AutomaticSnapshot } from "../src/lib/automatic-market-making";

const apiUrl = "http://127.0.0.1:5590";
const previewUrl = "http://127.0.0.1:3220";
let server: Server;
let preview: ChildProcess;
let snapshot: BackendMarketMakingSnapshot;
let automaticSnapshot: AutomaticSnapshot;
let automaticReceived: AutomaticSettingsRequest | null;
let received: MarketMakingUpdate | null;
let csrfHeader: string | undefined;
let saveError = "";
let feeSnapshot: TradingFeeSnapshot;
let feeReceived: TradingFeeUpdate | null;
let capitalBudget: MarketMakerCapitalSnapshot;
let refreshedProposal: MarketMakerCapitalRequest | null;
let valuationError: string | null;
let valuationModel: string;
let replacePendingOnPreview: boolean;
let mmMutations: { path: string; csrf: string | undefined }[];
const mmBase = `/api/admin/markets/${marketMonitor.market.id}`;

function reset() {
  automaticSnapshot = createMockAutomaticSnapshot(); automaticReceived = null;
  const limits = { capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 500_000, dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, maxOrderSizeAtoms: 100_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000 };
  snapshot = { settings: { mode: "EXCHANGE_ONLY", revision: 4, limits, quoteLevels: 3, baseQuoteSize: 4 },
    metrics: { status: "OFF", availableCapitalAtoms: 4_999_999, currentRiskAtoms: 10_000, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: -1, monthlyPnlAtoms: -1, activeMmOrders: 0, dailyPeriodStart: "2026-10-09T00:00:00Z", monthlyPeriodStart: "2026-10-01T00:00:00Z" },
    categories: [{ categoryId: "00000000-0000-0000-0000-000000000123", slug: "crypto", title: "Криптовалюты", enabled: true,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, null])) as MmAtomOverrides, effectiveLimits: limits,
      currentRiskAtoms: 10_000, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: -1, monthlyPnlAtoms: -1, activeMmOrders: 0 }],
    activationBlockers: [], runtimeEnabled: true, canManage: true, updatedAt: "2026-10-09T23:59:59Z" };
  received = null; csrfHeader = undefined; saveError = "";
  feeSnapshot = createMockTradingFeeSnapshot(); feeReceived = null;
  capitalBudget = { runtimeEnabled: true, pilotMaxLossAtoms: 500_000_000, pilotUsedRiskAtoms: 0, capital: null,
    pendingProposal: { id: "original-proposal", proposedBy: "admin", confirmedBy: null, expectedRevision: 0,
      createdAt: new Date().toISOString(), confirmedAt: null, cancelledAt: null,
      request: { id: "original-proposal", capitalAtoms: 100_000_000, maxLossAtoms: 100_000_000, completeSets: 500,
        spreadAtoms: 200, levels: 3, levelSpacingAtoms: 100, quoteSize: 4, maxCashBudgetAtoms: 10_000_000,
        maxInventoryPerOutcome: 1000, reason: "Approved initial allocation", automaticModel: "price-lognormal-v1",
        valuationId: "old-valuation", fairValue: { source: "Independent expired evidence",
          observedAt: new Date(Date.now() - 180_000).toISOString(), validUntil: new Date(Date.now() - 60_000).toISOString(),
          probabilitiesBps: { out_btc_up: 5000, out_btc_not_up: 5000 } } } } };
  refreshedProposal = null; valuationError = null; valuationModel = "price-lognormal-v1";
  replacePendingOnPreview = false; mmMutations = [];
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const path = new URL(request.url ?? "/", apiUrl).pathname;
    // Administrators sign in through their own endpoint (ADR 0004); a normal platform administrator reads these sections by permission.
    if (path === "/api/admin/auth/me") return response.end(JSON.stringify({ id: "admin", email: "qa@example.test", displayName: "QA admin", role: "Admin", isSuperAdmin: snapshot.canManage, isPlatform: true, permissions: ["dashboard.read", "markets.read", "platform.market-making"] }));
    if (path === "/api/admin/auth/csrf") return response.end(JSON.stringify({ token: "mm-test-csrf", header: "X-CSRF-TOKEN" }));
    if (path === `${mmBase}/monitor`) return response.end(JSON.stringify(marketMonitor));
    if (path === `${mmBase}/market-maker` && request.method === "GET") {
      const monitor: MarketMakerResponse = { runtimeEnabled: true, refreshSeconds: 5, activeQuotes: 0,
        reservedQuoteAtoms: 0, fairValueValidUntil: null, acceptsOrders: true, observedAt: new Date().toISOString(),
        inventories: marketMonitor.mm.inventories!, state: null,
        config: { systemAccountId: "dormant-mm", enabled: false, killSwitch: false, spreadAtoms: 200,
          levels: 3, levelSpacingAtoms: 100, quoteSize: 4, maxCashBudgetAtoms: 10_000_000, maxInventoryPerOutcome: 1000 } };
      return response.end(JSON.stringify(monitor));
    }
    if (path === `${mmBase}/market-maker/capital`) return response.end(JSON.stringify(capitalBudget));
    if (path.startsWith(`${mmBase}/market-maker/`) && request.method === "POST")
      mmMutations.push({ path, csrf: request.headers["x-csrf-token"] as string | undefined });
    if (path === `${mmBase}/market-maker/valuation`) {
      if (valuationError) return response.end(JSON.stringify({ available: false, error: valuationError, valuation: null }));
      if (replacePendingOnPreview) capitalBudget.pendingProposal = { ...capitalBudget.pendingProposal!, id: "another-admin-proposal" };
      return response.end(JSON.stringify({ available: true, error: null, valuation: {
        id: "fresh-valuation", marketId: marketMonitor.market.id, model: valuationModel, bindingHash: "test-binding",
        inputHash: "test-inputs", evidenceJson: "{}", createdAt: new Date().toISOString(),
        fairValue: { source: "Fresh independent evidence", observedAt: new Date().toISOString(),
          validUntil: new Date(Date.now() + 120_000).toISOString(), probabilitiesBps: { out_btc_up: 6000, out_btc_not_up: 4000 } }
      } }));
    }
    if (path === `${mmBase}/market-maker/capital/proposals/${capitalBudget.pendingProposal?.id}/valuation` && request.method === "POST") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        refreshedProposal = { ...JSON.parse(body), replacesProposalId: capitalBudget.pendingProposal!.id } as MarketMakerCapitalRequest;
        capitalBudget.pendingProposal = { ...capitalBudget.pendingProposal!, id: refreshedProposal.id, request: refreshedProposal };
        response.end(JSON.stringify(capitalBudget.pendingProposal));
      });
      return;
    }
    if (path === "/api/admin/automatic-market-making" && request.method === "GET") return response.end(JSON.stringify({ ...automaticSnapshot, canManage: snapshot.canManage }));
    if (path === "/api/admin/automatic-market-making/history") return response.end(JSON.stringify({ items: [], total: 0, offset: 0, limit: 50 }));
    if (path === "/api/admin/automatic-market-making" && request.method === "PUT") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        automaticReceived = JSON.parse(body) as AutomaticSettingsRequest; csrfHeader = request.headers["x-csrf-token"] as string | undefined;
        try { automaticSnapshot = applyMockAutomaticSettings({ ...automaticSnapshot, canManage: snapshot.canManage }, automaticReceived); response.end(JSON.stringify(automaticSnapshot)); }
        catch { response.statusCode = 409; response.end(JSON.stringify({ error: "automatic_settings_revision_conflict" })); }
      }); return;
    }
    if (path === "/api/admin/market-making" && request.method === "GET") return response.end(JSON.stringify(snapshot));
    if (path === "/api/admin/trading-fees" && request.method === "GET") return response.end(JSON.stringify(feeSnapshot));
    if (path === "/api/admin/trading-fees" && request.method === "PUT") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        feeReceived = JSON.parse(body) as TradingFeeUpdate; csrfHeader = request.headers["x-csrf-token"] as string | undefined;
        if (feeReceived.expectedRevision !== feeSnapshot.settings.revision) { response.statusCode = 409; return response.end(JSON.stringify({ error: "trading_fee_settings_revision_conflict" })); }
        feeSnapshot = applyMockTradingFeeUpdate(feeSnapshot, feeReceived); response.end(JSON.stringify(feeSnapshot));
      });
      return;
    }
    if (path === "/api/admin/market-making" && request.method === "PUT") {
      let body = ""; request.on("data", (chunk) => { body += chunk; });
      request.on("end", () => {
        received = JSON.parse(body) as MarketMakingUpdate; csrfHeader = request.headers["x-csrf-token"] as string | undefined;
        const reason = saveError || (received.expectedRevision !== snapshot.settings.revision ? "mm_settings_revision_conflict" : "");
        if (reason) { response.statusCode = 409; return response.end(JSON.stringify({ error: reason.split(";")[0], detail: reason })); }
        snapshot.settings = { ...snapshot.settings, mode: received.mode, limits: received.limits, quoteLevels: received.quoteLevels, baseQuoteSize: received.baseQuoteSize, revision: snapshot.settings.revision + 1 };
        snapshot.metrics.status = received.mode === "EXCHANGE_ONLY" ? "OFF" : "ON";
        return response.end(JSON.stringify(snapshot));
      });
      return;
    }
    response.statusCode = 404; response.end("{}");
  });
  await new Promise<void>((resolve) => server.listen(5590, "127.0.0.1", resolve));
  preview = spawn(process.execPath, [require.resolve("next/dist/bin/next"), "start", "--hostname", "127.0.0.1", "--port", "3220"], { windowsHide: true, env: { ...process.env, ADMIN_API_URL: `${apiUrl}/api`, ADMIN_MOCK_MODE: "false" }, stdio: ["ignore", "pipe", "pipe"] });
  await new Promise<void>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("MM preview did not start")), 20_000);
    preview.stdout?.on("data", (data) => { if (data.toString().includes("Ready")) { clearTimeout(timer); resolve(); } });
    preview.on("error", (error) => { clearTimeout(timer); reject(error); });
    preview.on("exit", (code) => { clearTimeout(timer); reject(new Error(`MM preview exited: ${code}`)); });
  });
});
test.afterAll(async () => { preview?.kill(); if (server) { server.closeAllConnections(); await new Promise<void>((resolve) => server.close(() => resolve())); } });
test.beforeEach(async ({ page }) => {
  reset();
  await page.route("**/api/**", async (route) => { const url = new URL(route.request().url()); const response = await route.fetch({ url: `${apiUrl}${url.pathname}${url.search}` }); await route.fulfill({ response }); });
});

test("Automatic live settings send atoms, explicit inheritance and the administrator CSRF token", async ({ page }) => {
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Настройки Automatic", exact: true }).click();
  const limit = page.locator(".amm-field").filter({ has: page.getByLabel("Лимит MM на одну заявку", { exact: true }) });
  await limit.getByLabel("Наследовать", { exact: true }).uncheck();
  await page.getByLabel("Лимит MM на одну заявку", { exact: true }).fill("100.0001");
  await page.getByLabel("Причина изменения Automatic").fill("Review exact live atom limit");
  await page.getByRole("button", { name: "Проверить и сохранить", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Подтверждаю", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Настройки Automatic сохранены.");
  expect(automaticReceived).toMatchObject({ expectedRevision: 0, scope: "Global", scopeId: null, confirmActivation: true,
    overrides: { maxMmFillPerOrderAtoms: 1_000_001, automaticEnabled: null, tradingMode: null } });
  expect(csrfHeader).toBe("mm-test-csrf");
});

test("Automatic live read-only admins cannot edit or fund markets", async ({ page }) => {
  snapshot.canManage = false;
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Настройки Automatic", exact: true }).click();
  await expect(page.getByLabel("Режим исполнения", { exact: true })).toBeDisabled();
  await expect(page.getByLabel("Automatic включён", { exact: true })).toBeDisabled();
  await expect(page.getByRole("button", { name: "Проверить и сохранить", exact: true })).toBeDisabled();
  await page.getByRole("button", { name: "Мониторинг риска", exact: true }).click();
  await expect(page.getByLabel("Общий выделенный капитал (VUSD)", { exact: true })).toBeDisabled();
  expect(automaticReceived).toBeNull();
});

test("Automatic polling preserves drafts and reports stale revision on save", async ({ page }) => {
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Настройки Automatic", exact: true }).click();
  const curve = page.locator(".amm-field").filter({ has: page.getByLabel("LMSR b", { exact: true }) });
  await curve.getByLabel("Наследовать", { exact: true }).uncheck();
  await page.getByLabel("LMSR b", { exact: true }).fill("700");
  automaticSnapshot.revision = 2;
  await expect(page.getByText("Настройки Automatic изменены другим администратором. Обновите данные.", { exact: true })).toBeVisible({ timeout: 10_000 });
  await expect(page.getByLabel("LMSR b", { exact: true })).toHaveValue("700");
  await page.getByLabel("Причина изменения Automatic").fill("Review stale curve draft");
  await page.getByRole("button", { name: "Проверить и сохранить", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Подтверждаю", exact: true }).click();
  await expect(page.getByRole("dialog").getByRole("alert")).toContainText("Настройки Automatic изменены другим администратором");
  expect(automaticReceived?.expectedRevision).toBe(0);
});

test("normal admins monitor exact live metrics with all mutations disabled", async ({ page }) => {
  snapshot.canManage = false;
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Classic MM", exact: true }).click();
  await expect(page.getByRole("switch", { name: "Режим MM" })).toBeDisabled();
  await expect(page.getByLabel("Капитал MM", { exact: true })).toBeDisabled();
  await expect(page.getByRole("checkbox", { name: "Криптовалюты", exact: true })).toBeDisabled();
  await expect(page.locator("[data-mm-metric=availableCapital]")).toContainText("499,9999 VUSD");
  await expect(page.locator("[data-mm-metric=dailyPnl]")).toContainText("-0,0001 VUSD");
  expect(received).toBeNull();
});

test("Trading Fees permits admin reads and disables every rate mutation", async ({ page }) => {
  snapshot.canManage = false; feeSnapshot.settings.canEdit = false;
  feeSnapshot.revenue.todayRevenueAtoms = 1;
  await page.goto(`${previewUrl}/admin/trading-fees`);
  await expect(page.getByLabel("Ставка Taker", { exact: true })).toBeDisabled();
  await expect(page.getByLabel("Ставка Maker", { exact: true })).toBeDisabled();
  await expect(page.getByRole("button", { name: "Сохранить ставки", exact: true })).toBeDisabled();
  await expect(page.locator(".ops-metric").first()).toContainText("0,0001 VUSD");
  expect(feeReceived).toBeNull();
});

test("Trading Fees sends a CSRF protected revision and preserves drafts on stale saves", async ({ page }) => {
  await page.goto(`${previewUrl}/admin/trading-fees`);
  await page.getByLabel("Ставка Taker", { exact: true }).fill("0.03");
  feeSnapshot.settings.revision = 1;
  await page.getByRole("button", { name: "Сохранить ставки", exact: true }).click();
  await expect(page.locator(".trading-fees-workspace").getByRole("alert")).toHaveText("Настройки комиссий изменены другим администратором. Обновите данные.");
  await expect(page.getByLabel("Ставка Taker", { exact: true })).toHaveValue("0.03");
  expect(feeReceived!.expectedRevision).toBe(0);
  expect(csrfHeader).toBe("mm-test-csrf");
  await page.getByRole("button", { name: "Обновить", exact: true }).click();
  await page.getByLabel("Ставка Maker", { exact: true }).fill("0.000001");
  await page.getByRole("button", { name: "Сохранить ставки", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Настройки торговых комиссий сохранены.");
  expect(feeReceived!.expectedRevision).toBe(1);
  expect(feeReceived!.makerFeeRate).toBe(0.000001);
});

test("live polling preserves an unsaved draft and rejects a stale settings revision", async ({ page }) => {
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Classic MM", exact: true }).click();
  await page.getByLabel("Глобальный лимит риска", { exact: true }).fill("250.0001");
  snapshot.metrics.dailyVolumeAtoms = 1_234_567; snapshot.settings.revision = 5;
  await expect(page.locator("[data-mm-metric=dailyVolume]")).toContainText("123,4567 VUSD", { timeout: 12_000 });
  await expect(page.getByLabel("Глобальный лимит риска", { exact: true })).toHaveValue("250.0001");
  await page.getByLabel("Причина изменения", { exact: true }).fill("Review changed global limit");
  await page.getByRole("button", { name: "Проверить и сохранить", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Подтверждаю", exact: true }).click();
  await expect(page.getByRole("dialog").getByRole("alert")).toHaveText("Настройки изменены другим администратором. Обновите данные.");
  expect(received!.expectedRevision).toBe(4);
  expect(received!.limits.globalRiskLimitAtoms).toBe(2_500_001);
  expect(csrfHeader).toBe("mm-test-csrf");
});

test("activation errors retain every concrete reason in English", async ({ page }) => {
  await page.context().addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  saveError = "mm_capital_insufficient_funds; mm_components_unhealthy";
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Classic MM", exact: true }).click();
  await page.getByLabel("Change reason", { exact: true }).fill("Activate selected category");
  await page.getByRole("switch", { name: "MM mode" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Confirm", exact: true }).click();
  const alert = page.getByRole("dialog").getByRole("alert");
  await expect(alert).toContainText("Insufficient allocated MM capital.");
  await expect(alert).toContainText("MM components report an error. Resolve it before activation.");
  await expect(alert).not.toContainText("mm_");
  await expect(page.getByRole("switch", { name: "MM mode" })).toHaveAttribute("aria-checked", "false");
  expect(received!.confirmActivation).toBe(true);
});

test("a smaller limit saves exact atoms through one CSRF protected request", async ({ page }) => {
  await page.goto(`${previewUrl}/admin/market-making`);
  await page.getByRole("button", { name: "Classic MM", exact: true }).click();
  await page.getByLabel("Максимальный размер заявки", { exact: true }).fill("9.0001");
  await page.getByLabel("Причина изменения", { exact: true }).fill("Reduce new order exposure");
  await page.getByRole("button", { name: "Проверить и сохранить", exact: true }).click();
  await expect(page.getByRole("dialog")).not.toContainText("Вы подтверждаете увеличение допустимого риска Premarex.");
  await page.getByRole("dialog").getByRole("button", { name: "Подтверждаю", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Настройки Market Making сохранены.");
  expect(received!.limits.maxOrderSizeAtoms).toBe(90_001);
  expect(received!.confirmActivation).toBe(false);
  expect(csrfHeader).toBe("mm-test-csrf");
  await expect(page.getByLabel("Максимальный размер заявки", { exact: true })).toHaveValue("9.0001");
});

test("expired automatic proposal refresh preserves all financial fields and never confirms funding", async ({ page }) => {
  const original = structuredClone(capitalBudget.pendingProposal!.request);
  await page.goto(`${previewUrl}/admin/markets/${marketMonitor.market.id}`);
  const panel = page.locator(".mm-panel");
  await expect(panel.getByRole("button", { name: "Подтвердить параметры и выделить средства", exact: true })).toBeDisabled();
  await panel.getByRole("button", { name: "Обновить оценку предложения", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("Оценка предложения обновлена. Проверьте новые вероятности и подтвердите выделение средств.");
  await expect(panel.getByRole("button", { name: "Подтвердить параметры и выделить средства", exact: true })).toBeEnabled();
  expect(refreshedProposal).not.toBeNull();
  for (const key of ["capitalAtoms", "maxLossAtoms", "completeSets", "spreadAtoms", "levels", "levelSpacingAtoms", "quoteSize", "maxCashBudgetAtoms", "maxInventoryPerOutcome", "reason", "automaticModel"] as const)
    expect(refreshedProposal![key]).toEqual(original[key]);
  expect(refreshedProposal!.id).not.toBe(original.id);
  expect(refreshedProposal!.valuationId).toBe("fresh-valuation");
  expect(refreshedProposal!.fairValue!.probabilitiesBps).toEqual({ out_btc_up: 6000, out_btc_not_up: 4000 });
  expect(mmMutations.map(x => x.path)).toEqual([`${mmBase}/market-maker/valuation`, `${mmBase}/market-maker/capital/proposals/original-proposal/valuation`]);
  expect(mmMutations.every(x => x.csrf === "mm-test-csrf")).toBe(true);
  expect(capitalBudget.capital).toBeNull();
});

test("proposal refresh fails closed on unavailable evidence with English feedback", async ({ page }) => {
  valuationError = "mm_model_source_unavailable";
  await page.context().addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  await page.goto(`${previewUrl}/admin/markets/${marketMonitor.market.id}`);
  const panel = page.locator(".mm-panel");
  await panel.getByRole("button", { name: "Refresh proposal valuation", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("The MM model source is unavailable or failed validation");
  expect(refreshedProposal).toBeNull();
  expect(capitalBudget.pendingProposal!.id).toBe("original-proposal");
  expect(mmMutations).toHaveLength(1);
});

test("proposal refresh refuses a different model version", async ({ page }) => {
  valuationModel = "football-no-vig-v1";
  await page.goto(`${previewUrl}/admin/markets/${marketMonitor.market.id}`);
  const panel = page.locator(".mm-panel");
  await panel.getByRole("button", { name: "Обновить оценку предложения", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("Вопрос или источник рынка изменился: согласуйте модель MM заново");
  expect(refreshedProposal).toBeNull();
  expect(mmMutations).toHaveLength(1);
});

test("a concurrent replacement is shown without overwriting its financial parameters", async ({ page }) => {
  replacePendingOnPreview = true;
  await page.goto(`${previewUrl}/admin/markets/${marketMonitor.market.id}`);
  const panel = page.locator(".mm-panel");
  await panel.getByRole("button", { name: "Обновить оценку предложения", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("Предложение изменилось. Обновите страницу и проверьте параметры.");
  expect(capitalBudget.pendingProposal!.id).toBe("another-admin-proposal");
  expect(refreshedProposal).toBeNull();
  expect(mmMutations).toHaveLength(1);
});
