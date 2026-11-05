import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { expect, test } from "@playwright/test";

const apiUrl = "http://127.0.0.1:5591";
const previewUrl = "http://127.0.0.1:3221";
const marketId = "16161616-1616-4616-8616-161616161616";
const yesId = "17171717-1717-4717-8717-171717171717";
const noId = "18181818-1818-4818-8818-181818181818";
const feeId = "19191919-1919-4919-8919-191919191919";
let server: Server;
let preview: ChildProcess;
let yesPrice = 5200;
let received: Record<string, unknown> | null = null;
let csrfHeader: string | undefined;
let referenceScenario: "future" | "forex" | null = null;
let referenceNow = 0;

test.beforeEach(() => { referenceScenario = null; });

function market() {
  return {
    id: marketId, eventId: "event", slug: "smart-mm-test", title: "Smart MM test market",
    rules: "The test outcome resolves from recorded evidence.", template: "ManualBinary", status: "Open",
    opensAt: new Date(Date.now() - 3_600_000).toISOString(), closesAt: new Date(Date.now() + 3_600_000).toISOString(),
    tradingClosesAt: null, expectedResolutionAt: null, sourceProvider: null, sourceSymbol: null,
    sourceInterval: null, strikePrice: null, bookVersion: received ? 1 : 0,
    outcomes: [yesId, noId].map((id, index) => ({ outcomeId: id, slug: index ? "no" : "yes",
      title: index ? "No" : "Yes", sortOrder: index, initialProbabilityBps: 5000,
      bestBidAtoms: index ? null : 4000, bestAskAtoms: index ? null : 6000, lastPriceAtoms: null })),
    volumeAtoms: 0, traderCount: 2, liquidityAtoms: 560_000, recentTrades: [], resolution: null,
    tradingMode: "Automatic", minimumOrderAtoms: 100, maximumOrderAtoms: 10_000_000, priceTickAtoms: 100,
    tradingFees: { profileId: feeId, revision: 7, takerFeeRate: .02, makerFeeRate: .02,
      feeModel: "ExecutedNotional", tradingFeeRate: .02 },
    smartMmQuote: { yesOutcomeId: yesId, noOutcomeId: noId, yesMarginalPriceAtoms: yesPrice,
      noMarginalPriceAtoms: 10000 - yesPrice, updatedAt: new Date().toISOString() },
    ...(referenceScenario ? {
      template: "PriceDirection", status: referenceScenario === "future" ? "Scheduled" : "Open",
      sourceProvider: referenceScenario === "future" ? "binance" : "twelvedata",
      sourceSymbol: referenceScenario === "future" ? "BTC-USDT" : "EUR-USD", sourceInterval: "1h",
      strikePrice: referenceScenario === "future" ? 118_500 : 1.1,
      opensAt: new Date(referenceScenario === "future" ? referenceNow + 60_000 : referenceNow - 600_000).toISOString(),
      closesAt: new Date(referenceNow + 3_660_000).toISOString(),
      tradingClosesAt: new Date(referenceNow + 2_520_000).toISOString(),
    } : {}),
  };
}

