import { expect, test } from "@playwright/test";

test("pilot separates counterparties, preserves fee precision and links to the market", async ({ page }) => {
  await page.context().addCookies([{ name: "premarex_locale", value: "en", domain: "127.0.0.1", path: "/" }]);
  await page.goto("/admin/trading-pilot");
  await expect(page.getByRole("heading", { level: 1, name: "Trading bots" })).toBeVisible();
  await expect(page.locator(".sidebar__nav [aria-current=page]")).toHaveText("Trading bots");

  const totals = page.getByRole("region", { name: "Pilot totals" });
  await expect(totals.getByText("Between bots · 6")).toBeVisible();
  await expect(totals.locator(".stat").filter({ hasText: "Trades with other participants" })).toContainText("2");
  await expect(totals.locator(".stat").filter({ hasText: "Fees paid by bots" })).toContainText("0.0773 VUSD");
  const rejected = page.getByRole("table", { name: "Recent bot activity" }).getByRole("row").filter({ hasText: "pilot-03" });
  await expect(rejected).toContainText("market_not_available");
  await expect(rejected.getByRole("link")).toHaveAttribute("href", "/admin/markets/btc-hourly-current");
  await page.getByRole("button", { name: "Refresh" }).click();
  await expect(rejected).toContainText("Place order");
});
