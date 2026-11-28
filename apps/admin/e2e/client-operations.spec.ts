import { expect, test } from "@playwright/test";

test("MM model preview fails closed without independent provider data", async ({ page }) => {
  await page.goto("/admin/markets/btc-hourly-current");
  const panel = page.locator(".mm-panel");
  await panel.getByRole("button", { name: "Предложить капитал и параметры", exact: true }).click();
  await panel.getByRole("checkbox", { name: "Автоматическое обновление оценки", exact: true }).check();
  await panel.getByRole("button", { name: "Рассчитать независимую оценку", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("Недостаточно независимых данных для оценки MM");
  await expect(panel.getByRole("heading", { name: "Ожидает подтверждения SUPER_ADMIN", exact: true })).toHaveCount(0);
  await expect(panel.getByRole("button", { name: "Запустить утверждённые котировки", exact: true })).toBeDisabled();
});

test("MM accepts an individually reviewed proposal for a PriceDirection market", async ({ page }) => {
  await page.goto("/admin/markets/btc-hourly-current");
  const panel = page.locator(".mm-panel");
  await expect(panel.getByText("MM доступен для всех типов рынков", { exact: false })).toBeVisible();
  await panel.getByRole("button", { name: "Предложить капитал и параметры", exact: true }).click();
  for (const [label, value] of [
    ["Капитал, атомы", "100000"], ["Лимит потерь, атомы", "50000"], ["Добавить полных наборов", "1"],
    ["Спред, атомы", "200"], ["Уровни котирования", "3"], ["Шаг уровней", "100"], ["Размер котировки", "1"],
    ["Бюджет заявок BUY, атомы", "50000"], ["Максимальный инвентарь", "100"],
  ]) await panel.getByLabel(label, { exact: true }).fill(value);
  await panel.getByLabel("Источник оценки", { exact: true }).fill("Independent occurrence evidence");
  const [observedAt, validUntil] = await page.evaluate(() => [-60_000, 300_000].map((offset) =>
    new Date(Date.now() + offset - new Date().getTimezoneOffset() * 60_000).toISOString().slice(0, 16)));
  await panel.getByLabel("Время оценки", { exact: true }).fill(observedAt);
  await panel.getByLabel("Оценка действует до", { exact: true }).fill(validUntil);
  const probabilities = panel.getByRole("spinbutton", { name: /Вероятность, bps/ });
  await expect(probabilities).toHaveCount(2);
  for (const field of await probabilities.all()) await field.fill("5000");
  await panel.getByLabel("Причина", { exact: true }).fill("Review individual test market");
  await panel.getByRole("button", { name: "Отправить на согласование", exact: true }).click();
  await expect(panel.getByRole("status")).toHaveText("Предложение сохранено. Подтвердите параметры как SUPER_ADMIN.");
  await expect(panel.getByRole("heading", { name: "Ожидает подтверждения SUPER_ADMIN", exact: true })).toBeVisible();
});
import { operationModules, statisticViews } from "../src/lib/client-operations";

test("every client operations route renders with its own title and active navigation", async ({ page }) => {
  const errors: string[] = []; page.on("pageerror", error => errors.push(error.message));
  await page.goto("/admin"); await expect(page.getByRole("heading", { name: "Панель управления", exact: true })).toBeVisible();
  await expect(page.locator(".ops-kpi-group")).toHaveCount(4);
  const cards = page.locator(".ops-metrics");
  await expect(cards.getByRole("link", { name: /Ожидают верификации/ })).toHaveAttribute("href", "/admin/users/documents?status=Pending");
  await expect(cards.getByRole("link", { name: /Риск-сигналы/ })).toHaveAttribute("href", "/admin/risk?status=Open");
  await expect(cards.getByRole("link", { name: /Депозиты.*Сегодня/ })).toHaveAttribute("href", /\/admin\/payments\/deposits\?from=.*&status=Completed$/);
  for (const [route, config] of Object.entries(operationModules)) {
    await page.goto(`/admin/${route}`); await expect(page.getByRole("heading", { level: 1, name: config.title, exact: true })).toBeVisible();
    await expect(page.locator(".sidebar__nav [aria-current=page]")).toHaveCount(1);
    await expect(page.locator(".sidebar__nav [aria-current=page]")).toBeVisible();
    await expect(page.locator(".sidebar__nav details[open]")).toHaveCount(1);
  }
  for (const [route, config] of Object.entries(statisticViews)) {
    await page.goto(`/admin/statistics/${route}`); await expect(page.getByRole("heading", { level: 1, name: config.title })).toBeVisible();
    await expect(page.locator(".sidebar__nav details[open] [aria-current=page]")).toBeVisible();
  }
  expect(errors).toEqual([]);
});

test("navigation groups toggle exclusively with mouse and keyboard", async ({ page }) => {
  await page.goto("/admin");
  const nav = page.getByRole("navigation", { name: "Основная навигация" });
  const groups = nav.locator("details");
  await expect(groups.locator("summary")).toHaveCount(7);
  await expect(nav.locator("details[open]")).toHaveCount(1);
  await expect(groups.first()).toHaveJSProperty("open", true);
  await expect(nav.getByRole("link", { name: "Панель управления", exact: true })).toHaveAttribute("aria-current", "page");
  for (const group of await groups.all()) {
    const summary = group.locator("summary");
    // Close the default group before opening it again.
    if (await group.evaluate((element: HTMLDetailsElement) => element.open)) await summary.click();
    await summary.click();
    await expect(group).toHaveJSProperty("open", true);
    await expect(nav.locator("details[open]")).toHaveCount(1);
    await expect(group.getByRole("link").first()).toBeVisible();
  }
  const users = groups.first().locator("summary");
  await users.focus(); await page.keyboard.press("Enter");
  await expect(groups.first()).toHaveJSProperty("open", true);
  await expect(nav.locator("details[open]")).toHaveCount(1);
  await page.keyboard.press("Space");
  await expect(nav.locator("details[open]")).toHaveCount(0);
  await expect(nav.getByRole("link", { name: "Документы", exact: true })).toBeHidden();
  await page.keyboard.press("Tab");
  await expect(groups.nth(1).locator("summary")).toBeFocused();
});

test("navigation restores the active group on links, reload and browser history", async ({ page }) => {
  await page.goto("/admin/users/documents");
  const nav = page.getByRole("navigation", { name: "Основная навигация" });
  await expect(nav.locator("details[open] summary")).toHaveText("Пользователи");
  await expect(nav.locator("[aria-current=page]")).toHaveText("Документы");
  await nav.locator("summary", { hasText: "Платежи" }).click();
  await nav.getByRole("link", { name: "Депозиты", exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/payments\/deposits$/);
  await expect(nav.locator("details[open] [aria-current=page]")).toHaveText("Депозиты");
  await nav.locator("summary", { hasText: "Операции" }).click();
  await page.reload();
  await expect(nav.locator("details[open] summary")).toHaveText("Платежи");
  await page.goBack();
  await expect(nav.locator("details[open] [aria-current=page]")).toHaveText("Документы");
  await page.goForward();
  await expect(nav.locator("details[open] [aria-current=page]")).toHaveText("Депозиты");
  await page.goto("/admin/events/new");
  await expect(nav.locator("details[open] summary")).toHaveText("Управление рынком");
  await expect(nav.locator("[aria-current=page]")).toHaveCount(1);
  await expect(nav.locator("[aria-current=page]")).toHaveText("События и рынки");
  await page.goto("/admin/markets/btc-hourly-current");
  await expect(nav.locator("details[open] [aria-current=page]")).toHaveText("События и рынки");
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
  await page.getByRole("button", { name: "Open menu", exact: true }).click();
  const nav = page.getByRole("navigation", { name: "Primary navigation" });
  await expect(nav.locator("details[open] summary")).toHaveText("Users");
  await expect(nav.locator("[aria-current=page]")).toHaveText("Documents");
  await nav.locator("summary", { hasText: "Payments" }).click();
  await expect(nav.locator("details[open]")).toHaveCount(1);
  await nav.getByRole("link", { name: "Withdrawals", exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/payments\/withdrawals$/);
  await expect(page.locator(".sidebar")).not.toHaveClass(/sidebar--open/);
  await page.getByRole("button", { name: "Open menu", exact: true }).click();
  await expect(nav.locator("details[open] [aria-current=page]")).toHaveText("Withdrawals");
  await page.getByRole("button", { name: "Close menu", exact: true }).first().click();
  await page.setViewportSize({ width: 1440, height: 1000 }); await page.goto("/admin");
  await page.screenshot({ path: "test-results/admin-dashboard-desktop.png", fullPage: true });
});
