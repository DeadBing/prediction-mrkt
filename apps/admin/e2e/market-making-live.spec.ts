import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { expect, test } from "@playwright/test";
import { mmLimitFields, type BackendMarketMakingSnapshot, type MarketMakingUpdate, type MmAtomOverrides } from "../src/lib/market-making";
import { createMockTradingFeeSnapshot, applyMockTradingFeeUpdate } from "../src/lib/trading-fees-mock";
import type { TradingFeeSnapshot, TradingFeeUpdate } from "../src/lib/trading-fees";

const apiUrl = "http://127.0.0.1:5590";
const previewUrl = "http://127.0.0.1:3220";
let server: Server;
let preview: ChildProcess;
let snapshot: BackendMarketMakingSnapshot;
let received: MarketMakingUpdate | null;
let csrfHeader: string | undefined;
let saveError = "";
let feeSnapshot: TradingFeeSnapshot;
let feeReceived: TradingFeeUpdate | null;

function reset() {
  const limits = { capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 500_000, dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, maxOrderSizeAtoms: 100_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000 };
  snapshot = { settings: { mode: "EXCHANGE_ONLY", revision: 4, limits, quoteLevels: 3, baseQuoteSize: 4 },
    metrics: { status: "OFF", availableCapitalAtoms: 4_999_999, currentRiskAtoms: 10_000, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: -1, monthlyPnlAtoms: -1, activeMmOrders: 0, dailyPeriodStart: "2026-10-09T00:00:00Z", monthlyPeriodStart: "2026-10-01T00:00:00Z" },
    categories: [{ categoryId: "00000000-0000-0000-0000-000000000123", slug: "crypto", title: "Криптовалюты", enabled: true,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, null])) as MmAtomOverrides, effectiveLimits: limits,
      currentRiskAtoms: 10_000, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: -1, monthlyPnlAtoms: -1, activeMmOrders: 0 }],
    activationBlockers: [], runtimeEnabled: true, canManage: true, updatedAt: "2026-10-09T23:59:59Z" };
  received = null; csrfHeader = undefined; saveError = "";
  feeSnapshot = createMockTradingFeeSnapshot(); feeReceived = null;
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const path = new URL(request.url ?? "/", apiUrl).pathname;
    // Administrators sign in through their own endpoint (ADR 0004); a normal platform administrator reads these sections by permission.
    if (path === "/api/admin/auth/me") return response.end(JSON.stringify({ id: "admin", email: "qa@example.test", displayName: "QA admin", role: "Admin", isSuperAdmin: snapshot.canManage, isPlatform: true, permissions: ["dashboard.read", "markets.read", "platform.market-making"] }));
    if (path === "/api/admin/auth/csrf") return response.end(JSON.stringify({ token: "mm-test-csrf", header: "X-CSRF-TOKEN" }));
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

test("normal admins monitor exact live metrics with all mutations disabled", async ({ page }) => {
  snapshot.canManage = false;
  await page.goto(`${previewUrl}/admin/market-making`);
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
