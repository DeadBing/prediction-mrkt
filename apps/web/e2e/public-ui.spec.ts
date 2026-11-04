import { expect, test } from "@playwright/test";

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
              ".onboarding-strip li p, .onboarding-payout small, .market-contract-summary small, .ticket-order-warning, .ticket-limit-warning, .field-help, .auth-form label, .checkbox-label p, .auth-google-disclosure",
            )).filter(visible);
            const panels = Array.from(document.querySelectorAll(
              ".market-card, .event-outcome-row, .market-card-footer, .market-meta-strip, .ticket, .market-contract-summary, .auth-card",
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
  await page.getByRole("button", { name: /Разделы и фильтры/ }).click();
  const filters = page.locator("#discovery-filters");
  await expect(filters).toBeVisible();
  await filters.getByRole("searchbox").fill("unslop-no-such-market");
  await expect(page.getByText("Рынки не найдены", { exact: true })).toBeVisible();
  await page.locator(".empty-state button").click();
  await expect(page.locator(".market-grid > article")).not.toHaveCount(0);
});
