import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { expect, test } from "@playwright/test";
import { mmLimitFields, type BackendMarketMakingSnapshot, type MarketMakingUpdate, type MmAtomOverrides } from "../src/lib/market-making";
import { createMockTradingFeeSnapshot, applyMockTradingFeeUpdate } from "../src/lib/trading-fees-mock";
import type { TradingFeeSnapshot, TradingFeeUpdate } from "../src/lib/trading-fees";
import type { GroupReviewView, FootballProtocolView, MarketMakerCapitalRequest, MarketMakerCapitalSnapshot, MarketMakerResponse } from "../src/lib/admin-types";
import { dashboardData, footballOddsDashboard, jobRows, marketMonitor, whiteLabelCatalog } from "../src/lib/mock-data";
import { mockClientData } from "../src/lib/client-operations-mock";
import type { ClientUser } from "../src/lib/client-operations";

import { createMockAutomaticSnapshot, applyMockAutomaticSettings } from "../src/lib/automatic-market-making-mock";
import type { AutomaticSettingsRequest, AutomaticSnapshot } from "../src/lib/automatic-market-making";

const apiUrl = "http://127.0.0.1:5590";
const previewUrl = "http://127.0.0.1:3220";
const emptyEventId = "01010101-0202-4303-8404-050505050505";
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
let reviewer: string;
let scopedReader: boolean;
let operationsReader: boolean;
let protocol: FootballProtocolView | null;
let groupReview: GroupReviewView | null;
let monitorReads: string[];
let loginBlocked: boolean;
let loginChanges: { path: string; reason: string; csrf: string | undefined }[];
const mmBase = `/api/admin/markets/${marketMonitor.market.id}`;
const paidSiblingId = "fixture-settled-away";
const paidSiblingBase = `/api/admin/markets/${paidSiblingId}`;
const initialProtocol: FootballProtocolView = {
  matchId: "fixture-match", homeTeam: "Home United", awayTeam: "Away City", commenceTime: "2026-08-01T12:00:00Z",
  canPropose: true, reviewsPriorResult: false, proposalId: null, homeScore: null, awayScore: null, sourceUrl: null,
  proposedBy: null, confirmedBy: null,
};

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
  groupReview = null;
  reviewer = "admin"; scopedReader = false; operationsReader = false; protocol = null; monitorReads = [];
  loginBlocked = false; loginChanges = [];
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const path = new URL(request.url ?? "/", apiUrl).pathname;
    // Administrators sign in through their own endpoint (ADR 0004); a normal platform administrator reads these sections by permission.
    if (path === "/api/admin/auth/me") return response.end(JSON.stringify({ id: reviewer, email: "qa@example.test", displayName: "QA admin", role: "Admin", isSuperAdmin: !operationsReader && !scopedReader && snapshot.canManage, isPlatform: !scopedReader, permissions: operationsReader ? ["dashboard.read", "platform.operations"] : scopedReader ? ["markets.read", "users.read"] : ["dashboard.read", "markets.read", "platform.market-making"] }));
    if (path === "/api/admin/clients/dashboard") return response.end(JSON.stringify(mockClientData("dashboard", "")));
    if (path === "/api/admin/dashboard") return response.end(JSON.stringify(dashboardData));
    if (path === "/api/admin/events/" + emptyEventId) return response.end(JSON.stringify({
      id: emptyEventId, slug: "x".repeat(100), title: "Interrupted publication", grouping: "None", seriesKey: null,
      category: "Economy", status: "draft", marketsCount: 0, liveMarketsCount: 0, volumeAtoms: 0, volumeVusd: 0,
      startsAt: new Date().toISOString(), markets: [], owner: "Administrator",
    }));
    if (path === "/api/admin/jobs") return response.end(JSON.stringify(jobRows));
    if (path === "/api/admin/football-odds") {
      const secondSignature = new URL(request.url!, apiUrl).searchParams.get("awaitingConfirmation") === "true";
      const matches = footballOddsDashboard.matches.filter(match => match.awaitingConfirmation === secondSignature);
      return response.end(JSON.stringify({ ...footballOddsDashboard, matches, queueTotal: matches.length }));
    }
    if (path === "/api/admin/auth/csrf") return response.end(JSON.stringify({ token: "mm-test-csrf", header: "X-CSRF-TOKEN" }));
    if (path === "/api/admin/whitelabels/" + whiteLabelCatalog.items[0].id) return response.end(JSON.stringify({
      ...whiteLabelCatalog.items[0], logoUrl: "http://legacy-assets.example.test/logo.png",
      logoDarkUrl: "/api/legacy/image", faviconUrl: "ftp://legacy-assets.example.test/favicon.ico",
    }));
    if (path === "/api/admin/clients/users") {
      const data = mockClientData("users", "") as { items: ClientUser[] };
      const first = data.items.find(user => user.role === "User")!;
      return response.end(JSON.stringify({ ...data, total: 1, items: [{ ...first, loginAccountId: scopedReader ? null : "fixture-login", loginAccountBlocked: scopedReader ? null : loginBlocked }] }));
    }
    if (path.startsWith("/api/admin/accounts/fixture-login/") && request.method === "POST") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        loginChanges.push({ path, reason: JSON.parse(body).reason, csrf: request.headers["x-csrf-token"] as string });
        loginBlocked = path.endsWith("/block");
        response.writeHead(204).end();
      });
      return;
    }
    const isPaidSibling = protocol !== null && path.startsWith(paidSiblingBase + "/");
    const marketBase = isPaidSibling ? paidSiblingBase : mmBase;
    if (path === `${marketBase}/monitor`) {
      const redacted = { accountId: null, accountName: null, accountKind: "ExternalParticipant", user: null };
      return response.end(JSON.stringify({ ...marketMonitor,
        market: groupReview ? { ...marketMonitor.market, template: groupReview.family === "economic" ? "EconomicRelease" : "NaturalEarthquake" } : protocol ? { ...marketMonitor.market, template: "FootballMatch", id: isPaidSibling ? paidSiblingId : marketMonitor.market.id,
          status: isPaidSibling ? "settled" : "resolution_pending" } : marketMonitor.market,
        openOrders: scopedReader ? marketMonitor.openOrders!.map(order => ({ ...order, ...redacted })) : marketMonitor.openOrders,
        fills: scopedReader ? marketMonitor.fills.map(fill => ({ ...fill, maker: "Participant", taker: "Participant", makerActor: null, takerActor: null })) : marketMonitor.fills }));
    }
    if (scopedReader && path === "/api/admin/trading-fees") { response.writeHead(403).end(); return; }
    if (path.startsWith(marketBase + "/market-maker") || path === marketBase + "/football-protocol") monitorReads.push(path);
    if (groupReview && path === marketBase + "/group-review") {
      if (request.method === "GET") return response.end(JSON.stringify(groupReview));
      let body = "";
      request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        const { reason, actual, sourceUrl, incidentId } = JSON.parse(body);
        if (request.headers["x-csrf-token"] !== "mm-test-csrf" || (incidentId ?? null) !== groupReview!.incidentId) {
          response.writeHead(400).end(); return;
        }
        const facts = groupReview!.family === "economic" ? { Actual: actual, Previous: 5, Epsilon: 0.05, Winner: "Decrease" }
          : { ObservedMaximumMagnitude: 4, CalculatedMagnitude: 6, ObservedCount: 1, CalculatedCount: 5 };
        groupReview!.proposal = { id: "review", reason, sourceUrl: sourceUrl ?? "https://earthquake.usgs.gov/",
          proposedAt: new Date().toISOString(), proposedBy: reviewer, confirmedBy: null, confirmedAt: null, factsJson: JSON.stringify(facts) };
        response.end(JSON.stringify({ proposalId: "review" }));
      });
      return;
    }
    if (groupReview?.proposal && path === marketBase + "/group-review/review/confirm" && request.method === "POST") {
      if (reviewer === groupReview.proposal.proposedBy || request.headers["x-csrf-token"] !== "mm-test-csrf") { response.writeHead(409).end(); return; }
      groupReview.proposal.confirmedBy = reviewer;
      groupReview.proposal.confirmedAt = new Date().toISOString();
      groupReview.canPropose = false;
      response.writeHead(204).end(); return;
    }
    if (path === marketBase + "/football-protocol" && protocol) return response.end(JSON.stringify(protocol));
    if (protocol && path === "/api/admin/football-matches/" + protocol.matchId + "/protocol" && request.method === "POST") {
      let data = ""; request.on("data", chunk => { data += chunk; });
      request.on("end", () => {
        const { homeScore, awayScore, sourceUrl, incidentId } = JSON.parse(data);
        csrfHeader = request.headers["x-csrf-token"] as string;
        if ((incidentId ?? null) !== (protocol!.incidentId ?? null)) {
          response.writeHead(409).end();
          return;
        }
        protocol = { ...protocol!, homeScore, awayScore, sourceUrl, proposalId: "match-result", proposedBy: reviewer, confirmedBy: null };
        response.end(JSON.stringify({ proposalId: protocol.proposalId }));
      });
      return;
    }
    if (protocol && path === "/api/admin/football-matches/" + protocol.matchId + "/protocol/match-result/confirm" && request.method === "POST") {
      if (protocol.proposedBy === reviewer || request.headers["x-csrf-token"] !== "mm-test-csrf") { response.writeHead(409).end(); return; }
      protocol = { ...protocol, confirmedBy: reviewer, canPropose: false };
      response.writeHead(204).end(); return;
    }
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
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "wait" });
});

