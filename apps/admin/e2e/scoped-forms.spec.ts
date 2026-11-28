import { expect, test } from "@playwright/test";
import { formatContractPrice, formatMagnitude } from "../src/lib/format";

test("a reviewer returns a proposal and the author cannot sign its replacement", async ({ page }) => {
  await page.goto("/admin/resolution");
  const review = page.locator(".resolution-review");
  const inbox = page.locator(".resolution-inbox__list button");
  await expect(review.getByRole("button", { name: "Продолжить подтверждение" })).toBeEnabled();
  await review.getByRole("button", { name: "Вернуть на доработку" }).click();
  const reason = "Проверяйте окончательный протокол за этот час";
  await review.getByLabel("Причина возврата").fill(reason);
  await review.getByRole("button", { name: "Отклонить предложение" }).click();
  await expect(review.getByText(reason)).toBeVisible();
  const note = "Окончательный протокол: итоговое значение ниже порога. ".repeat(8) + "Конец обоснования.";
  await review.getByLabel("Evidence / обоснование").fill(note);
  await review.getByLabel("Название источника").fill("Окончательный протокол");
  await review.locator(".outcome-switch button").nth(1).click();
  await review.getByRole("button", { name: /Создать preview/ }).click();
  const confirm = review.getByRole("button", { name: "Продолжить подтверждение" });
  await expect(confirm).toBeDisabled();
  await inbox.nth(1).click();
  await inbox.first().click();
  await expect(review.locator("blockquote")).toHaveText(note);
  await review.getByText("Полная запись источника").click();
  await expect(review.locator("pre")).toContainText("Конец обоснования.");
  await expect(confirm).toBeDisabled();
  await expect(review.locator(".outcome-switch .active")).toHaveText("Нет");
});

test("demo settings and support use the same records throughout navigation", async ({ page }) => {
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
  expect(mutations).toEqual([]);
});

test("Jobs separates initial protocols from second signatures and opens the correct match", async ({ page }) => {
  const mutations: string[] = [];
  page.on("request", request => { if (request.method() !== "GET" && new URL(request.url()).pathname.startsWith("/api/admin/")) mutations.push(request.url()); });
  await page.goto("/admin/jobs");
  const queue = page.getByRole("region", { name: /Матчи в очереди протоколов/ });
  const first = queue.getByRole("link", { name: "Требуется протокол" });
  const second = queue.getByRole("link", { name: "Ожидает второй подписи" });
  const match = queue.getByRole("link", { name: "Bayern Munich — Borussia Dortmund" });
  await expect(first).toHaveAttribute("aria-current", "page");
  await expect(queue.getByRole("heading")).toHaveText("Матчи в очереди протоколов (0)");
  await expect(match).toHaveCount(0);
  await expect(queue.getByText(/Остаток квоты.*487/)).toBeVisible();
  const before = Date.now();
  await second.click();
  await expect(second).toHaveAttribute("aria-current", "page");
  await expect(queue.getByRole("heading")).toHaveText("Матчи в очереди протоколов (1)");
  await expect(match).toHaveAttribute("href", "/admin/markets/fb-bayern-dortmund-20260912-home");
  await expect(queue.locator("time")).toHaveAttribute("datetime", "2026-09-12T16:30:00Z");
  await expect(queue.locator("time")).not.toHaveText("—");
  const age = Number((await queue.getByText(/Ожидание, ч/).innerText()).replace(/[^0-9]/g, ""));
  const deadline = Date.parse("2026-09-12T18:30:00Z");
  expect(age).toBeGreaterThanOrEqual(Math.max(0, Math.floor((before - deadline) / 3_600_000)));
  expect(age).toBeLessThanOrEqual(Math.max(0, Math.floor((Date.now() - deadline) / 3_600_000)));
  await match.click();
  const panel = page.getByRole("region", { name: "Официальный протокол матча" });
  await expect(panel).toContainText("Bayern Munich — Borussia Dortmund");
  await expect(panel).toContainText("2 : 1");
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
