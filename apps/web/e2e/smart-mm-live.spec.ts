import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { resolve } from "node:path";
import { expect, test, type Page, type WebSocketRoute } from "@playwright/test";

const apiUrl = "http://127.0.0.1:5591";
const previewUrl = "http://127.0.0.1:3221";
const marketId = "16161616-1616-4616-8616-161616161616";
const yesId = "17171717-1717-4717-8717-171717171717";
const noId = "18181818-1818-4818-8818-181818181818";
const feeId = "19191919-1919-4919-8919-191919191919";
const legacyBrandId = "bbaabbaa-3333-4333-8333-bbaabbaabbaa";
let server: Server;
let preview: ChildProcess;
let yesPrice = 5200;
let emptyBook = false;
let received: Record<string, unknown> | null = null;
let csrfHeader: string | undefined;
let tickSize = 100;
let cancelled = false;
let passwordChanged = false;
let cursorSeen = false;
let marketStatus = "Open";
let manualResult = false;
let catalogSize = 1;
let cutoffPassed = false;
let executionMode = "Automatic";
let bestAsk = 6000;
let availableAtoms = 20_000_000;
let feeRevision = 7;
const oldOrderId = "old-active-order";

function portfolioOrder(id: string, active: boolean) {
  return { id, marketId, marketSlug: "smart-mm-test", marketTitle: id === oldOrderId ? "Old active order" : "Portfolio fixture",
    outcomeId: yesId, outcomeTitle: "Yes", outcomeSortOrder: 0, side: "Buy", timeInForce: "GoodTillCancelled",
    source: "User", limitPriceAtoms: 5500, quantity: 1, filledQuantity: active ? 0 : 1, remainingQuantity: active ? 1 : 0,
    status: active ? "Open" : "Filled", createdAt: active ? "2026-07-01T00:00:00Z" : "2026-09-01T00:00:00Z", closedAt: active ? null : "2026-09-02T00:00:00Z" };
}

function market() {
  return {
    id: marketId, eventId: "event", slug: "smart-mm-test", title: "Smart MM test market",
    rules: "The test outcome resolves from recorded evidence.", template: "ManualBinary", status: marketStatus,
    opensAt: new Date(Date.now() - 3_600_000).toISOString(), closesAt: new Date(Date.now() + 3_600_000).toISOString(),
    tradingClosesAt: cutoffPassed ? new Date(Date.now() - 1000).toISOString() : null, expectedResolutionAt: null, sourceProvider: null, sourceSymbol: null,
    sourceInterval: null, strikePrice: null, bookVersion: received ? 1 : 0,
    outcomes: [yesId, noId].map((id, index) => ({ outcomeId: id, slug: index ? "no" : "yes",
      title: index ? "No" : "Yes", sortOrder: index, initialProbabilityBps: 5000,
      bestBidAtoms: index || emptyBook ? null : 4000, bestAskAtoms: index || emptyBook ? null : bestAsk, lastPriceAtoms: null })),
    volumeAtoms: 0, traderCount: 2, liquidityAtoms: 560_000, recentTrades: [], resolution: manualResult ? {
      id: "manual-review", revisionNumber: 1, method: "Manual", status: "Confirmed", winningOutcomeId: yesId,
      payouts: [{ outcomeId: yesId, payoutAtoms: 10000 }, { outcomeId: noId, payoutAtoms: 0 }],
      evidenceJson: JSON.stringify({ sourceName: "Official minutes", note: "The members voted unanimously." }),
      sourceUrl: null, proposedAt: new Date().toISOString(), confirmedAt: new Date().toISOString(),
      disputeStatus: "PendingReview", compensationAtoms: 0, compensatedAt: null,
    } : null,
    tradingMode: executionMode, minimumOrderAtoms: 100, maximumOrderAtoms: 10_000_000, priceTickAtoms: tickSize,
    tradingFees: { profileId: feeId, revision: feeRevision, takerFeeRate: .02, makerFeeRate: .02,
      feeModel: "ExecutedNotional", tradingFeeRate: .02 },
    smartMmQuote: executionMode === "Automatic" ? { yesOutcomeId: yesId, noOutcomeId: noId, yesMarginalPriceAtoms: yesPrice,
      noMarginalPriceAtoms: 10000 - yesPrice, updatedAt: new Date().toISOString() } : null,
  };
}

