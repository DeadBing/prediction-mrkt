import { expect, test } from "@playwright/test";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

const brandPath = "/white-labels/8f14e45f-ceea-467a-9b3e-1f6e4c2a0001";

for (const locale of ["ru", "en"] as const) {
  for (const theme of ["dark", "light"] as const) {
    for (const width of [320, 390, 1440]) {
      test(`public explanations remain readable without clipped panels: ${locale}, ${theme}, ${width}px`, async ({ page, context }) => {
        await context.addCookies([
          { name: "premarex_locale", value: locale, url: "http://127.0.0.1:3217" },
          { name: "premarex_theme", value: theme, url: "http://127.0.0.1:3217" },
        ]);
        await page.setViewportSize({ width, height: 1000 });

        for (const path of ["/", "/markets/id/m-natural-eq-jp-count", "/login", brandPath]) {
          await page.goto(path);
          await expect(page.locator("main")).toBeVisible();
          const findings = await page.evaluate(() => {
            const visible = (element: Element) => {
              const rect = element.getBoundingClientRect();
              return rect.width > 0 && rect.height > 0;
            };
            const explanations = Array.from(document.querySelectorAll(
              ".home-hero-stats dt, .onboarding-hint li, .hourly-window-legend, .event-facts span, .period-progress, .market-contract-summary small, .ticket-order-warning, .ticket-limit-warning, .field-help, .auth-form label, .checkbox-label p, .auth-google-disclosure",
            )).filter(visible);
            const panels = Array.from(document.querySelectorAll(
              ".market-card, .event-outcome-row, .market-card-footer, .market-meta-strip, .ticket, .market-contract-summary, .auth-card, .home-hero-stats, .discovery-toolbar, .hourly-window, .football-picks",
            )).filter(visible);
            return {
              explanationCount: explanations.length,
              undersized: explanations.filter((element) => parseFloat(getComputedStyle(element).fontSize) < 12)
                .map((element) => element.textContent?.slice(0, 100)),
              clipped: panels.filter((element) => element.scrollWidth > element.clientWidth + 1)
                .map((element) => element.className),
              documentOverflows: document.documentElement.scrollWidth > innerWidth,
            };
          });
          expect(findings.explanationCount, path).toBeGreaterThan(0);
          expect(findings.undersized, path).toEqual([]);
          expect(findings.clipped, path).toEqual([]);
          expect(findings.documentOverflows, path).toBe(false);
        }
      });
    }
  }
}

test("keyboard navigation reaches the content and mobile filters remain usable", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/");
  await page.keyboard.press("Tab");
  const skip = page.getByRole("link", { name: "Перейти к содержанию", exact: true });
  await expect(skip).toBeFocused();
  await expect(skip).toBeInViewport();
  await page.keyboard.press("Enter");
  // Categories, search and sort sit above the grid on every width; there is no hidden filter drawer to open.
  const categories = page.getByRole("navigation", { name: "Разделы рынков" });
  await expect(categories).toBeVisible();
  // The chip row scrolls sideways on a phone; a chip beyond the edge is still one tap away.
  const sport = categories.getByRole("button", { name: /Спорт/ });
  await sport.click();
  await expect(sport).toHaveAttribute("aria-pressed", "true");
  await expect(page.locator(".market-grid > article")).toHaveCount(2);
  await page.getByRole("searchbox", { name: "Найти рынок" }).fill("unslop-no-such-market");
  await expect(page.getByText("Рынки не найдены", { exact: true })).toBeVisible();
  await page.locator(".empty-state button").click();
  await expect(page.locator(".market-grid > article")).not.toHaveCount(0);
});

test("category chips filter the grid and the sort select reorders it", async ({ page }) => {
  await page.goto("/");
  const categories = page.getByRole("navigation", { name: "Разделы рынков" });
  const sport = categories.getByRole("button", { name: /Спорт/ });
  await sport.click();
  await expect(sport).toHaveAttribute("aria-pressed", "true");
  await expect(page.locator("#discovery-title")).toHaveText("Спорт");
  await expect(page.locator(".market-grid > article")).toHaveCount(2);
  await expect(page.locator(".market-grid .football-picks")).toHaveCount(2);

  await categories.getByRole("button", { name: /Природа/ }).click();
  const subcategories = page.getByRole("group", { name: "Подразделы природы" });
  await expect(subcategories).toBeVisible();
  await subcategories.getByRole("button", { name: /Землетрясения/ }).click();
  await expect(page.locator("#discovery-title")).toHaveText("Землетрясения");

  await page.getByRole("button", { name: "Сбросить фильтры" }).first().click();
  await page.getByLabel("Порядок показа").selectOption("volume");
  await expect(page.getByLabel("Порядок показа")).toHaveValue("volume");
  await expect(page.locator(".market-grid > article")).toHaveCount(6);
});

