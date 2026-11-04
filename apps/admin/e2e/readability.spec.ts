import { expect, test, type Page } from "@playwright/test";
import { operationModules, statisticViews } from "../src/lib/client-operations";

const routes = [...new Set([
  "/admin", "/admin/login", "/admin/jobs", "/admin/audit", "/admin/natural",
  "/admin/events", "/admin/events/new", "/admin/markets/btc-hourly-current",
  "/admin/resolution", "/admin/disputes", "/admin/white-labels",
  "/admin/market-making", "/admin/trading-fees", "/admin/administrators", "/admin/trading-settings", "/admin/forbidden",
  "/admin/white-labels/8f14e45f-ceea-467a-9b3e-1f6e4c2a0001",
  ...Object.keys(operationModules).map(route => `/admin/${route}`),
  ...Object.keys(statisticViews).map(route => `/admin/statistics/${route}`),
])];

async function expectReadablePage(page: Page) {
  const problems = await page.evaluate(() => {
    const problems: string[] = [];
    if (document.documentElement.scrollWidth > window.innerWidth + 1) {
      const overflowing = [...document.querySelectorAll("main *")].filter(element => {
        const box = element.getBoundingClientRect();
        return box.right > window.innerWidth + 1 && element.checkVisibility() && !element.closest(".table-scroll, .table-wrap");
      }).slice(0, 5).map(element => element.className || element.tagName);
      problems.push(`Page overflows horizontally: ${overflowing.join(", ")}`);
    }
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    while (walker.nextNode()) {
      const node = walker.currentNode;
      const element = node.parentElement;
      const text = node.textContent?.trim();
      if (!element || !text || element.closest("script, style, svg, .sr-only")) continue;
      const range = document.createRange();
      range.selectNodeContents(node);
      if (!range.getBoundingClientRect().width || !element.checkVisibility()) continue;
      const style = getComputedStyle(element);
      const size = parseFloat(style.fontSize);
      if (size < 12) problems.push(`${text.slice(0, 55)}: ${size}px`);
      if (parseFloat(style.lineHeight) / size < 1.39) problems.push(`${text.slice(0, 55)}: line height ${style.lineHeight}`);
    }
    for (const element of document.querySelectorAll(".data-table td, input:not([type=checkbox], [type=radio], [type=hidden]), textarea, select")) {
      if (element.checkVisibility() && parseFloat(getComputedStyle(element).fontSize) < 14) problems.push(`${element.className || element.tagName}: primary text below 14px`);
    }
    for (const element of document.querySelectorAll(".sidebar__nav a, .sidebar__nav summary")) {
      if (!element.checkVisibility()) continue;
      if (element.getBoundingClientRect().height < 40) problems.push(`${element.textContent}: navigation target below 40px`);
      if (element.tagName === "A") {
        const size = parseFloat(getComputedStyle(element).fontSize);
        if (size < 14 || size > 15) problems.push(`${element.textContent}: navigation font ${size}px`);
      }
    }
    for (const element of document.querySelectorAll(".ops-metric > strong, .stat > strong, .payout-hero > strong, .jobs-health-score strong, .jobs-health-hero > div > strong")) {
      if (!element.checkVisibility()) continue;
      const size = parseFloat(getComputedStyle(element).fontSize);
      if (size < 18 || size > 22) problems.push(`${element.textContent}: metric font ${size}px`);
    }
    return problems;
  });
  expect(problems, page.url()).toEqual([]);
}

for (const locale of ["ru", "en"]) {
  for (const viewport of [{ width: 390, height: 844 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }, { width: 2560, height: 1440 }]) {
    test(`${locale}: every admin section stays readable at ${viewport.width}×${viewport.height}`, async ({ page, context }) => {
      test.setTimeout(120_000);
      await page.setViewportSize(viewport);
      await context.addCookies([{ name: "premarex_locale", value: locale, domain: "127.0.0.1", path: "/" }]);
      const errors: string[] = [];
      page.on("pageerror", error => errors.push(error.message));
      for (const route of routes) {
        await page.goto(route);
        await expect(page.locator("h1:visible, .login-card__heading h2:visible").first()).toBeVisible();
        await expectReadablePage(page);
      }
      expect(errors).toEqual([]);
    });
  }
}