function book() {
  return { marketId, bookVersion: received ? 1 : 0, recentTrades: [], outcomes: [
    { id: yesId, title: "Yes", bids: emptyBook ? [] : [{ priceAtoms: 4000, quantity: 50, participantQuantity: 50 }],
      asks: emptyBook ? [] : [{ priceAtoms: bestAsk, quantity: 60, participantQuantity: 60 }] },
    { id: noId, title: "No", bids: [], asks: [] },
  ] };
}

test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const { pathname: path, searchParams } = new URL(request.url ?? "/", apiUrl);
    if (path === "/api/whitelabels/preview/" + legacyBrandId) return response.end(JSON.stringify({
      id: legacyBrandId, slug: "legacy-club", name: "Legacy Club", status: "Active", defaultLocale: "en", colorSchemes: [],
      logoUrl: "http://legacy-assets.example.test/logo.png", logoDarkUrl: "/api/legacy/image", faviconUrl: "ftp://legacy-assets.example.test/favicon.ico",
    }));
    if (path === `/api/markets/${marketId}`) return response.end(JSON.stringify(market()));
    if (path === "/api/markets") {
      const listed = market();
      if (catalogSize === 1) return response.end(JSON.stringify([listed]));
      const markets = Array.from({ length: catalogSize }, (_, i) => {
        const suffix = String(i).padStart(12, "0");
        return { ...listed, id: listed.id.slice(0, -12) + suffix, title: `Catalog fixture ${i + 1}`, slug: `fixture-${i + 1}`,
          outcomes: listed.outcomes.map((outcome, j) => ({ ...outcome, outcomeId: outcome.outcomeId.slice(0, -12) + suffix,
            title: j === 0 ? "Orange" : "Green", slug: j === 0 ? "orange" : "green" })) };
      });
      return response.end(JSON.stringify(markets));
    }
    if (path === "/api/home") return response.end(JSON.stringify({ categories: [], featuredMarkets: [] }));
    if (path === "/api/leaderboard") return response.end(JSON.stringify({
      season: { id: "fixture", title: "Fixture", startsAt: null, endsAt: null }, entries: [],
    }));
    if (path === `/api/markets/${marketId}/book`) return response.end(JSON.stringify(book()));
    if (path === "/api/catalog/categories") return response.end(JSON.stringify([{ id: "category", slug: "other", title: "Other" }]));
    if (path === "/api/catalog/events") return response.end(JSON.stringify([{ id: "event", categoryId: "category",
      slug: "smart-mm-test", title: "Smart MM test", description: null, imageUrl: null, startsAt: null,
      grouping: "None", seriesKey: null, marketCount: 1 }]));
    if (path === "/api/auth/me") return response.end(JSON.stringify({ id: "user", email: "qa@example.test", handle: "qa",
      displayName: "Test participant", role: "User", walletId: "wallet", availableAtoms: availableAtoms + (cancelled ? 5500 : 0), reservedAtoms: 0 }));
    if (path === "/api/auth/login" && request.method === "POST") return response.end("{}");
    if (path === "/api/auth/csrf") return response.end(JSON.stringify({ token: "smart-test-csrf", header: "X-CSRF-TOKEN" }));
    if (path === "/api/account/wallet") return response.end(JSON.stringify({ availableAtoms: availableAtoms + (cancelled ? 5500 : 0), reservedAtoms: cancelled ? 0 : 5500 }));
    if (["/api/account/portfolio", "/api/account/fills", "/api/account/ledger"].includes(path)) return response.end("[]");
    if (path === "/api/account/orders") {
      if (searchParams.get("activeOnly") !== "true") return response.end(JSON.stringify(Array.from({ length: 200 }, (_, i) => portfolioOrder("filled-" + i, false))));
      if (!searchParams.has("afterId")) return response.end(JSON.stringify(Array.from({ length: 200 }, (_, i) => portfolioOrder("active-" + i, true))));
      cursorSeen = searchParams.get("afterId") === "active-199";
      return response.end(JSON.stringify(cursorSeen && !cancelled ? [portfolioOrder(oldOrderId, true)] : []));
    }
    if (path === "/api/orders/" + oldOrderId && request.method === "DELETE") {
      cancelled = request.headers["x-csrf-token"] === "smart-test-csrf";
      return response.end(JSON.stringify({ orderId: oldOrderId, status: "Cancelled" }));
    }
    if (path === "/api/auth/password" && request.method === "POST") {
      let data = ""; request.on("data", chunk => { data += chunk; });
      request.on("end", () => {
        const input = JSON.parse(data);
        passwordChanged = request.headers["x-csrf-token"] === "smart-test-csrf" &&
          input.currentPassword === "Fixture#Current1" && input.newPassword === "Fixture#Changed2";
        response.writeHead(passwordChanged ? 204 : 400).end();
      });
      return;
    }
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
    cwd: resolve(__dirname, ".."), windowsHide: true, env: { ...process.env, INTERNAL_API_BASE_URL: `${apiUrl}/api`, WEB_MOCK_MODE: "false" },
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

