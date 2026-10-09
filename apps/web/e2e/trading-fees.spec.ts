import { expect, test } from "@playwright/test";

test("the ticket discloses exact BUY costs and SELL net proceeds before confirmation", async ({ page, context }) => {
  await context.addCookies([{ name: "premarex_locale", value: "en", url: "http://127.0.0.1:3217" }]);
  await page.goto("/markets/id/m-natural-eq-jp-count");
  const ticket = page.locator(".ticket");
  const amount = (label: string) => ticket.locator(".ticket-summary > div").filter({ has: page.getByText(label, { exact: true }) }).locator("strong");
  await expect(amount("Quantity")).toHaveText("37");
  await expect(amount("Order Value")).toHaveText("23.68 VUSD");
  await expect(amount("Trading Fee")).toHaveText("0.341 VUSD");
  await expect(amount("Total Cost")).toHaveText("24.021 VUSD");
  await expect(amount("Maximum reserve including fee")).toHaveText("24.79 VUSD");
  await expect(amount("Potential Payout")).toHaveText("37 VUSD");
  await expect(amount("Potential Profit including fees")).toHaveText("12.979 VUSD");
  await expect(ticket.getByRole("button", { name: "How the trading fee is calculated" })).toHaveAttribute("title", /rounded up to 0\.0001 VUSD per fill/);

  await ticket.getByRole("button", { name: "Limit", exact: true }).click();
  await ticket.getByRole("textbox", { name: "Limit price", exact: true }).fill("0.50");
  await ticket.getByRole("textbox", { name: "Contracts", exact: true }).fill("10");
  await expect(amount("Trading Fee")).toHaveText("0.1 VUSD");
  await expect(amount("Total Cost")).toHaveText("5.1 VUSD");
  await expect(amount("Potential Profit including fees")).toHaveText("4.9 VUSD");
  await expect(ticket).toContainText("New rates apply to future fills of a resting order.");

  await ticket.getByRole("button", { name: "Current price", exact: true }).click();
  await ticket.getByRole("button", { name: "Sell", exact: true }).click();
  await expect(amount("Order Value")).toHaveText("6.2 VUSD");
  await expect(amount("Trading Fee")).toHaveText("0.0943 VUSD");
  await expect(amount("Net Proceeds")).toHaveText("6.1057 VUSD");
  await expect(amount("Potential Payout")).toHaveText("0 VUSD");
  await expect(amount("Potential Profit including fees")).toHaveText("—");
  await expect(ticket).toContainText("Profit uses the position cost basis including the opening fee");
  await expect(ticket).toContainText("Sold contracts receive no final payout.");
});

test("order details and trade history retain actual fee, applied rate and profile", async ({ page }) => {
  await page.goto("/portfolio");
  await page.getByRole("tab", { name: /^Заявки/ }).click();
  const order = page.locator(".orders-table tbody tr").filter({ has: page.getByText("0,4998 VUSD", { exact: true }) });
  await expect(order).toHaveCount(1);
  await order.getByText("Детали исполнений", { exact: true }).click();
  await expect(order).toContainText("Taker · ставка 0.04 · 0,4998 VUSD");
  await expect(order).toContainText("Профиль комиссии df66000d-7404-4b4f-a000-000000000001");
  await expect(order).toContainText("версия 0");

  await page.getByRole("tab", { name: /^Сделки/ }).click();
  const trade = page.locator(".trades-history-table tbody tr").filter({ has: page.getByText("0,4998 VUSD", { exact: true }) });
  await expect(trade).toContainText("24,5 VUSD");
  await expect(trade).toContainText("24,9998 VUSD");
  await expect(trade).toContainText("0.04 · версия 0");

  await page.getByRole("tab", { name: /^Баланс/ }).click();
  const feeMovement = page.locator(".balance-history-table tbody tr").filter({ hasText: "Торговая комиссия" });
  await expect(feeMovement).toContainText("-0,4998 VUSD");
});