function book() {
  return { marketId, bookVersion: received ? 1 : 0, recentTrades: [], outcomes: [
    { id: yesId, title: "Yes", bids: [{ priceAtoms: 4000, quantity: 50, participantQuantity: 50 }],
      asks: [{ priceAtoms: 6000, quantity: 60, participantQuantity: 60 }] },
    { id: noId, title: "No", bids: [], asks: [] },
  ] };
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const path = new URL(request.url ?? "/", apiUrl).pathname;
    if (path === `/api/markets/${marketId}`) return response.end(JSON.stringify(market()));
    if (path === `/api/markets/${marketId}/book`) return response.end(JSON.stringify(book()));
    if (path === "/api/markets") return response.end(JSON.stringify([market()]));
    if (path === "/api/home") return response.end(JSON.stringify({
      categories: [{ id: "category", slug: "other", title: "Other" }], featuredMarkets: [market()],
    }));
    if (path === "/api/leaderboard") return response.end(JSON.stringify({
      season: { id: "season", title: "Test season", startsAt: new Date().toISOString(), endsAt: null }, entries: [],
    }));
    if (path === "/api/catalog/categories") return response.end(JSON.stringify([{ id: "category", slug: "other", title: "Other" }]));
    if (path === "/api/catalog/events") return response.end(JSON.stringify([{ id: "event", categoryId: "category",
      slug: "smart-mm-test", title: "Smart MM test", description: null, imageUrl: null, startsAt: null,
      grouping: "None", seriesKey: null, marketCount: 1 }]));
    if (path === "/api/auth/me") return response.end(JSON.stringify({ id: "user", email: "qa@example.test", handle: "qa",
      displayName: "Test participant", role: "User", walletId: "wallet", availableAtoms: 20_000_000, reservedAtoms: 0 }));
    if (path === "/api/auth/csrf") return response.end(JSON.stringify({ token: "smart-test-csrf", header: "X-CSRF-TOKEN" }));
    if (path === "/api/orders" && request.method === "POST") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        received = JSON.parse(body) as Record<string, unknown>;
        csrfHeader = request.headers["x-csrf-token"] as string | undefined;
        yesPrice = 5700;
        response.end(JSON.stringify({ orderId: "order", status: "PartiallyFilled", filledQuantity: 50,
          remainingQuantity: 50, selfTradePrevented: false, fills: [{ fillId: "fill", priceAtoms: 5400,
            quantity: 50, grossAtoms: 270_000, feeAtoms: 5400, appliedFeeRate: .02,
            feeProfileId: feeId, feeProfileRevision: 7 }] }));
      });
      return;
    }
    response.statusCode = 404; response.end("{}");
  });
  await new Promise<void>((resolve) => server.listen(5591, "127.0.0.1", resolve));
  preview = spawn(process.execPath, [require.resolve("next/dist/bin/next"), "start", "--hostname", "127.0.0.1", "--port", "3221"], {
    windowsHide: true, env: { ...process.env, INTERNAL_API_BASE_URL: `${apiUrl}/api`, WEB_MOCK_MODE: "false" },
    stdio: ["ignore", "pipe", "pipe"],
  });
  await new Promise<void>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("Smart MM preview did not start")), 20_000);
    preview.stdout?.on("data", data => { if (data.toString().includes("Ready")) { clearTimeout(timer); resolve(); } });
    preview.on("error", error => { clearTimeout(timer); reject(error); });
    preview.on("exit", code => { clearTimeout(timer); reject(new Error(`Smart MM preview exited: ${code}`)); });
  });
});

test("a future discovery card starts and stops its feed without catalogue navigation", async ({ page, context }) => {
  referenceScenario = "future";
  referenceNow = Date.now();
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.clock.install({ time: referenceNow });
  let requests = 0;
  await page.route("https://data-api.binance.vision/api/v3/klines**", async (route) => {
    requests++;
    const minute = Math.floor(await page.evaluate(() => Date.now()) / 60_000) * 60_000;
    const rows = Array.from({ length: 61 }, (_, index) => {
      const at = minute - (60 - index) * 60_000;
      return [at, "118600", "118600", "118600", "118600", "1", at + 59_999];
    });
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(rows) });
  });
  await page.routeWebSocket(/data-stream\.binance\.vision/, () => undefined);
  await page.goto(previewUrl);
  const card = page.locator(".market-grid > article").first();
  await expect(card.locator(".hourly-window")).toHaveClass(/is-scheduled/);
  await expect(card.locator(".reference-mini")).toHaveCount(0);
  expect(requests).toBe(0);
  // The catalogue's Scheduled status stays unchanged throughout this test.
  await page.clock.setSystemTime(referenceNow + 120_000);
  await page.clock.runFor(5_000);
  await expect(card.locator(".reference-mini-head")).toContainText("118,600");
  expect(requests).toBe(1);
  await page.clock.setSystemTime(referenceNow + 3_660_000);
  await page.clock.runFor(5_000);
  await expect(card.locator(".reference-mini")).toHaveCount(0);
  expect(requests).toBe(1);
});

