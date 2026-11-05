import assert from "node:assert/strict";
import { renderToStaticMarkup } from "react-dom/server";
import { I18nProvider } from "./i18n-provider";
import { ReferenceMiniChart } from "./reference-mini-chart";
import type { HourlyReferenceSeries } from "./use-hourly-reference";

for (const locale of ["ru", "en"] as const) {
  const point = { at: 1_000, price: 101 };
  const series: HourlyReferenceSeries = { state: "stale", points: [point], last: point };
  const html = renderToStaticMarkup(<I18nProvider locale={locale}><ReferenceMiniChart series={series} strike={100} symbol="EUR-USD" /></I18nProvider>);
  assert.ok(html.includes(locale === "ru" ? "101,00" : "101.00"));
  assert.ok(html.includes(locale === "ru" ? "данные устарели" : "data is stale"));
  assert.ok(!html.includes("aria-busy"), "one real quote is not a pending request");
  assert.ok(!html.includes("<svg"), "one quote cannot fabricate a line");
}
console.log("reference-mini-chart tests passed");