test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "wait" });
});

test.beforeEach(() => {
  manualResult = false;
  catalogSize = 1;
  yesPrice = 5200;
  emptyBook = false;
  received = null;
  tickSize = 100; cancelled = false; passwordChanged = false; cursorSeen = false;
  marketStatus = "Open"; cutoffPassed = false; executionMode = "Automatic"; bestAsk = 6000; availableAtoms = 20_000_000;
  feeRevision = 7;
});

test("a participant can read a manual ruling without a source URL", async ({ page, context }) => {
  manualResult = true;
  marketStatus = "Resolving";
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.goto(previewUrl + "/markets/id/" + marketId);
  await expect(page.getByText("Official minutes", { exact: true })).toBeVisible();
  await expect(page.getByText("The members voted unanimously.", { exact: true })).toBeVisible();
  await expect(page.locator(".resolution-dispute-badge")).toBeVisible();
});

test("a fee revision conflict refreshes the ticket and self-trade prevention explains a cancelled remainder", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  const revisions: number[] = [];
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    if (url.pathname === "/api/orders/preview") {
      const revision = route.request().postDataJSON().expectedFeeProfileRevision;
      revisions.push(revision);
      if (revision === 7) {
        feeRevision = 8;
        return route.fulfill({ status: 409, contentType: "application/problem+json",
          body: JSON.stringify({ title: "Command rejected", status: 409, detail: "trading_fee_profile_changed" }) });
      }
    }
    if (url.pathname === "/api/orders" && route.request().method() === "POST") {
      received = route.request().postDataJSON();
      return route.fulfill({ json: { orderId: "own-remainder", status: "Cancelled", filledQuantity: 0,
        remainingQuantity: 0, selfTradePrevented: true, fills: [] } });
    }
    await route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  await expect.poll(() => revisions.includes(8)).toBe(true);
  await page.getByRole("button", { name: "Place buy order", exact: true }).click();
  await expect(page.locator(".ticket").getByText(/Self-trade prevention stopped execution/)).toBeVisible();
  expect(revisions).toContain(7);
  expect(received?.expectedFeeProfileRevision).toBe(8);
});

test("a brand with legacy image URLs uses its own name and initials in the page and metadata", async ({ page }) => {
  const paths: string[] = [];
  page.on("request", request => paths.push(request.url()));
  await page.goto(previewUrl + "/white-labels/" + legacyBrandId + "/about");
  const header = page.getByRole("banner");
  await expect(header.locator(".brand-mark-initials")).toHaveText("LC");
  await expect(header.locator("img.brand-mark")).toHaveCount(0);
  await expect(page.locator('meta[property="og:site_name"]')).toHaveAttribute("content", "Legacy Club");
  expect(await page.locator('link[rel*="icon"]').evaluateAll(elements => elements.map(element => element.getAttribute("href"))))
    .not.toContain("ftp://legacy-assets.example.test/favicon.ico");
  expect(paths.filter(url => url.includes("legacy-assets.example.test") || url.endsWith("/api/legacy/image"))).toEqual([]);
});

