import assert from "node:assert/strict";
import {
  economicReleaseActualEvidence,
  economicReleaseActualLabel,
  economicReleaseDescription,
  economicReleaseEventTitle,
  economicReleaseEyebrow,
  economicReleaseFamilyEyebrow,
  economicReleaseIndicatorLabel,
  economicReleaseRowLabel,
  economicReleaseRules,
  economicReleaseTitle,
  economicReleaseVariantLabel,
  formatEconomicReleaseDate,
  formatEconomicReleaseDateTime,
  localizedEconomicReleaseEventDescription,
  type EconomicReleaseFacts,
} from "./economic-release-copy";

const publishTime = "2026-08-13T12:30:00.000Z";
const closesAt = "2026-08-13T12:25:00.000Z";

function facts(overrides: Partial<EconomicReleaseFacts> = {}): EconomicReleaseFacts {
  return {
    variant: "Increase",
    country: "US",
    eventName: "PPI m/m",
    eventType: "Other",
    publishTime,
    forecastValueRaw: "-0.3%",
    previousValueRaw: "-0.4%",
    actualValueRaw: null,
    result: null,
    epsilon: 0.05,
    ...overrides,
  };
}

assert.equal(economicReleaseIndicatorLabel(facts()), "US PPI m/m");

// Dates are rendered from the UTC instant so server and first client render agree.
assert.equal(formatEconomicReleaseDate(publishTime, "ru"), "13 авг 2026");
assert.equal(formatEconomicReleaseDate(publishTime, "en"), "13 Aug 2026");
assert.equal(formatEconomicReleaseDateTime(publishTime, "en"), "13 Aug 2026 12:30 UTC");
assert.equal(formatEconomicReleaseDateTime(publishTime, "ru"), "13 авг 2026 12:30 UTC");
assert.equal(formatEconomicReleaseDate("not-a-date", "en"), "not-a-date");

// Every variant reads unmistakably and always against the previous value, never the forecast.
assert.equal(
  economicReleaseTitle(facts({ variant: "Increase" }), "ru"),
  "US PPI m/m, 13 авг 2026: показатель вырастет относительно -0.4%?",
);
assert.equal(
  economicReleaseTitle(facts({ variant: "Decrease" }), "ru"),
  "US PPI m/m, 13 авг 2026: показатель снизится относительно -0.4%?",
);
assert.equal(
  economicReleaseTitle(facts({ variant: "Unchanged" }), "ru"),
  "US PPI m/m, 13 авг 2026: показатель не изменится относительно -0.4%?",
);
assert.equal(
  economicReleaseTitle(facts({ variant: "Increase" }), "en"),
  "US PPI m/m, 13 Aug 2026: will the reading rise above -0.4%?",
);
assert.equal(
  economicReleaseTitle(facts({ variant: "Decrease" }), "en"),
  "US PPI m/m, 13 Aug 2026: will the reading fall below -0.4%?",
);
assert.equal(
  economicReleaseTitle(facts({ variant: "Unchanged" }), "en"),
  "US PPI m/m, 13 Aug 2026: will the reading stay equal to -0.4%?",
);

const titles = (["Increase", "Decrease", "Unchanged"] as const).flatMap((variant) => [
  economicReleaseTitle(facts({ variant }), "ru"),
  economicReleaseTitle(facts({ variant }), "en"),
]);
assert.equal(new Set(titles).size, titles.length);

assert.equal(economicReleaseVariantLabel("Increase", "ru"), "Рост");
assert.equal(economicReleaseVariantLabel("Decrease", "en"), "Decrease");
assert.equal(economicReleaseVariantLabel("Unchanged", "ru"), "Без изменений");

assert.equal(economicReleaseFamilyEyebrow("ru"), "Экономический релиз");
assert.equal(economicReleaseFamilyEyebrow("en"), "Economic release");
assert.equal(economicReleaseEyebrow(facts(), "ru"), "Экономический релиз · Рост");
assert.equal(economicReleaseEyebrow(facts(), "en"), "Economic release · Increase");

assert.equal(economicReleaseEventTitle(facts(), "ru"), "US PPI m/m — публикация 13 авг 2026");
assert.equal(economicReleaseEventTitle(facts(), "en"), "US PPI m/m — released 13 Aug 2026");