test("event cards keep every outcome tradeable from the grid", async ({ page }) => {
  await page.goto("/");
  // A football fixture shows the 1/X/2 picks; each buys Yes on its own variant market.
  const football = page.locator(".market-grid > article").filter({ has: page.locator(".football-picks") }).first();
  const picks = football.locator(".football-pick");
  await expect(picks).toHaveCount(3);
  await expect(picks.nth(0)).toContainText("Хозяева");
  await expect(picks.nth(1)).toContainText("Ничья");
  await expect(picks.nth(2)).toContainText("Гости");
  for (const pick of await picks.all()) {
    await expect(pick).toHaveAttribute("href", /\/markets\/id\/[^/?]+\?outcome=/);
  }
  await expect(football.locator(".distribution-bar")).toHaveAttribute("aria-label", /Хозяева: \d+%, Ничья: \d+%, Гости: \d+%/);

  // Other mutually exclusive options keep Yes and No on every row, ordered by chance.
  const release = page.locator(".market-grid > article").filter({ has: page.locator(".event-facts") }).first();
  await expect(release.locator(".exclusive-row")).toHaveCount(3);
  await expect(release.locator(".exclusive-row .event-bet-yes")).toHaveCount(3);
  await expect(release.locator(".exclusive-row .event-bet-no")).toHaveCount(3);
  const chances = await release.locator(".exclusive-row .event-outcome-chance").allTextContents();
  const values = chances.map((value) => Number.parseInt(value, 10));
  expect([...values].sort((a, b) => b - a)).toEqual(values);
  await expect(release.locator(".exclusive-row").first()).toHaveClass(/is-leader/);

  // Independent questions keep their own rows and the observation period.
  const independent = page.locator(".market-grid > article").filter({ has: page.locator(".period-progress") }).first();
  await expect(independent.locator(".event-outcome-row")).toHaveCount(2);
  await expect(independent.locator(".period-progress")).toContainText(/день \d+ из \d+/);
});

test("the onboarding hint stays closed after a reload and the CTA respects a session cookie", async ({ page, context }) => {
  await page.goto("/");
  const hint = page.getByRole("region", { name: "Как это работает" });
  await expect(hint).toBeVisible();
  await hint.getByRole("button", { name: "Скрыть подсказку" }).click();
  await expect(hint).toHaveCount(0);
  await page.reload();
  await expect(page.locator(".onboarding-hint")).toHaveCount(0);

  const hero = page.locator(".home-hero");
  await expect(hero.getByRole("link", { name: /Создать аккаунт/ })).toBeVisible();
  await context.addCookies([{ name: "prediction_market_session", value: "e2e-presence-only", url: "http://127.0.0.1:3217" }]);
  await page.reload();
  await expect(hero.getByRole("link", { name: /Создать аккаунт/ })).toHaveCount(0);
  await expect(hero.getByRole("link", { name: "Как это работает" })).toBeVisible();
});