const separator = String.fromCharCode(30);

async function trackSockets(page: Page) {
  const socketScopes: (string | null)[] = [];
  const handshakeScopes: (string | null)[] = [];
  const sockets = new Set<WebSocketRoute>();
  let marketSocket: WebSocketRoute | undefined;
  await page.route("**/hubs/market/negotiate*", route => {
    handshakeScopes.push(new URL(route.request().url()).searchParams.get("whiteLabel"));
    const id = String(handshakeScopes.length);
    return route.fulfill({ json: { negotiateVersion: 1, connectionId: id, connectionToken: id,
      availableTransports: [{ transport: "WebSockets", transferFormats: ["Text", "Binary"] }] } });
  });
  await page.routeWebSocket(/\/hubs\/market(?:\?|$)/, socket => {
    socket.onClose(() => { sockets.delete(socket); });
    socket.onMessage(data => {
      for (const frame of data.toString().split(separator).filter(Boolean)) {
        const message = JSON.parse(frame);
        if (message.protocol) {
          sockets.add(socket);
          socketScopes.push(new URL(socket.url()).searchParams.get("whiteLabel"));
          socket.send("{}" + separator);
        }
        else if (message.type === 1 && message.invocationId) {
          if (message.target.toLowerCase() === "joinmarket") marketSocket = socket;
          socket.send(JSON.stringify({ type: 3, invocationId: message.invocationId }) + separator);
        }
      }
    });
  });
  return { sockets, socketScopes, handshakeScopes, get marketSocket() { return marketSocket; } };
}

function broadcast(socket: WebSocketRoute, target: string, type: string, sequence: number) {
  socket.send(JSON.stringify({ type: 1, target, arguments: [{ sequence, type, payload: { marketId }, occurredAt: new Date().toISOString() }] }) + separator);
}