test("Forex discovery recovers empty history through REST and plots completed closes at their end", async ({ page, context }) => {
  referenceScenario = "forex";
  // An aligned instant keeps the backend's 15-minute snapshot validation deterministic.
  referenceNow = Math.floor(Date.now() / 900_000) * 900_000 + 300_000;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.clock.install({ time: referenceNow });
  await page.route("**/hubs/**", (route) => route.fulfill({ status: 503, body: "offline" }));
  let requests = 0;
  await page.route("**/api/markets/*/reference-history?**", async (route) => {
    const candleStart = Math.floor(referenceNow / 900_000) * 900_000 - 900_000;
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify({
      marketId, provider: "twelvedata", symbol: "EUR-USD", interval: "15m", asOf: new Date(referenceNow).toISOString(),
      points: ++requests === 1 ? [] : [{ at: new Date(candleStart).toISOString(), open: 1.1, high: 1.102, low: 1.1, close: 1.101, volume: null }],
      ticks: [],
    }) });
  });
  await page.goto(previewUrl);
  const card = page.locator(".market-grid > article").first();
  await expect(card.locator(".reference-mini-note")).toContainText("unavailable");
  expect(requests).toBe(1);
  await page.clock.runFor(30_000);
  await expect(card.locator(".reference-mini-head")).toContainText("1.101");
  await expect(card.locator(".reference-mini-foot")).toContainText("data is stale");
  await expect(card.locator("[aria-busy=true]")).toHaveCount(0);
  await expect(card.locator(".reference-mini svg")).toHaveCount(0);
  expect(requests).toBe(2);
});

test.afterAll(async () => {
  preview?.kill();
  if (server) { server.closeAllConnections(); await new Promise<void>(resolve => server.close(() => resolve())); }
});

test("Automatic shows separate indicative prices and refreshes them after an order above the Classic limit", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    const response = await route.fetch({ url: `${apiUrl}${url.pathname}${url.search}` });
    await route.fulfill({ response });
  });
  await page.goto(`${previewUrl}/markets/id/${marketId}`);
  const ticket = page.locator(".ticket");
  const indicative = ticket.locator(".ticket-order-warning").filter({ hasText: "Smart MM indicative prices" });
  await expect(indicative).toContainText("Yes 0.52 VUSD · No 0.48 VUSD");
  await expect(indicative).toContainText("not a guaranteed trade price");
  const asks = page.locator(".book-side.asks .book-row");
  await expect(asks).toHaveCount(1);
  await expect(asks.locator("strong")).toHaveText("0.60 VUSD");
  await expect(asks).not.toContainText("0.52");
  await expect(ticket.getByRole("textbox", { name: "Limit price", exact: true })).toBeVisible();
  await ticket.getByRole("textbox", { name: "Limit price", exact: true }).fill("0.60");
  await ticket.getByRole("textbox", { name: "Contracts", exact: true }).fill("100");
  const amount = (label: string) => ticket.locator(".ticket-summary > div")
    .filter({ has: page.getByText(label, { exact: true }) }).locator("strong");
  await expect(amount("Order Value")).toHaveText("60 VUSD");
  await expect(amount("Trading Fee")).toHaveText("1.2 VUSD");
  await expect(amount("Total Cost")).toHaveText("61.2 VUSD");
  await ticket.getByRole("button", { name: "Place buy order", exact: true }).click();
  await expect.poll(() => received).toMatchObject({ marketId, outcomeId: yesId, side: "Buy",
    timeInForce: "GoodTillCancelled", limitPriceAtoms: 6000, quantity: 100,
    expectedFeeProfileId: feeId, expectedFeeProfileRevision: 7 });
  expect(csrfHeader).toBe("smart-test-csrf");
  await expect(ticket.getByRole("status")).toContainText("50 contracts traded; 50 remain");
  await expect(indicative).toContainText("Yes 0.57 VUSD · No 0.43 VUSD");
  await expect(asks).toHaveCount(1);
  await expect(asks.locator("strong")).toHaveText("0.60 VUSD");
});
