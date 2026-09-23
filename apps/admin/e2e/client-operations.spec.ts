import { expect, test } from "@playwright/test";
import { operationModules, statisticViews } from "../src/lib/client-operations";

test("every client operations route renders with its own title and active navigation", async ({ page }) => {
  const errors: string[] = []; page.on("pageerror", error => errors.push(error.message));
  await page.goto("/admin"); await expect(page.getByRole("heading", { name: "Панель управления", exact: true })).toBeVisible();
  await expect(page.locator(".ops-kpi-group")).toHaveCount(4);
  for (const [route, config] of Object.entries(operationModules)) {
    await page.goto(`/admin/${route}`); await expect(page.getByRole("heading", { level: 1, name: config.title, exact: true })).toBeVisible();
    await expect(page.locator(".sidebar__nav [aria-current=page]")).toHaveCount(1);
  }
  for (const [route, config] of Object.entries(statisticViews)) {
    await page.goto(`/admin/statistics/${route}`); await expect(page.getByRole("heading", { level: 1, name: config.title })).toBeVisible();
  }
  expect(errors).toEqual([]);
});

test("Apply uses UTC inclusive calendar dates and reset clears filters", async ({ page }) => {
  await page.goto("/admin/users");
  await page.getByLabel("Регистрация с", { exact: true }).fill("2026-09-01");
  await page.getByLabel("Регистрация по", { exact: true }).fill("2026-09-23");
  await page.getByLabel("Статус", { exact: true }).selectOption("blocked");
  await page.getByRole("button", { name: "Применить", exact: true }).click();
  await expect(page).toHaveURL(/registeredTo=2026-09-24T00/);
  await expect(page.getByLabel("Регистрация по", { exact: true })).toHaveValue("2026-09-23");
  await page.getByRole("link", { name: "Сбросить", exact: true }).click(); await expect(page).toHaveURL(/\/admin\/users$/);
  await page.getByRole("button", { name: "Подробнее", exact: true }).first().click();
  await expect(page.getByRole("dialog")).toBeVisible(); await page.keyboard.press("Escape"); await expect(page.getByRole("dialog")).toHaveCount(0);
});

test("English labels and mobile layout remain usable", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  await page.goto("/admin/payments/withdrawals"); await expect(page.getByRole("heading", { level: 1, name: "Withdrawals" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeVisible();
  await expect(page.getByText("No provider is connected.", { exact: false }).first()).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 }); await page.goto("/admin");
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await page.screenshot({ path: "test-results/admin-dashboard-mobile.png", fullPage: true });
  await page.goto("/admin/users/documents");
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeVisible();
  await page.setViewportSize({ width: 1440, height: 1000 }); await page.goto("/admin");
  await page.screenshot({ path: "test-results/admin-dashboard-desktop.png", fullPage: true });
});
