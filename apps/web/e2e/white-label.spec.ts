import { expect, test } from "@playwright/test";

const solarisPath = "/white-labels/8f14e45f-ceea-467a-9b3e-1f6e4c2a0001";
const verdantPath = "/white-labels/8f14e45f-ceea-467a-9b3e-1f6e4c2a0002";

test("brand paint and chrome follow client navigation, back and reload", async ({ page }) => {
  await page.goto(solarisPath);
  const document = page.locator(".site-document");
  await expect(document).toHaveAttribute("data-brand", "solaris");
  await expect(document).toHaveCSS("color", "rgb(241, 244, 237)");
  await expect(page.getByRole("banner").getByRole("link", { name: "Solaris Markets — на главную" })).toBeVisible();
  await expect(page.locator('meta[property="og:site_name"]')).toHaveAttribute("content", "Solaris Markets");

  // Navigation inside a brand keeps the visitor on that white label (ADR 0004): its links carry the brand prefix.
  const navigation = page.getByRole("navigation", { name: "Основная навигация", exact: true });
  await navigation.getByRole("link", { name: "Рейтинг", exact: true }).click();
  await expect(page).toHaveURL(`${solarisPath}/leaderboard`);
  await expect(document).toHaveAttribute("data-brand", "solaris");
  await expect(page.locator('meta[property="og:site_name"]')).toHaveAttribute("content", "Solaris Markets");
  await expect(page.locator('link[rel="canonical"]')).toHaveAttribute("href", new RegExp(solarisPath + "/leaderboard$"));
  await expect(page.locator('meta[name="description"]')).not.toHaveAttribute("content", /Premarex/);
  await expect(document).toHaveCSS("color", "rgb(241, 244, 237)");
  await expect(page.getByRole("banner").getByRole("link", { name: "Solaris Markets — на главную" })).toBeVisible();
  await navigation.getByRole("link", { name: "Рынки", exact: true }).click();
  await expect(page).toHaveURL(solarisPath);
  await expect(document).toHaveAttribute("data-brand", "solaris");

  // The platform is a separate site: entering it shows the platform frame, and history returns to the brand.
  await page.goto("/");
  await expect(page).toHaveURL("/");
  await expect(page.getByRole("banner").getByRole("link", { name: "Premarex — на главную" })).toBeVisible();
  await expect(document).not.toHaveAttribute("data-brand");
  await expect(page.locator('meta[property="og:site_name"]')).toHaveAttribute("content", "Premarex");
  await expect(page.getByRole("group", { name: "Тема оформления", exact: true })).toBeVisible();
  const platformPaint = await document.evaluate((node) => getComputedStyle(node).getPropertyValue("--bg"));
  await page.reload();
  await expect(document).not.toHaveAttribute("data-brand");
  expect(await document.evaluate((node) => getComputedStyle(node).getPropertyValue("--bg"))).toBe(platformPaint);

  await page.goBack();
  await expect(page).toHaveURL(solarisPath);
  await expect(document).toHaveAttribute("data-brand", "solaris");
  await expect(page.getByRole("banner").getByRole("link", { name: "Solaris Markets — на главную" })).toBeVisible();
});

test("the constructor preview Link enters the brand with its own palette", async ({ page }) => {
  // Only the write/session endpoints are simulated. The page and its brand read use the real Next router and
  // the same mock read adapter used by the local app, so this catches root-layout reuse across the save Link.
  await page.route("**/api/auth/csrf", (route) => route.fulfill({ json: { token: "test-csrf", header: "X-CSRF-TOKEN" } }));
  await page.route("**/api/whitelabels/drafts", (route) => route.fulfill({ status: 201, json: {
    id: "8f14e45f-ceea-467a-9b3e-1f6e4c2a0002", slug: "verdant", name: "Verdant", status: "Draft", previewPath: verdantPath,
  } }));
  await page.goto("/white-labels/constructor");
  await page.getByRole("textbox", { name: "Название", exact: true }).fill("Verdant");
  await page.getByRole("button", { name: "Светлая основа", exact: true }).click();
  await page.getByRole("button", { name: "Сохранить бренд", exact: true }).click();
  await page.getByRole("link", { name: "Открыть страницу бренда" }).click();
  await expect(page).toHaveURL(verdantPath);
  await expect(page.getByRole("banner").getByRole("link", { name: "Verdant — на главную" })).toBeVisible();
  await expect(page.locator(".site-document")).toHaveAttribute("data-brand", "verdant");
  await expect(page.locator(".site-document")).toHaveCSS("color", "rgb(20, 26, 22)");
  await expect(page.getByRole("group", { name: "Тема оформления", exact: true })).toHaveCount(0);
});

test("missing brand and market keep a single platform frame", async ({ page }) => {
  for (const path of ["/white-labels/00000000-0000-0000-0000-000000000000", "/markets/id/missing-market"]) {
    await page.goto(path);
    await expect(page.getByRole("heading", { name: "Такого рынка пока нет." })).toBeVisible();
    await expect(page.getByRole("banner")).toHaveCount(1);
    await expect(page.locator(".site-document")).toHaveCount(1);
    await expect(page.locator(".site-document")).not.toHaveAttribute("data-brand");
    await expect(page.getByRole("link", { name: "Вернуться к рынкам" })).toHaveAttribute("href", "/");
  }
});

test("a brand keeps its canonical redirect and missing market recovery link", async ({ page }) => {
  await page.goto(solarisPath + "/markets/natural-eq-jp-magnitude");
  await expect(page).toHaveURL(solarisPath + "/markets/id/m-natural-eq-jp-magnitude");
  await expect(page.locator('meta[property="og:site_name"]')).toHaveAttribute("content", "Solaris Markets");
  await page.goto(solarisPath + "/markets/id/missing-market");
  await expect(page.getByRole("heading", { name: "Такого рынка пока нет." })).toBeVisible();
  const back = page.getByRole("link", { name: "Вернуться к рынкам" });
  await expect(back).toHaveAttribute("href", solarisPath);
  await back.click();
  await expect(page.locator(".site-document")).toHaveAttribute("data-brand", "solaris");
});

test("the mobile and desktop language controls share the committed locale", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(solarisPath);
  await page.getByRole("button", { name: "Открыть меню" }).click();
  const reloads: string[] = [];
  page.on("request", request => {
    if (request.headers().rsc === "1" && !request.headers()["next-router-prefetch"] &&
        new URL(request.url()).pathname === solarisPath) reloads.push(request.url());
  });
  await page.locator(".language-switch-mobile").getByRole("button", { name: "Английский" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.locator(".language-switch-mobile")).toHaveAttribute("aria-label", "Language selection");
  await expect(page.locator(".language-switch button[aria-label='English'][aria-pressed='true']")).toHaveCount(2);
  expect(reloads).toHaveLength(1);
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
});