test("resume a saved event with a 100-character slug and publish its missing market", async ({ page }) => {
  let newEvents = 0;
  const submitted: { eventId: string; slug: string }[] = [];
  await page.route("**/api/admin/events", async route => { newEvents++; await route.fulfill({ json: { id: "duplicate" } }); });
  await page.route("**/api/admin/markets", async route => {
    submitted.push(route.request().postDataJSON());
    await route.fulfill({ json: { id: "saved-market" } });
  });
  await page.route("**/api/admin/markets/saved-market/lifecycle/schedule", route => route.fulfill({ json: { status: "Scheduled" } }));
  await page.goto(previewUrl + "/admin/events/" + emptyEventId);
  await page.getByRole("link", { name: "Продолжить создание рынков" }).click();
  await page.getByLabel("Вопрос рынка").fill("Will the indicator increase?");
  await page.getByRole("button", { name: "Продолжить", exact: true }).click();
  const date = (days: number) => new Date(Date.now() + days * 86400000).toISOString().slice(0, 16);
  await page.getByLabel("Открыть торги").fill(date(1));
  await page.getByLabel("Закрыть торги").fill(date(2));
  await page.getByLabel("Правила определения исхода").fill("Use the official value published for this period.");
  await page.getByLabel("Основной источник").fill("Official statistics");
  await page.getByLabel("URL источника").fill("https://example.org/statistics");
  await page.getByRole("button", { name: "Продолжить", exact: true }).click();
  await page.getByLabel("Причина публикации").fill("Rules and primary source verified.");
  await page.getByRole("button", { name: "Продолжить", exact: true }).click();
  await expect(page.getByRole("button", { name: "Опубликовано", exact: true })).toBeVisible();
  expect(newEvents).toBe(0);
  expect(submitted).toHaveLength(1);
  expect(submitted[0]).toMatchObject({ eventId: emptyEventId, slug: "event-" + emptyEventId + "-market-1" });
});