test("the gateway CSP permits Binance candle history on BTC and ETH market pages", async ({ page }) => {
  const nginx = readFileSync(resolve(__dirname, "../../../infra/nginx/nginx.conf"), "utf8");
  const policy = nginx.match(/^\s*add_header\s+Content-Security-Policy\s+"([^"]+)"\s+always;/m)?.[1];
  if (!policy) throw new Error("Gateway Content-Security-Policy header missing");
  let servedPolicy = policy;
  await page.route("**/markets/id/m-*-current", async route => {
    const response = await route.fetch();
    await route.fulfill({ response, headers: { ...response.headers(), "content-security-policy": servedPolicy } });
  });
  const symbols = new Set<string>();
  await page.route("https://data-api.binance.vision/api/v3/klines**", async route => {
    const params = new URL(route.request().url()).searchParams;
    const symbol = params.get("symbol")!;
    symbols.add(symbol);
    const minute = Math.floor(Number(params.get("endTime") ?? Date.now()) / 60_000) * 60_000;
    const price = symbol === "BTCUSDT" ? 118_500 : 3_500;
    const rows = Array.from({ length: 61 }, (_, index) => {
      const openTime = minute - (60 - index) * 60_000;
      const quote = String(price + index);
      return [openTime, quote, quote, quote, quote, "1", openTime + 59_999];
    });
    await route.fulfill({ json: rows, headers: { "access-control-allow-origin": "*" } });
  });
  // With a silent stream the displayed chart can only have come from REST.
  await page.routeWebSocket(/data-stream\.binance\.vision/, () => undefined);
  for (const symbol of ["BTC", "ETH"]) {
    const response = await page.goto("/markets/id/m-" + symbol.toLowerCase() + "-current");
    expect(response?.headers()["content-security-policy"]).toEqual(policy);
    await expect(page.getByRole("img", { name: new RegExp("Binance Spot " + symbol + "/USDT") })).toBeVisible();
    expect(symbols.has(symbol + "USDT")).toBe(true);
  }
  // Recreate the former header and verify that the browser blocks the same REST path.
  symbols.clear();
  servedPolicy = policy.replace(/connect-src[^;]*/, "connect-src 'self' wss:");
  await page.goto("/markets/id/m-btc-current");
  await expect(page.locator(".reference-price-chart .chart-error-state")).toBeVisible();
  expect(symbols.size).toBe(0);
});

test("hourly cards count down the betting window and compare the underlying price with the strike", async ({ page }) => {
  // The browser reads BTC/ETH from Binance directly; the suite serves a deterministic fixture instead of the network.
  await page.route("https://data-api.binance.vision/api/v3/klines**", async (route) => {
    const url = new URL(route.request().url());
    const strike = url.searchParams.get("symbol") === "BTCUSDT" ? 118_500 : 3_500;
    const minute = Math.floor(Date.now() / 60_000) * 60_000;
    const rows = Array.from({ length: 61 }, (_, index) => {
      const openTime = minute - (60 - index) * 60_000;
      const close = (strike * (1 + (index - 30) / 10_000)).toFixed(2);
      return [openTime, close, close, close, close, "1", openTime + 59_999, "0", 1, "0", "0", "0"];
    });
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(rows) });
  });
  await page.routeWebSocket(/data-stream\.binance\.vision/, (ws) => {
    const isBtc = ws.url().includes("btcusdt");
    const symbol = isBtc ? "BTCUSDT" : "ETHUSDT";
    const strike = isBtc ? 118_500 : 3_500;
    const now = Date.now();
    const hourStart = Math.floor(now / 3_600_000) * 3_600_000;
    const minute = Math.floor(now / 60_000) * 60_000;
    // Keep a second distinct timestamp inside the current UTC hour so minute :00 still has >= 2 points.
    const openTime = Math.min(hourStart + 3_599_000, Math.max(minute + 1_000, Math.floor(now / 1_000) * 1_000));
    const close = (strike * 1.003).toFixed(2);
    ws.send(JSON.stringify({
      e: "kline",
      E: openTime,
      s: symbol,
      k: { t: openTime, T: openTime + 999, s: symbol, i: "1s", o: close, h: close, l: close, c: close },
    }));
  });
  await page.goto("/");

  const hourly = page.locator(".market-grid > article").filter({ has: page.locator(".hourly-window") }).first();
  // The traded price change comes from the API's priceChangeAtoms and names its period on both card and pulse.
  await expect(hourly.locator(".price-change")).toContainText("+4,1 п.п.");
  await expect(hourly.locator(".price-change")).toContainText("с открытия");
  await expect(page.locator(".pulse-items a").first()).toContainText("+4,1 п.п.");
  await expect(page.locator(".pulse-items a").first()).toContainText("с открытия");
  await expect(page.locator(".home-hero-stats")).toContainText("Объём за 24 часа");
  const timeline = hourly.locator(".hourly-window");
  await expect(timeline).toHaveClass(/is-(trading|observation|awaiting_result)/);
  test.skip(await timeline.evaluate((element) => element.classList.contains("is-awaiting_result")), "The mock hour has already ended.");
  await expect(timeline).toContainText(/(Ставки ещё|итог через) \d{2}:\d{2}/);
  await expect(hourly.locator(".reference-mini svg")).toBeVisible();
  await expect(hourly.locator(".reference-mini-head")).toContainText(/над порогом|под порогом|на уровне порога/);
  await expect(hourly.locator(".reference-mini-foot")).toContainText("Порог 118");
});