test("continuous book and wallet updates remain visible and a suspended P2P market can reopen", async ({ page, context }) => {
  executionMode = "P2POnly";
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  let bookReads = 0, sessionReads = 0;
  const bookScopes: (string | undefined)[] = [];
  const hub = await trackSockets(page);
  const { socketScopes, handshakeScopes, sockets } = hub;
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    if (url.pathname.endsWith("/book")) { bookReads++; bookScopes.push(route.request().headers()["x-premarex-white-label"]); }
    if (url.pathname === "/api/auth/me") sessionReads++;
    await route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(previewUrl + "/white-labels/" + legacyBrandId + "/markets/id/" + marketId);
  await expect.poll(() => !!hub.marketSocket && sockets.size >= 2 && bookReads > 0).toBe(true);
  const marketSocket = hub.marketSocket!;
  expect(new Set(bookScopes)).toEqual(new Set([legacyBrandId]));
  expect(new Set(handshakeScopes)).toEqual(new Set([legacyBrandId]));
  expect(new Set(socketScopes)).toEqual(new Set([legacyBrandId]));
  const baselineBook = bookReads, baselineSession = sessionReads;
  bestAsk = 6100; availableAtoms = 19_000_000;
  let sequence = 500;
  const stream = setInterval(() => {
    ++sequence;
    for (const socket of sockets) broadcast(socket, socket === marketSocket ? "marketEvent" : "privateEvent", socket === marketSocket ? "market.book-changed" : "wallet.changed", sequence);
  }, 30);
  try {
    await expect.poll(() => bookReads - baselineBook).toBeGreaterThanOrEqual(2);
    await expect.poll(() => sessionReads - baselineSession).toBeGreaterThanOrEqual(2);
    await expect(page.locator(".book-side.asks .book-row strong").first()).toHaveText("0.61 VUSD");
    await expect(page.locator(".balance-pill")).toContainText("1,900 VUSD");
  } finally { clearInterval(stream); }
  marketStatus = "Suspended";
  broadcast(marketSocket!, "marketEvent", "market.lifecycle-changed", ++sequence);
  await expect(page.locator(".ticket-unavailable")).toBeVisible();
  marketStatus = "Open";
  broadcast(marketSocket!, "marketEvent", "market.lifecycle-changed", 100);
  await expect(page.locator(".ticket-unavailable")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Buy at available price", exact: true })).toBeEnabled();
  await page.goto(previewUrl + "/markets/id/" + marketId);
  await expect.poll(() => bookScopes.includes("platform") && handshakeScopes.includes("platform") && socketScopes.includes("platform")).toBe(true);
});

test("Automatic Limit finishes slow previews while realtime keeps updating the book", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  const hub = await trackSockets(page);
  let completed = 0;
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    const isPreview = url.pathname === "/api/orders/preview";
    if (isPreview) await new Promise(resolve => setTimeout(resolve, 400));
    const response = await route.fetch({ url: apiUrl + url.pathname + url.search });
    await route.fulfill({ response });
    if (isPreview && route.request().postDataJSON().limitPriceAtoms === 6100) completed++;
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  await expect.poll(() => !!hub.marketSocket).toBe(true);
  let sequence = 100;
  const stream = setInterval(() => broadcast(hub.marketSocket!, "marketEvent", "market.book-changed", ++sequence), 30);
  try {
    await page.getByRole("textbox", { name: "Limit price", exact: true }).fill("0.61");
    await expect.poll(() => completed).toBeGreaterThanOrEqual(2);
    await page.getByRole("button", { name: "Place buy order", exact: true }).click();
    await expect.poll(() => received?.limitPriceAtoms).toBe(6100);
  } finally {
    clearInterval(stream);
    await page.unrouteAll({ behavior: "wait" });
  }
});

test("the portfolio can cancel an old active remainder and keeps the participant's tab and draft", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  const hub = await trackSockets(page);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    await route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(previewUrl + "/portfolio");
  await page.getByLabel("Public name").fill("Unsaved public name");
  const orders = page.getByRole("tab", { name: /^Orders/ });
  await orders.click();
  expect(cursorSeen).toBe(true);
  const old = page.getByRole("row", { name: /Old active order/ });
  await old.getByRole("button", { name: "Cancel remainder" }).click();
  await expect.poll(() => cancelled).toBe(true);
  await expect(old).toHaveCount(0);
  await expect(orders).toHaveAttribute("aria-selected", "true");
  await expect(page.getByLabel("Public name")).toHaveValue("Unsaved public name");
  await expect(page.getByRole("button", { name: /unfilled remainder of the .*Old active order.* was cancelled/i })).toBeVisible();
  await expect(page.locator(".balance-pill")).toContainText("2,000.55");
  await expect.poll(() => hub.sockets.size).toBe(2);
  const previous = new Set(hub.sockets);
  await page.locator("summary").filter({ hasText: "Change password" }).click();
  await page.getByLabel("Current password").fill("Fixture#Current1");
  await page.getByLabel("New password", { exact: true }).fill("Fixture#Changed2");
  await page.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByText("Your password has been changed.")).toBeVisible();
  expect(passwordChanged).toBe(true);
  await expect.poll(() => [...hub.sockets].filter(socket => !previous.has(socket)).length).toBe(2);
  availableAtoms = 18_000_000;
  for (const socket of hub.sockets) {
    if (!previous.has(socket)) broadcast(socket, "privateEvent", "wallet.changed", 1);
  }
  await expect(page.locator(".balance-pill")).toContainText("1,800.55");
  await expect(page.locator(".balance-card .balance-line strong").first()).toContainText("1,800.55");
});

