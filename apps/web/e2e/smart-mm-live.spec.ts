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
let emptyBook = false;
let received: Record<string, unknown> | null = null;
let csrfHeader: string | undefined;

function market() {
  return {
    id: marketId, eventId: "event", slug: "smart-mm-test", title: "Smart MM test market",
    rules: "The test outcome resolves from recorded evidence.", template: "ManualBinary", status: "Open",
    opensAt: new Date(Date.now() - 3_600_000).toISOString(), closesAt: new Date(Date.now() + 3_600_000).toISOString(),
    tradingClosesAt: null, expectedResolutionAt: null, sourceProvider: null, sourceSymbol: null,
    sourceInterval: null, strikePrice: null, bookVersion: received ? 1 : 0,
    outcomes: [yesId, noId].map((id, index) => ({ outcomeId: id, slug: index ? "no" : "yes",
      title: index ? "No" : "Yes", sortOrder: index, initialProbabilityBps: 5000,
      bestBidAtoms: index || emptyBook ? null : 4000, bestAskAtoms: index || emptyBook ? null : 6000, lastPriceAtoms: null })),
    volumeAtoms: 0, traderCount: 2, liquidityAtoms: 560_000, recentTrades: [], resolution: null,
    tradingMode: "Automatic", minimumOrderAtoms: 100, maximumOrderAtoms: 10_000_000, priceTickAtoms: 100,
    tradingFees: { profileId: feeId, revision: 7, takerFeeRate: .02, makerFeeRate: .02,
      feeModel: "ExecutedNotional", tradingFeeRate: .02 },
    smartMmQuote: { yesOutcomeId: yesId, noOutcomeId: noId, yesMarginalPriceAtoms: yesPrice,
      noMarginalPriceAtoms: 10000 - yesPrice, updatedAt: new Date().toISOString() },
  };
}