test("an empty current-window reference response exits loading honestly without drawing a line", async ({ page }) => {
  await page.route("https://data-api.binance.vision/api/v3/klines**", async (route) => {
    const url = new URL(route.request().url());
    const strike = url.searchParams.get("symbol") === "BTCUSDT" ? 118_500 : 3_500;
    const hourStart = Math.floor(Date.now() / 3_600_000) * 3_600_000;
    // Valid consecutive candles that all predate the current hour: 0 points fall inside [opensAt, closesAt).
    const rows = Array.from({ length: 61 }, (_, index) => {
      const openTime = hourStart - (61 - index) * 60_000;
      const close = strike.toFixed(2);
      return [openTime, close, close, close, close, "1", openTime + 59_999, "0", 1, "0", "0", "0"];
    });
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(rows) });
  });
  await page.routeWebSocket(/data-stream\.binance\.vision/, () => undefined);
  await page.goto("/");
  const hourly = page.locator(".market-grid > article").filter({ has: page.locator(".hourly-window") }).first();
  const timeline = hourly.locator(".hourly-window");
  await expect(timeline).toHaveClass(/is-(trading|observation|awaiting_result)/);
  test.skip(await timeline.evaluate((element) => element.classList.contains("is-awaiting_result")), "The mock hour has already ended.");
  await expect(hourly.locator(".reference-mini-note")).toContainText("ещё не поступили");
  await expect(hourly.locator(".reference-mini.is-loading")).toHaveCount(0);
  await expect(hourly.locator(".reference-mini svg")).toHaveCount(0);
});

test("a single current-window quote compares with the strike without drawing a line or staying stuck loading", async ({ page }) => {
  await page.route("https://data-api.binance.vision/api/v3/klines**", async (route) => {
    const url = new URL(route.request().url());
    const strike = url.searchParams.get("symbol") === "BTCUSDT" ? 118_500 : 3_500;
    const hourStart = Math.floor(Date.now() / 3_600_000) * 3_600_000;
    // Exactly one candle at hourStart falls inside [opensAt, closesAt).
    const rows = Array.from({ length: 61 }, (_, index) => {
      const openTime = hourStart - (60 - index) * 60_000;
      const close = (strike + 25).toFixed(2);
      return [openTime, close, close, close, close, "1", openTime + 59_999, "0", 1, "0", "0", "0"];
    });
    await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(rows) });
  });
  await page.routeWebSocket(/data-stream\.binance\.vision/, () => undefined);
  await page.goto("/");
  const hourly = page.locator(".market-grid > article").filter({ has: page.locator(".hourly-window") }).first();
  const timeline = hourly.locator(".hourly-window");
  await expect(timeline).toHaveClass(/is-(trading|observation|awaiting_result)/);
  test.skip(await timeline.evaluate((element) => element.classList.contains("is-awaiting_result")), "The mock hour has already ended.");
  await expect(hourly.locator(".reference-mini-head")).toContainText("над порогом");
  await expect(hourly.locator(".reference-mini-foot")).toContainText("Порог 118");
  await expect(hourly.locator(".reference-mini.is-loading")).toHaveCount(0);
  await expect(hourly.locator(".reference-mini svg")).toHaveCount(0);
});

test("an unreachable reference feed is stated, never drawn", async ({ page }) => {
  await page.route("https://data-api.binance.vision/**", (route) => route.abort());
  await page.routeWebSocket(/data-stream\.binance\.vision/, (socket) => socket.close());
  await page.goto("/");
  const hourly = page.locator(".market-grid > article").filter({ has: page.locator(".hourly-window") }).first();
  await expect(hourly.locator(".reference-mini-note")).toContainText("сейчас недоступна");
  await expect(hourly.locator(".reference-mini svg")).toHaveCount(0);
});
