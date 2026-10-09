import { expect, test } from "@playwright/test";

test("Trading Fees saves global and category rates and restores inheritance without extra approval", async ({ page }) => {
  const errors: string[] = []; page.on("pageerror", error => errors.push(error.message));
  await page.goto("/admin/trading-fees");
  await expect(page.getByRole("heading", { level: 1, name: "Trading Fees" })).toBeVisible();
  await expect(page.locator(".sidebar__nav [aria-current=page]")).toHaveText("Trading Fees");
  await page.getByLabel("Ставка Taker", { exact: true }).fill("0.05");
  const categoryRate = page.getByLabel("Ставка Taker · Криптовалюты", { exact: true });
  await categoryRate.fill("0");
  await page.getByRole("button", { name: "Сохранить ставки", exact: true }).click();
  await expect(page.getByRole("status")).toHaveText("Настройки торговых комиссий сохранены.");
  const category = page.locator(".trading-fees-table tbody tr").filter({ hasText: "Криптовалюты" });
  await expect(category).toContainText("Taker 0%");
  await category.getByRole("button", { name: "Использовать глобальные" }).click();
  await page.getByRole("button", { name: "Сохранить ставки", exact: true }).click();
  await expect(categoryRate).toHaveValue("");
  await expect(category).toContainText("Taker 5%");
  expect(errors).toEqual([]);
});

test("Trading Fees provides English revenue and rate hints on mobile", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.context().addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  await page.goto("/admin/trading-fees");
  await expect(page.getByLabel("Taker fee rate", { exact: true })).toHaveValue("0.04");
  const information = page.getByRole("button", { name: "Information: Trading Fee Revenue Today", exact: true });
  await information.click();
  await expect(page.getByRole("tooltip", { name: "Actual trading fees charged since the start of the current UTC day.", exact: true })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("tooltip", { name: "Actual trading fees charged since the start of the current UTC day.", exact: true })).toBeHidden();
  await expect(page.getByRole("heading", { name: "Trading Fee Revenue by Category", exact: true })).toBeVisible();
});