test("the brand market reader sees redacted identities and a single forbidden redirect", async ({ page }) => {
  scopedReader = true;
  protocol = { ...initialProtocol, reviewsPriorResult: true };
  await page.goto(previewUrl + "/admin/markets/" + marketMonitor.market.id);
  await expect(page.locator("#individual-orders").getByText("Участник", { exact: true }).first()).toBeVisible();
  await expect(page.locator(".fills-details-table").getByText("Участник", { exact: true }).first()).toBeVisible();
  await expect(page.locator("#individual-orders a[href*='/users/']")).toHaveCount(0);
  await expect(page.locator(".mm-panel")).toHaveCount(0);
  await expect(page.getByRole("region", { name: "Официальный протокол матча" })).toHaveCount(0);
  await expect(page.getByText("Открыть reconciliation JSON")).toHaveCount(0);
  expect(monitorReads).toEqual([]);
  await page.goto(previewUrl + "/admin/trading-fees");
  await expect(page).toHaveURL(previewUrl + "/admin/forbidden");
  await expect(page.getByRole("heading", { name: "Недостаточно прав" })).toBeVisible();
});

test("legacy brand images fall back in each admin asset editor and both theme previews", async ({ page }) => {
  const paths: string[] = [];
  page.on("request", request => paths.push(request.url()));
  await page.goto(previewUrl + "/admin/white-labels/" + whiteLabelCatalog.items[0].id);
  await expect(page.locator(".wl-asset__preview")).toHaveCount(3);
  await expect(page.locator(".wl-asset__preview img, .wl-preview img")).toHaveCount(0);
  expect(paths.filter(url => url.includes("legacy-assets.example.test") || url.endsWith("/api/legacy/image"))).toEqual([]);
});