test("secondary text and status colours retain readable contrast", async ({ page }) => {
  await page.goto("/admin/jobs");
  const contrast = await page.evaluate(() => {
    function luminance(color: string) {
      const values = color.match(/[\d.]+/g)!.slice(0, 3).map(Number).map(value => {
        const channel = value / 255;
        return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
      });
      return values[0] * 0.2126 + values[1] * 0.7152 + values[2] * 0.0722;
    }
    const samples = [
      ["var(--muted)", "var(--surface)"], ["var(--muted-light)", "var(--surface-muted)"],
      ["var(--sidebar-muted)", "var(--sidebar)"], ["var(--green)", "var(--green-soft)"],
      ["var(--amber)", "var(--amber-soft)"], ["var(--red)", "var(--red-soft)"],
      ["var(--primary)", "var(--primary-soft)"],
    ];
    return samples.map(([foreground, background]) => {
      const sample = document.createElement("span");
      sample.style.color = foreground;
      sample.style.backgroundColor = background;
      document.body.append(sample);
      const style = getComputedStyle(sample);
      const values = [luminance(style.color), luminance(style.backgroundColor)].sort((a, b) => b - a);
      sample.remove();
      return { foreground, contrast: (values[0] + 0.05) / (values[1] + 0.05) };
    });
  });
  for (const sample of contrast) expect(sample.contrast, sample.foreground).toBeGreaterThanOrEqual(4.5);
});

test("forms and dialogs stay readable, and the laptop navigation scrolls independently", async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  await page.goto("/admin/users");
  await page.getByRole("button", { name: "Подробнее", exact: true }).first().click();
  await expect(page.getByRole("dialog")).toBeVisible();
  await expectReadablePage(page);
  const dialog = await page.getByRole("dialog").boundingBox();
  expect(dialog!.height).toBeLessThanOrEqual(768 - 32);
  await page.keyboard.press("Escape");
  const nav = page.getByRole("navigation", { name: "Основная навигация" });
  const lastGroup = nav.locator("details").last();
  await lastGroup.locator("summary").click();
  const lastLink = lastGroup.getByRole("link").last();
  await lastLink.scrollIntoViewIfNeeded();
  const navBox = await nav.boundingBox();
  const linkBox = await lastLink.boundingBox();
  const profileBox = await page.locator(".sidebar__profile").boundingBox();
  expect(linkBox!.y).toBeGreaterThanOrEqual(navBox!.y);
  expect(linkBox!.y + linkBox!.height).toBeLessThanOrEqual(profileBox!.y);
  await lastLink.click();
  await expect(page).toHaveURL(/\/admin\/administrators$/);
  await page.goto("/admin/events/new");
  await page.locator(".wizard-steps > button").nth(1).click();
  await expectReadablePage(page);
});

test("market monitor headings and statuses fit without overlapping", async ({ page }) => {
  for (const width of [1366, 1920]) {
    await page.setViewportSize({ width, height: 1080 });
    await page.goto("/admin/markets/btc-hourly-current");
    await expect(page.locator(".orderbook-head").first()).toBeVisible();
    for (const header of await page.locator(".orderbook-head").all()) {
      await expect(header.locator("strong")).toBeVisible();
      const title = await header.locator("strong").boundingBox();
      const price = await header.locator("span").first().boundingBox();
      expect(title!.y + title!.height).toBeLessThanOrEqual(price!.y);
    }
    const panel = await page.locator(".mm-panel").boundingBox();
    const badge = await page.locator(".mm-panel__top .badge").boundingBox();
    expect(badge!.x + badge!.width).toBeLessThanOrEqual(panel!.x + panel!.width);
  }
});

test("jobs retain all metrics on mobile and large desktop screens", async ({ page }, testInfo) => {
  for (const viewport of [{ width: 390, height: 844 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }, { width: 2560, height: 1440 }]) {
    await page.setViewportSize(viewport);
    await page.goto("/admin/jobs");
    await expectReadablePage(page);
    await expect(page.locator(".jobs-health-hero > div")).toHaveCount(4);
    for (const metric of await page.locator(".jobs-health-hero > div, .job-card__stats > div").all()) await expect(metric).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath(`jobs-${viewport.width}.png`), fullPage: true });
  }
  for (const route of ["/admin", "/admin/events/new", "/admin/markets/btc-hourly-current", "/admin/resolution", "/admin/trading-fees"]) {
    await page.setViewportSize({ width: 1366, height: 768 });
    await page.goto(route);
    await page.screenshot({ path: testInfo.outputPath(`${route.split("/").at(-1) || "dashboard"}-1366.png`), fullPage: true });
  }
});