function book() {
  return { marketId, bookVersion: received ? 1 : 0, recentTrades: [], outcomes: [
    { id: yesId, title: "Yes", bids: emptyBook ? [] : [{ priceAtoms: 4000, quantity: 50, participantQuantity: 50 }],
      asks: emptyBook ? [] : [{ priceAtoms: 6000, quantity: 60, participantQuantity: 60 }] },
    { id: noId, title: "No", bids: [], asks: [] },
  ] };
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const path = new URL(request.url ?? "/", apiUrl).pathname;
    if (path === `/api/markets/${marketId}`) return response.end(JSON.stringify(market()));
    if (path === `/api/markets/${marketId}/book`) return response.end(JSON.stringify(book()));
    if (path === "/api/catalog/categories") return response.end(JSON.stringify([{ id: "category", slug: "other", title: "Other" }]));
    if (path === "/api/catalog/events") return response.end(JSON.stringify([{ id: "event", categoryId: "category",
      slug: "smart-mm-test", title: "Smart MM test", description: null, imageUrl: null, startsAt: null,
      grouping: "None", seriesKey: null, marketCount: 1 }]));
    if (path === "/api/auth/me") return response.end(JSON.stringify({ id: "user", email: "qa@example.test", handle: "qa",
      displayName: "Test participant", role: "User", walletId: "wallet", availableAtoms: 20_000_000, reservedAtoms: 0 }));
    if (path === "/api/auth/csrf") return response.end(JSON.stringify({ token: "smart-test-csrf", header: "X-CSRF-TOKEN" }));
    if (path === "/api/orders/preview" && request.method === "POST") {
      let data = ""; request.on("data", chunk => { data += chunk; });
      request.on("end", () => {
        const input = JSON.parse(data);
        const filledQuantity = Math.min(input.quantity, 50);
        const grossAtoms = filledQuantity * Math.min(5400, input.limitPriceAtoms);
        response.end(JSON.stringify({ filledQuantity, grossAtoms, feeAtoms: Math.ceil(grossAtoms * .02) }));
      });
      return;
    }
    if (path === "/api/orders" && request.method === "POST") {
      let body = ""; request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        received = JSON.parse(body) as Record<string, unknown>;
        csrfHeader = request.headers["x-csrf-token"] as string | undefined;
        yesPrice = 5700;
        const quantity = Number(received.quantity);
        const filledQuantity = Math.min(quantity, 50);
        const priceAtoms = Math.min(5400, Number(received.limitPriceAtoms));
        const grossAtoms = filledQuantity * priceAtoms;
        response.end(JSON.stringify({ orderId: "order", status: filledQuantity === quantity ? "Filled" : "PartiallyFilled", filledQuantity,
          remainingQuantity: quantity - filledQuantity, selfTradePrevented: false, fills: [{ fillId: "fill", priceAtoms,
            quantity: filledQuantity, grossAtoms, feeAtoms: Math.ceil(grossAtoms * .02), appliedFeeRate: .02,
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

test.afterAll(async () => {
  preview?.kill();
  if (server) { server.closeAllConnections(); await new Promise<void>(resolve => server.close(() => resolve())); }
});

test.beforeEach(() => {
  yesPrice = 5200;
  emptyBook = false;
  received = null;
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
  await expect(amount("Order Value")).toHaveText("27 VUSD");
  await expect(amount("Trading Fee")).toHaveText("0.54 VUSD");
  await expect(amount("Total Cost")).toHaveText("27.54 VUSD");
  await ticket.getByRole("button", { name: "Place buy order", exact: true }).click();
  await expect.poll(() => received).toMatchObject({ marketId, outcomeId: yesId, side: "Buy",
    timeInForce: "GoodTillCancelled", limitPriceAtoms: 6000, quantity: 100,
    expectedFeeProfileId: feeId, expectedFeeProfileRevision: 7 });
  expect(csrfHeader).toBe("smart-test-csrf");
  await expect(ticket.getByRole("status").filter({ hasText: "50 contracts traded; 50 remain" })).toBeVisible();
  await expect(indicative).toContainText("Yes 0.57 VUSD · No 0.43 VUSD");
  await expect(asks).toHaveCount(1);
  await expect(asks.locator("strong")).toHaveText("0.60 VUSD");
});

test("quick BUY previews Smart liquidity with no resting asks", async ({ page, context }) => {
  emptyBook = true;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    const response = await route.fetch({ url: apiUrl + url.pathname + url.search });
    return route.fulfill({ response });
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  const ticket = page.locator(".ticket");
  await ticket.getByRole("button", { name: "Current price", exact: true }).click();
  await expect(page.locator(".book-side.asks .book-row")).toHaveCount(0);
  await expect(ticket.locator(".best-quote-card")).toContainText("Smart MM indicative price");
  const submit = ticket.getByRole("button", { name: "Buy at available price", exact: true });
  await expect(submit).toBeEnabled();
  await submit.click();
  await expect.poll(() => received?.timeInForce).toBe("ImmediateOrCancel");
});

test("a lost order response can be retried with its original ID after the estimate becomes unavailable", async ({ page, context }) => {
  const attempts: string[] = [];
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname === "/api/orders/preview" && attempts.length) {
      return route.fulfill({ status: 503, json: {} });
    }
    const response = await route.fetch({ url: apiUrl + url.pathname + url.search });
    if (url.pathname === "/api/orders" && request.method() === "POST") {
      attempts.push(request.postDataJSON().clientOrderId);
      if (attempts.length === 1) return route.abort("failed");
    }
    await route.fulfill({ response });
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  const ticket = page.locator(".ticket");
  const submit = ticket.getByRole("button", { name: "Place buy order", exact: true });
  await submit.click();
  await expect(ticket.getByText(/order status could not be confirmed/i)).toBeVisible();
  await page.evaluate(() => document.dispatchEvent(new Event("visibilitychange")));
  await expect(ticket.getByText("Could not complete the request. Try again.")).toBeVisible();
  await submit.click();
  await expect.poll(() => attempts.length).toBe(2);
  expect(attempts[0]).toBeTruthy();
  expect(attempts[1]).toBe(attempts[0]);
});