test("global login access uses the account identifier and only the super admin can act", async ({ page }) => {
  await page.goto(previewUrl + "/admin/users");
  const details = page.getByRole("button", { name: "Подробнее", exact: true });
  const access = page.locator("details").filter({ has: page.getByText("Доступ к учётной записи на всех брендах", { exact: true }) });
  for (const [action, label] of [["block", "Заблокировать вход на всех брендах"], ["unblock", "Восстановить вход на всех брендах"]]) {
    await details.click();
    await access.locator("summary").click();
    await access.getByLabel("Причина").fill("Confirmed account request");
    page.once("dialog", dialog => dialog.accept());
    await access.getByRole("button", { name: label }).click();
    await expect(page.getByRole("dialog")).toHaveCount(0);
    await expect.poll(() => loginChanges.at(-1)).toMatchObject({ path: "/api/admin/accounts/fixture-login/" + action,
      reason: "Confirmed account request", csrf: "mm-test-csrf" });
    await page.reload();
  }
  scopedReader = true;
  await page.reload(); await details.click();
  await expect(access).toHaveCount(0);
  expect(loginChanges).toHaveLength(2);
});

test("switching the catalog brand discards late searches and writes to the selected brand", async ({ page }) => {
  const brands = ["a", "b"].map(id => ({ id, name: "Brand " + id.toUpperCase(), slug: id, status: "Active", isPlatform: false, deactivated: false }));
  await page.route("**/api/admin/white-label-selector", route => route.fulfill({ json: brands }));
  const writes: string[] = [];
  let searchStarted = false, secondStarted = false, changed = false;
  let releaseSearch!: () => void, releaseSecond!: () => void;
  const oldSearch = new Promise<void>(resolve => { releaseSearch = resolve; });
  const secondRead = new Promise<void>(resolve => { releaseSecond = resolve; });
  await page.route(/\/api\/admin\/whitelabels\/[^/]+\/catalog-access(?:[/?]|$)/, async route => {
    const { pathname, searchParams } = new URL(route.request().url());
    const id = pathname.split("/")[4];
    if (route.request().method() === "PUT") {
      writes.push(pathname);
      changed = true;
      return route.fulfill({ json: { allowedByPlatform: true, enabledByTenant: false } });
    }
    if (id === "a" && searchParams.get("q")) { searchStarted = true; await oldSearch; }
    if (id === "b") { secondStarted = true; await secondRead; }
    return route.fulfill({ json: { whiteLabelId: id, whiteLabelName: "Brand " + id.toUpperCase(), marketsEnabled: true,
      canManagePlatform: true, canManageTenant: true, categories: [{ id: id + "-category", slug: id, title: "Category " + id,
        isActive: true, allowedByPlatform: true, enabledByTenant: id === "a" || !changed }], events: [] } });
  });
  await page.goto(previewUrl + "/admin/trading-settings");
  await expect(page.getByText("Category a", { exact: true })).toBeVisible();
  const search = page.getByRole("textbox", { name: "Поиск события" });
  await search.fill("pending"); await search.press("Enter");
  await expect.poll(() => searchStarted).toBe(true);
  await page.getByRole("combobox", { name: "White Label", exact: true }).selectOption("b");
  await expect.poll(() => secondStarted).toBe(true);
  await expect(page.getByRole("checkbox", { name: "Показывать на сайте" })).toHaveCount(0);
  releaseSecond();
  const target = page.getByRole("row", { name: /Category b/ });
  await expect(target).toBeVisible();
  const delivered = page.waitForResponse(response => new URL(response.url()).searchParams.get("q") === "pending");
  releaseSearch(); await delivered;
  await expect(page.getByText("Category a", { exact: true })).toHaveCount(0);
  await target.getByRole("checkbox", { name: "Показывать на сайте" }).click();
  await expect(target.getByRole("checkbox", { name: "Показывать на сайте" })).not.toBeChecked();
  expect(writes).toEqual(["/api/admin/whitelabels/b/catalog-access/categories/b-category"]);
});