test("editing a limit price keeps partial input and sends the exact configured tick", async ({ page, context }) => {
  tickSize = 25;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    await route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  const price = page.getByRole("textbox", { name: "Limit price", exact: true });
  await price.fill("0.5025");
  await price.press("End"); await price.press("Backspace");
  await expect(price).toHaveValue("0.502");
  await price.press("5");
  await page.getByRole("textbox", { name: "Contracts", exact: true }).fill("10");
  await page.getByRole("button", { name: "Place buy order", exact: true }).click();
  await expect.poll(() => received?.limitPriceAtoms).toBe(5025);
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

test("discovery quotes the book and opens an empty participant market in limit mode", async ({ page, context }) => {
  executionMode = "P2POnly";
  bestAsk = 6137;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.goto(previewUrl);
  const yesLink = page.locator(".market-grid .event-bet-yes");
  await expect(yesLink).toHaveAccessibleName(/Buy.*0\.6137 VUSD/);
  emptyBook = true;
  await page.reload();
  await expect(yesLink).toHaveAccessibleName(/Place limit order/);
  await expect(yesLink).toContainText("Limit");
  await yesLink.click();
  await expect(page.getByRole("button", { name: "Limit", exact: true })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByRole("button", { name: "Place buy order", exact: true })).toBeEnabled();
});

test("discovery searches beyond the first page and distinguishes custom outcomes from their order prices", async ({ page, context }) => {
  catalogSize = 105;
  bestAsk = 6137;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.goto(previewUrl);
  const cards = page.locator(".market-grid .market-card");
  await expect(cards).toHaveCount(100);
  const search = page.getByRole("searchbox", { name: "Find a market" });
  await search.fill("Catalog fixture 105");
  await expect(cards).toHaveCount(1);
  await expect(cards.getByRole("link", { name: /Orange.*Buy 0\.6137 VUSD/ })).toBeVisible();
  await expect(cards.getByRole("link", { name: /Green.*Place limit order/ })).toBeVisible();
  await search.fill("");
  await page.getByRole("button", { name: "Show more" }).click();
  await expect(cards).toHaveCount(105);
});

test("a partial participant book estimates zero fills for a fill-or-kill order", async ({ page, context }) => {
  executionMode = "P2POnly";
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.goto(`${previewUrl}/markets/id/${marketId}`);
  await page.getByRole("button", { name: "Limit", exact: true }).click();
  await page.getByLabel("Limit price", { exact: true }).fill("0.60");
  await page.getByLabel("Contracts", { exact: true }).fill("70");
  await page.getByLabel("Order time in force").selectOption("FOK");
  const summary = page.locator(".ticket-summary");
  await expect(summary).toContainText("0 of 70");
  await page.getByLabel("Order time in force").selectOption("IOC");
  await expect(summary).toContainText("60 of 70");
});

test("an unfilled Automatic GTC discloses a loss even if its outcome wins", async ({ page, context }) => {
  emptyBook = true;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    if (url.pathname === "/api/orders/preview") return route.fulfill({ json: { filledQuantity: 0, grossAtoms: 0, feeAtoms: 0 } });
    return route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(`${previewUrl}/markets/id/${marketId}`);
  await page.getByLabel("Limit price", { exact: true }).fill("0.99");
  await page.getByLabel("Contracts", { exact: true }).fill("1");
  const summary = page.locator(".ticket-summary");
  const amount = (label: string) => summary.locator("div").filter({ has: page.getByText(label, { exact: true }) }).locator("strong");
  await expect(amount("Maximum reserve including fee")).toHaveText("1.0098 VUSD");
  await expect(amount("Potential Payout")).toHaveText("1 VUSD");
  await expect(amount("Potential Profit including fees")).toHaveText("-0.0098 VUSD");
  await expect(page.getByRole("alert").filter({ hasText: "costs exceed the payout" })).toBeVisible();
});

for (const auth of ["password", "Google"]) test(`${auth} sign-in returns to the chosen outcome on its brand`, async ({ page, context }) => {
  let signedIn = false;
  const base = "/white-labels/" + legacyBrandId;
  const target = `${base}/markets/id/${marketId}?outcome=${noId}`;
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    if (url.pathname === "/api/auth/google/start") {
      expect(url.searchParams.get("returnUrl")).toBe(target);
      expect(url.searchParams.get("whiteLabel")).toBe(legacyBrandId);
      signedIn = true;
      return route.fulfill({ status: 302, headers: { Location: target } });
    }
    if (url.pathname === "/api/auth/login") signedIn = true;
    if (!signedIn && ["/api/auth/me", "/api/orders/preview"].includes(url.pathname)) return route.fulfill({ status: 401, json: {} });
    return route.fulfill({ response: await route.fetch({ url: apiUrl + url.pathname + url.search }) });
  });
  await page.goto(previewUrl + base + "/markets/id/" + marketId);
  await page.getByRole("group", { name: "Choose an outcome" }).getByRole("button", { name: /No/ }).click();
  await page.getByRole("link", { name: "Sign in for an order estimate." }).click();
  expect(new URL(page.url()).searchParams.get("returnUrl")).toBe(target);
  if (auth === "Google") {
    await page.getByRole("checkbox").check();
    await page.locator(".auth-google-button").click();
  } else {
    await page.locator('input[name="email"]').fill("qa@example.test");
    await page.locator('input[name="password"]').fill("Fixture#Current1");
    await page.locator("button.auth-submit").click();
  }
  await expect(page).toHaveURL(previewUrl + target);
  await expect(page.getByRole("group", { name: "Choose an outcome" }).getByRole("button", { name: /No/ })).toHaveAttribute("aria-pressed", "true");
});

