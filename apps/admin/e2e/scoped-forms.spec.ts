import { expect, test } from "@playwright/test";
import { formatContractPrice, formatMagnitude } from "../src/lib/format";

test("demo settings, support and protocol use the same records throughout navigation", async ({ page }) => {
  const mutations: string[] = [];
  page.on("request", request => { if (request.method() !== "GET" && new URL(request.url()).pathname.startsWith("/api/admin/")) mutations.push(request.url()); });
  await page.goto("/admin/administrators");
  await expect(page.getByRole("row", { name: /mock@puls.local/ })).toBeVisible();
  await page.goto("/admin/trading-settings");
  const site = page.getByRole("checkbox", { name: "Показывать на сайте" }).first();
  await expect(site).toBeChecked();
  await site.uncheck();
  await expect(page.getByRole("status")).toHaveText("Сохранено");
  await expect(site).not.toBeChecked();
  const brand = page.getByRole("combobox", { name: "White Label", exact: true });
  await brand.selectOption("6f1b8c9e-0000-4000-8000-000000000001");
  await expect(page.getByRole("checkbox", { name: "Включён", exact: true })).toBeDisabled();
  await expect(site).toBeChecked();

  await page.goto("/admin/users/support/active");
  await page.getByRole("table").getByRole("link", { name: "Открыть" }).click();
  await expect(page.getByRole("heading", { name: "Demo support" })).toBeVisible();
  await expect(page.getByText("VUSD", { exact: true })).toBeVisible();
  await page.goto("/admin/jobs");
  await expect(page.getByText(/Остаток квоты.*487/)).toBeVisible();
  await page.getByRole("link", { name: "Bayern Munich — Borussia Dortmund" }).click();
  const panel = page.getByRole("region", { name: "Официальный протокол матча" });
  await panel.getByRole("button", { name: "Подтвердить результат трёх рынков" }).click();
  await expect(panel).toContainText("Протокол подтверждён для трёх рынков.");
  expect(mutations).toEqual([]);
});

test("an empty closing date can be entered again in the event wizard", async ({ page }) => {
  await page.goto("/admin/events/new");
  await page.locator(".wizard-step--active").waitFor();
  await page.locator(".wizard-steps button").filter({ hasText: "Правила" }).click();
  const closes = page.getByLabel("Закрыть торги");
  await closes.fill("");
  await expect(closes).toHaveValue("");
  await closes.fill("2027-03-04T15:00");
  await expect(closes).toHaveValue("2027-03-04T15:00");
  expect(formatMagnitude(3.005, "ru")).toBe("3,005");
  expect(formatMagnitude(3, "en")).toBe("3.0");
  expect(formatContractPrice(50.25, "ru")).toBe("0,5025 VUSD");
});