for (const family of ["economic", "earthquake"] as const) {
  test(`two administrators review the ${family} group from its market monitor`, async ({ page }) => {
    groupReview = { family, canPropose: true, incidentId: family === "economic" ? "accepted-dispute" : null, proposal: null };
    await page.goto(previewUrl + "/admin/markets/" + marketMonitor.market.id);
    const panel = page.getByRole("region", { name: "Пересмотр результата группы" });
    if (family === "economic") {
      await panel.getByLabel("Исправленное фактическое значение").fill("3.25");
      await panel.getByLabel("Ссылка на официальную публикацию").fill("https://official.example/release");
    }
    await panel.getByLabel("Основание пересмотра").fill("Verified published evidence");
    await panel.getByRole("button", { name: "Предложить пересмотр результата" }).click();
    await expect(panel).toContainText("Ожидает подтверждения другого администратора.");
    const confirm = panel.getByRole("button", { name: "Подтвердить решение группы" });
    await expect(confirm).toHaveCount(0);
    reviewer = "second-admin";
    await page.reload();
    await expect(panel).toContainText(family === "economic" ? "3.25" : "Максимальная магнитуда 4");
    await confirm.click();
    await expect(panel).toContainText("Решение подтверждено для всей группы.");
    expect(groupReview?.proposal?.confirmedBy).toBe("second-admin");
  });
}

test("the official 90-minute score is proposed and confirmed by different admins for all three markets", async ({ page }) => {
  protocol = { ...initialProtocol };
  await page.goto(previewUrl + "/admin/markets/" + marketMonitor.market.id);
  const panel = page.getByRole("region", { name: "Официальный протокол матча" });
  await expect(panel).toContainText("90 минут");
  await expect(panel).not.toContainText("положительную разницу");
  await panel.getByLabel("Home United").fill("1");
  await panel.getByLabel("Away City").fill("1");
  await panel.getByLabel("URL официального протокола").fill("https://example.test/official-match-report");
  await panel.getByRole("button", { name: "Предложить результат" }).click();
  await expect(panel).toContainText("Ожидает подтверждения другого администратора.");
  const confirm = panel.getByRole("button", { name: "Подтвердить результат трёх рынков" });
  await expect(confirm).toHaveCount(0);
  expect(protocol).toMatchObject({ homeScore: 1, awayScore: 1, proposedBy: "admin", sourceUrl: "https://example.test/official-match-report" });
  expect(csrfHeader).toBe("mm-test-csrf");
  reviewer = "second-admin";
  await page.reload();
  await expect(panel.getByRole("link", { name: "Открыть источник" })).toHaveAttribute("href", "https://example.test/official-match-report");
  await confirm.click();
  await expect(panel).toContainText("Протокол подтверждён для трёх рынков.");
  expect(protocol.confirmedBy).toBe("second-admin");
});