for (const [ticketMode, mode, transition] of [
  ["Quick", "Automatic", "open"], ["Quick", "P2POnly", "open"], ["Limit", "Automatic", "open"],
  ["Limit", "P2POnly", "cutoff"], ["Limit", "Automatic", "suspend"],
]) test(`lost ${ticketMode} ${mode} response preserves the original command after reload (${transition})`, async ({ page, context }) => {
  executionMode = mode;
  const attempts: Record<string, unknown>[] = [];
  await context.addCookies([{ name: "premarex_locale", value: "en", url: previewUrl }]);
  await page.route("**/api/**", async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname === "/api/orders/preview" && attempts.length) {
      return route.fulfill({ status: 503, json: {} });
    }
    const response = await route.fetch({ url: apiUrl + url.pathname + url.search });
    if (url.pathname === "/api/orders" && request.method() === "POST") {
      attempts.push(request.postDataJSON());
      if (attempts.length === 1) {
        bestAsk = 7800;
        feeRevision++;
        return route.abort("failed");
      }
    }
    await route.fulfill({ response });
  });
  await page.goto(previewUrl + "/markets/id/" + marketId);
  const ticket = page.locator(".ticket");
  if (ticketMode === "Quick") await ticket.getByRole("button", { name: "Current price", exact: true }).click();
  else await ticket.getByRole("button", { name: "Limit", exact: true }).click();
  const submit = ticket.getByRole("button", { name: ticketMode === "Quick" ? "Buy at available price" : "Place buy order", exact: true });
  await submit.click();
  await expect(ticket.getByText(/order status could not be confirmed/i)).toBeVisible();
  if (transition === "cutoff") cutoffPassed = true;
  if (transition === "suspend") marketStatus = "Suspended";
  await page.reload();
  await expect(page.locator(".book-side.asks .book-row strong").first()).toHaveText("0.78 VUSD");
  await expect(submit).toHaveCount(0);
  await ticket.getByRole("button", { name: "Retry original order" }).click();
  await expect.poll(() => attempts.length).toBe(2);
  expect(attempts[0].clientOrderId).toBeTruthy();
  expect(attempts[0].expectedFeeProfileRevision).toBe(7);
  expect(attempts[1]).toEqual(attempts[0]);
  await expect(ticket.getByText(/Trade confirmed:|contracts traded;/)).toBeVisible();
  if (transition !== "open") await expect(ticket.getByRole("button", { name: "Place buy order", exact: true })).toHaveCount(0);
});