// A grouped event already names the indicator and date, so the row only states this variant's Yes condition.
assert.equal(economicReleaseRowLabel(facts({ variant: "Increase" }), "ru"), "Вырастет относительно -0.4%");
assert.equal(economicReleaseRowLabel(facts({ variant: "Decrease" }), "ru"), "Снизится относительно -0.4%");
assert.equal(economicReleaseRowLabel(facts({ variant: "Unchanged" }), "ru"), "Не изменится относительно -0.4%");
assert.equal(economicReleaseRowLabel(facts({ variant: "Increase" }), "en"), "Rise above -0.4%");
assert.equal(economicReleaseRowLabel(facts({ variant: "Decrease" }), "en"), "Fall below -0.4%");
assert.equal(economicReleaseRowLabel(facts({ variant: "Unchanged" }), "en"), "Stay equal to -0.4%");
for (const locale of ["ru", "en"] as const) {
  const row = economicReleaseRowLabel(facts(), locale);
  assert.ok(!row.includes("PPI"), "the grouped row does not repeat the indicator");
  assert.ok(!row.includes("13"), "the grouped row does not repeat the publication date");
  assert.ok(row.includes("-0.4%"), "the grouped row still names the frozen previous value");
}

for (const locale of ["ru", "en"] as const) {
  const description = economicReleaseDescription(facts(), locale);
  assert.ok(description.includes("-0.3%"), "the description states the forecast");
  assert.ok(description.includes("-0.4%"), "the description states the previous value");

  const rules = economicReleaseRules(facts(), closesAt, locale);
  assert.equal(rules.length, 8);
  const earlyCutoff = economicReleaseRules(facts(), "2026-08-13T12:03:00Z", locale);
  assert.ok(earlyCutoff.some(rule => rule.includes("12:03 UTC")));
  assert.ok(earlyCutoff.every(rule => !/five minutes|пять минут/i.test(rule)));
  assert.ok(rules.every((rule) => rule.trim().length > 0));
  assert.ok(rules.some((rule) => rule.includes("-0.4%")), "the rules name the frozen previous value");
  assert.ok(
    rules.some((rule) => /never used|в расчёте не участвует/.test(rule)),
    "the rules say the forecast is not used",
  );
  assert.ok(
    rules.some((rule) => /frozen when the market is created|зафиксировано при создании рынка/.test(rule)),
    "the rules say the previous value is frozen",
  );
  assert.ok(
    rules.some((rule) => rule.includes("12:25 UTC")),
    "the rules state when order acceptance ends",
  );
  assert.ok(
    rules.some((rule) => rule.includes("0.05")),
    "the rules quote the exact frozen tolerance rather than an abstract one",
  );
}

// Event detail copy comes from structured facts, never from the backend's authored mixed-language description.
assert.equal(
  localizedEconomicReleaseEventDescription(facts(), "Will US PPI be higher? Служебный текст.", "ru"),
  economicReleaseDescription(facts(), "ru"),
);
assert.equal(
  localizedEconomicReleaseEventDescription(facts(), "Служебный текст", "en"),
  economicReleaseDescription(facts(), "en"),
);
assert.equal(localizedEconomicReleaseEventDescription(null, "Manual event copy", "en"), "Manual event copy");

// Before publication there is nothing to report; afterwards the direction is stated explicitly.
assert.equal(economicReleaseActualLabel(facts(), "ru"), null);
assert.equal(economicReleaseActualLabel(facts({ actualValueRaw: "0.0%", result: null }), "ru"), null);
assert.equal(
  economicReleaseActualLabel(facts({ actualValueRaw: "0.0%", result: "Up" }), "ru"),
  "Факт 0.0% — выше предыдущего -0.4%",
);
assert.equal(
  economicReleaseActualLabel(facts({ actualValueRaw: "-0.5%", result: "Down" }), "en"),
  "Actual -0.5% — lower than the previous -0.4%",
);
assert.equal(
  economicReleaseActualLabel(facts({ actualValueRaw: "-0.4%", result: "Unchanged" }), "en"),
  "Actual -0.4% — equal to the previous -0.4%",
);
assert.deepEqual(
  economicReleaseActualEvidence(facts({ actualValueRaw: "0.0%", result: "Up" }), "ru"),
  {
    label: "Опубликованное значение",
    value: "Факт 0.0% — выше предыдущего -0.4%",
  },
);
assert.deepEqual(
  economicReleaseActualEvidence(facts({ actualValueRaw: "-0.5%", result: "Down" }), "en"),
  {
    label: "Published reading",
    value: "Actual -0.5% — lower than the previous -0.4%",
  },
);
assert.equal(economicReleaseActualEvidence(facts(), "ru"), null);

console.log("economic-release-copy tests passed");