test("an administrator can revise a confirmed result under an open incident from a settled sibling", async ({ page }) => {
  await page.context().addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  protocol = { ...initialProtocol, reviewsPriorResult: true, canPropose: false };
  await page.goto(previewUrl + "/admin/markets/" + marketMonitor.market.id);
  const panel = page.getByRole("region", { name: "Official match report" });
  const propose = panel.getByRole("button", { name: "Propose result" });
  await expect(panel).toContainText("An official review of this match result is currently unavailable.");
  await expect(propose).toHaveCount(0);
  protocol.canPropose = true;
  await page.reload();
  await expect(panel).toContainText("a new five-minute challenge period for unpaid markets");
  await expect(propose).toBeVisible();
  const incidentId = "512f4816-f2c9-4dc7-82a8-8d78ca6aafbf";
  const previousProtocolId = "previous-protocol";
  protocol = { ...protocol, incidentId, previousProtocolId, proposalId: previousProtocolId, homeScore: 2, awayScore: 1,
    sourceUrl: "https://example.test/results/previous", proposedBy: "earlier-admin", confirmedBy: "earlier-reviewer" };
  await page.goto(previewUrl + "/admin/markets/" + paidSiblingId);
  await expect(panel).toContainText("Review for open incident " + incidentId);
  await expect(panel).toContainText("For settled markets, Treasury pays participants any additional amount owed.");
  await panel.getByLabel("Home United").fill("0");
  await panel.getByLabel("Away City").fill("0");
  await panel.getByLabel("Official match report URL").fill("https://example.test/results/regulation-time");
  await panel.getByRole("button", { name: "Propose a revised result" }).click();
  await expect(panel).toContainText("Awaiting confirmation by a different administrator.");
  reviewer = "second-admin";
  await page.goto(previewUrl + "/admin/markets/" + marketMonitor.market.id);
  const confirm = panel.getByRole("button", { name: "Confirm result for all three markets" });
  await page.route("**/football-matches/fixture-match/protocol/match-result/confirm", route => route.fulfill({
    status: 400, contentType: "application/problem+json",
    json: { title: "Command rejected", detail: "Treasury balance is insufficient for resolution compensation." },
  }), { times: 1 });
  await confirm.click();
  await expect(panel.getByRole("alert")).toHaveText("Treasury has insufficient funds for compensation");
  expect(protocol.confirmedBy).toBeNull();
  await confirm.click();
  await expect(panel).toContainText("The result has been confirmed for all three markets.");
  expect(protocol).toMatchObject({ homeScore: 0, awayScore: 0, incidentId, previousProtocolId, confirmedBy: "second-admin", canPropose: false });
  await page.goto(previewUrl + "/admin/markets/" + paidSiblingId);
  await expect(panel).toContainText("The result has been confirmed for all three markets.");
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

test("an operations-only dashboard links to Jobs and keeps restricted destinations as text", async ({ page }) => {
  operationsReader = true;
  await page.goto(previewUrl + "/admin");
  const verification = page.locator(".ops-metric").filter({ hasText: "Ожидают верификации" });
  await expect(verification).toBeVisible();
  await expect(verification).not.toHaveAttribute("href", /.+/);
  const resolution = page.locator(".queue-card").filter({ hasText: "Нужно проверить preview" });
  await expect(resolution).toBeVisible();
  await expect(resolution).not.toHaveAttribute("href", /.+/);
  await page.getByRole("link", { name: "Диагностика" }).click();
  await page.getByRole("link", { name: "Ожидает второй подписи" }).click();
  const queue = page.getByRole("region", { name: /Матчи в очереди протоколов/ });
  await expect(queue.getByText("Bayern Munich — Borussia Dortmund")).toBeVisible();
  await expect(queue.getByRole("link", { name: "Bayern Munich — Borussia Dortmund" })).toHaveCount(0);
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

test("a new MM category can be edited after polling while an unsaved limit is retained", async ({ page }) => {
  await page.goto(previewUrl + "/admin/market-making");
  await page.getByRole("button", { name: "Classic MM", exact: true }).click();
  const capital = page.getByLabel("Капитал MM", { exact: true });
  const original = await capital.inputValue();
  await capital.fill("350");
  snapshot.categories.push({ ...snapshot.categories[0], categoryId: "new-category", slug: "new", title: "New category" });
  await page.evaluate(() => document.dispatchEvent(new Event("visibilitychange")));
  const category = page.getByRole("checkbox", { name: "New category" });
  await expect(category).toBeChecked();
  await expect(capital).toHaveValue("350");
  await category.uncheck();
  await capital.fill(original);
  await expect(page.getByRole("button", { name: "Проверить и сохранить", exact: true })).toBeEnabled();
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
