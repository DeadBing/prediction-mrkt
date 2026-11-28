import assert from "node:assert/strict";
import {
  formatNaturalCalendarDate,
  formatNaturalDecimal,
  formatNaturalInstant,
  formatNaturalInstantDate,
  formatNaturalMonth,
  formatNaturalMonthIn,
  localizedNaturalEventDescription,
  localizedNaturalEventTitle,
  naturalConditionMetBadge,
  naturalConditionMetNote,
  naturalEarthquakeDescription,
  naturalEarthquakeEventTitle,
  naturalEarthquakeEvidence,
  naturalEarthquakeEyebrow,
  naturalEarthquakeFamilyEyebrow,
  naturalEarthquakeRowLabel,
  naturalEarthquakeRules,
  naturalEarthquakeTitle,
  naturalEvidence,
  naturalFallbackReasonLabel,
  naturalThresholdSourceLabel,
  naturalWeatherDescription,
  naturalWeatherEventTitle,
  naturalWeatherEvidence,
  naturalWeatherEyebrow,
  naturalWeatherFamilyEyebrow,
  naturalWeatherRowLabel,
  naturalWeatherRules,
  naturalWeatherTitle,
  type NaturalEarthquakeFacts,
  type NaturalWeatherFacts,
} from "./natural-copy";

// A western host time zone shifts a plain calendar date by one day whenever copy builds a Date from it, so the whole
// suite runs in one. Node applies the change to every date operation that follows.
process.env.TZ = "America/Los_Angeles";

const periodStart = "2026-04-01T00:00:00.000Z";
const periodEnd = "2026-05-01T00:00:00.000Z";
const expectedResolutionAt = "2026-05-01T12:00:00.000Z";

function earthquake(overrides: Partial<NaturalEarthquakeFacts> = {}): NaturalEarthquakeFacts {
  return {
    kind: "MaximumMagnitude",
    countryCode: "JP",
    countryNameEn: "Japan",
    countryNameRu: "Япония",
    countryLocativeRu: "в Японии",
    periodStart,
    periodEnd,
    threshold: 7,
    minimumMagnitude: 3,
    rawProbabilityBps: 4_200,
    baseProbabilityBps: 4_200,
    thresholdSource: "History",
    historyMonths: 24,
    geoVersion: "natural-earth-10m-v1",
    conditionMetAt: null,
    observedMaximumMagnitude: null,
    observedCount: null,
    result: null,
    ...overrides,
  };
}

function weather(overrides: Partial<NaturalWeatherFacts> = {}): NaturalWeatherFacts {
  return {
    kind: "MaximumTemperature",
    cityCode: "tokyo",
    cityNameEn: "Tokyo",
    cityNameRu: "Токио",
    cityLocativeRu: "в Токио",
    countryCode: "JP",
    countryNameEn: "Japan",
    countryNameRu: "Япония",
    targetDate: "2026-08-05",
    timeZoneId: "Asia/Tokyo",
    localDayStart: "2026-08-04T15:00:00.000Z",
    localDayEnd: "2026-08-05T15:00:00.000Z",
    thresholdCelsius: 34,
    forecastCelsius: 33.6,
    rawProbabilityBps: 5_800,
    baseProbabilityBps: 5_800,
    probabilitySource: "Ensemble",
    fallbackReason: "None",
    fallbackDetail: null,
    ensembleMembers: 31,
    ensembleModel: "gfs_seamless",
    actualCelsius: null,
    result: null,
    ...overrides,
  };
}

// ---------------------------------------------------------------- deterministic dates

assert.equal(formatNaturalMonth(periodStart, "en"), "April 2026");
assert.equal(formatNaturalMonth(periodStart, "ru"), "апрель 2026");
assert.equal(formatNaturalMonthIn(periodStart, "ru"), "апреле 2026");
assert.equal(formatNaturalInstantDate(periodEnd, "en"), "May 1, 2026");
assert.equal(formatNaturalInstant(expectedResolutionAt, "ru"), "1 мая 2026 12:00 UTC");
assert.equal(formatNaturalInstant(expectedResolutionAt, "en"), "May 1, 2026 12:00 UTC");
assert.equal(formatNaturalMonth("not-an-instant", "en"), "not-an-instant");

// A plain calendar day is text, never an instant: the day must not drift in either direction.
for (const locale of ["ru", "en"] as const) {
  const newYear = formatNaturalCalendarDate("2026-01-01", locale);
  assert.equal(newYear, locale === "en" ? "January 1, 2026" : "1 января 2026");
  assert.ok(!newYear.includes("December") && !newYear.includes("декабря"), "the target day never falls back a day");
  assert.ok(!newYear.includes("31"), "the target day never renders as December 31");
  assert.ok(!/\b2,|^2 /.test(newYear), "the target day never renders as the next day");
}
assert.equal(formatNaturalCalendarDate("2026-12-31", "ru"), "31 декабря 2026");
assert.equal(formatNaturalCalendarDate("2026-12-31", "en"), "December 31, 2026");
assert.equal(formatNaturalCalendarDate("2026-8-5", "en"), "2026-8-5");
assert.equal(formatNaturalCalendarDate("2026-13-01", "en"), "2026-13-01");

assert.equal(formatNaturalDecimal(7.4, "en", 1), "7.4");
assert.equal(formatNaturalDecimal(7.4, "ru", 1), "7,4");
assert.equal(formatNaturalDecimal(-3.5, "ru"), "-3,5");

// ---------------------------------------------------------------- Russian locative places
//
// The locative phrase is a contract field that already carries its own preposition, so the copy must never prepend
// another one. Both «в …» and «на …» places are covered, and no name is inflected on the client.

const philippines = earthquake({
  countryCode: "PH",
  countryNameEn: "Philippines",
  countryNameRu: "Филиппины",
  countryLocativeRu: "на Филиппинах",
});
for (const locale of ["en", "ru"] as const) {
  const rules = naturalEarthquakeRules(earthquake({ minimumMagnitude: 3.005 }), { closesAt: periodEnd, expectedResolutionAt }, locale);
  assert.ok(rules.some(rule => rule.includes(locale === "en" ? "3.005" : "3,005")));
}

const philippinesRules = naturalEarthquakeRules(philippines, { closesAt: periodEnd, expectedResolutionAt }, "ru");
for (const text of [
  naturalEarthquakeTitle(philippines, "ru"),
  naturalEarthquakeEventTitle(philippines, "ru"),
  naturalEarthquakeDescription(philippines, "ru"),
  philippinesRules[0],
]) {
  assert.ok(text.includes("на Филиппинах"), "the stored «на …» phrase is used verbatim");
}
for (const text of [...philippinesRules, naturalEarthquakeDescription(philippines, "ru")]) {
  assert.ok(!text.includes("в на Филиппинах"), "the preposition of the stored phrase is never duplicated");
  assert.ok(!text.includes("Филиппины"), "the nominative country name never reaches Russian copy");
}

// An indeclinable name and a multi-word one are reported already inflected, so no client rule can mangle them.
assert.equal(
  naturalEarthquakeEventTitle(earthquake({ countryNameRu: "США", countryLocativeRu: "в США" }), "ru"),
  "Землетрясения в США — апрель 2026",
);
assert.equal(
  naturalEarthquakeEventTitle(earthquake({ countryNameRu: "Новая Зеландия", countryLocativeRu: "в Новой Зеландии" }), "ru"),
  "Землетрясения в Новой Зеландии — апрель 2026",
);
assert.equal(
  naturalWeatherEventTitle(weather({ cityNameRu: "Москва", cityLocativeRu: "в Москве" }), "ru"),
  "Температура в Москве — 5 августа 2026",
);

// ---------------------------------------------------------------- earthquake copy

// The English questions are the product specification's wording and must stay byte-identical.
assert.equal(
  naturalEarthquakeTitle(earthquake(), "en"),
  "Will an earthquake of magnitude 7 or higher occur in Japan in April 2026?",
);
assert.equal(
  naturalEarthquakeTitle(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "en"),
  "Will 12 or more earthquakes occur in Japan in April 2026?",
);
assert.equal(
  naturalEarthquakeTitle(earthquake(), "ru"),
  "Произойдёт ли в Японии землетрясение магнитудой 7 или выше в апреле 2026?",
);
assert.equal(
  naturalEarthquakeTitle(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "ru"),
  "Произойдёт ли в Японии 12 или больше землетрясений в апреле 2026?",
);
assert.equal(
  naturalEarthquakeTitle(philippines, "ru"),
  "Произойдёт ли на Филиппинах землетрясение магнитудой 7 или выше в апреле 2026?",
);
assert.equal(naturalEarthquakeEventTitle(philippines, "ru"), "Землетрясения на Филиппинах — апрель 2026");

assert.equal(naturalEarthquakeEventTitle(earthquake(), "en"), "Earthquakes in Japan — April 2026");
assert.equal(naturalEarthquakeEventTitle(earthquake(), "ru"), "Землетрясения в Японии — апрель 2026");

// Grouped rows drop the country and month the event heading already shows.
assert.equal(naturalEarthquakeRowLabel(earthquake(), "en"), "Magnitude 7 or higher");
assert.equal(naturalEarthquakeRowLabel(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "en"), "12 or more earthquakes");
assert.equal(naturalEarthquakeRowLabel(earthquake(), "ru"), "Магнитуда 7 или выше");
assert.equal(naturalEarthquakeRowLabel(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "ru"), "12 или больше землетрясений");
assert.ok(!naturalEarthquakeRowLabel(earthquake(), "en").includes("Japan"));
assert.ok(!naturalEarthquakeRowLabel(earthquake(), "ru").includes("Япон"));

assert.equal(naturalEarthquakeFamilyEyebrow("ru"), "Землетрясения");
assert.equal(naturalEarthquakeFamilyEyebrow("en"), "Earthquakes");
assert.equal(naturalEarthquakeEyebrow(earthquake(), "ru"), "Землетрясения · магнитуда");
assert.equal(naturalEarthquakeEyebrow(earthquake({ kind: "EarthquakeCount" }), "en"), "Earthquakes · event count");

// The singular "at least one earthquake" and the plural count clause need different verb forms.
assert.ok(
  naturalEarthquakeDescription(earthquake(), "en").includes("earthquake of magnitude 7 or higher occurs inside Japan"),
  "the magnitude description agrees with its singular subject",
);
assert.ok(
  naturalEarthquakeDescription(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "en")
    .includes("12 or more earthquakes of magnitude 3.0 or higher occur inside Japan"),
  "the count description agrees with its plural subject",
);

for (const locale of ["ru", "en"] as const) {
  const description = naturalEarthquakeDescription(earthquake(), locale);
  assert.ok(description.includes("42%"), "the description states the published probability");
  assert.ok(description.includes("24"), "the description states the history length");

  const rules = naturalEarthquakeRules(earthquake(), { closesAt: periodEnd, expectedResolutionAt }, locale);
  assert.equal(rules.length, 8);
  assert.ok(rules.every((rule) => rule.trim().length > 0));
  assert.ok(rules.some((rule) => rule.includes("natural-earth-10m-v1")), "the rules name the boundary dataset");
  assert.ok(rules.some((rule) => rule.includes("3.0") || rule.includes("3,0")), "the rules quote the catalogue filter");
  assert.ok(
    rules.some((rule) => /final full-period check|итоговой проверки полного периода/.test(rule)),
    "the rules say an early Yes still waits for the final check",
  );
  assert.ok(rules.some((rule) => rule.includes("1 May 2026") || rule.includes("May 1, 2026") || rule.includes("1 мая 2026")));

  // A threshold that could not be computed from history says so instead of pretending the source was read.
  const fallbackRules = naturalEarthquakeRules(
    earthquake({ thresholdSource: "LastKnownGood" }),
    { closesAt: periodEnd, expectedResolutionAt: null },
    locale,
  );
  assert.ok(fallbackRules.some((rule) => rule.includes(naturalThresholdSourceLabel("LastKnownGood", locale))));
}

// ---------------------------------------------------------------- weather copy

assert.equal(
  naturalWeatherTitle(weather(), "en"),
  "Will the maximum temperature in Tokyo reach 34°C or higher on August 5, 2026?",
);
assert.equal(
  naturalWeatherTitle(weather({ kind: "MinimumTemperature", thresholdCelsius: 25, forecastCelsius: 25.4 }), "en"),
  "Will the minimum temperature in Tokyo fall to 25°C or lower on August 5, 2026?",
);
assert.equal(
  naturalWeatherTitle(weather(), "ru"),
  "Достигнет ли максимальная температура в Токио 34 °C или выше 5 августа 2026?",
);
assert.equal(
  naturalWeatherTitle(weather({ kind: "MinimumTemperature", thresholdCelsius: 25, forecastCelsius: 25.4 }), "ru"),
  "Опустится ли минимальная температура в Токио до 25 °C или ниже 5 августа 2026?",
);

// A frozen threshold below zero must keep its sign in both languages and on both sides of New Year.
const frost = weather({
  kind: "MinimumTemperature",
  cityCode: "berlin",
  cityNameEn: "Berlin",
  cityNameRu: "Берлин",
  cityLocativeRu: "в Берлине",
  countryCode: "DE",
  countryNameEn: "Germany",
  countryNameRu: "Германия",
  timeZoneId: "Europe/Berlin",
  targetDate: "2026-01-01",
  localDayStart: "2025-12-31T23:00:00.000Z",
  localDayEnd: "2026-01-01T23:00:00.000Z",
  thresholdCelsius: -3,
  forecastCelsius: -2.6,
});
assert.equal(
  naturalWeatherTitle(frost, "en"),
  "Will the minimum temperature in Berlin fall to -3°C or lower on January 1, 2026?",
);
assert.equal(
  naturalWeatherTitle(frost, "ru"),
  "Опустится ли минимальная температура в Берлине до -3 °C или ниже 1 января 2026?",
);
assert.equal(naturalWeatherEventTitle(frost, "en"), "Berlin Temperature — January 1, 2026");
assert.equal(naturalWeatherEventTitle(frost, "ru"), "Температура в Берлине — 1 января 2026");

assert.equal(naturalWeatherEventTitle(weather(), "en"), "Tokyo Temperature — August 5, 2026");
assert.equal(naturalWeatherEventTitle(weather(), "ru"), "Температура в Токио — 5 августа 2026");

assert.equal(naturalWeatherRowLabel(weather(), "en"), "Maximum 34°C or higher");
assert.equal(naturalWeatherRowLabel(weather({ kind: "MinimumTemperature", thresholdCelsius: 25 }), "en"), "Minimum 25°C or lower");
assert.equal(naturalWeatherRowLabel(weather(), "ru"), "Максимум 34 °C или выше");
assert.equal(naturalWeatherRowLabel(weather({ kind: "MinimumTemperature", thresholdCelsius: 25 }), "ru"), "Минимум 25 °C или ниже");
assert.equal(naturalWeatherRowLabel(frost, "en"), "Minimum -3°C or lower");
assert.ok(!naturalWeatherRowLabel(weather(), "en").includes("Tokyo"));
assert.ok(!naturalWeatherRowLabel(weather(), "ru").includes("Токио"));

assert.equal(naturalWeatherFamilyEyebrow("ru"), "Температура");
assert.equal(naturalWeatherFamilyEyebrow("en"), "Temperature");
assert.equal(naturalWeatherEyebrow(weather(), "ru"), "Температура · максимум");
assert.equal(naturalWeatherEyebrow(weather({ kind: "MinimumTemperature" }), "en"), "Temperature · minimum");

const tradingClosesAt = "2026-08-04T14:55:00.000Z";
const localDayEnd = "2026-08-05T15:00:00.000Z";
const weatherResolutionAt = "2026-08-05T21:00:00.000Z";

for (const locale of ["ru", "en"] as const) {
  const description = naturalWeatherDescription(weather(), locale);
  assert.ok(description.includes("Asia/Tokyo"), "the description names the local time zone");
  assert.ok(description.includes("58%"), "the description states the published probability");
  assert.ok(description.includes("33.6") || description.includes("33,6"), "the description states the forecast");
  assert.ok(
    description.includes(locale === "en" ? "Japan" : "Япония"),
    "the description names the country of the city",
  );

  const rules = naturalWeatherRules(
    weather(),
    { tradingClosesAt, closesAt: localDayEnd, expectedResolutionAt: weatherResolutionAt },
    locale,
  );
  assert.equal(rules.length, 7);
  assert.ok(rules.every((rule) => rule.trim().length > 0));
  assert.ok(rules.some((rule) => rule.includes("gfs_seamless")), "the rules name the ensemble model");
  assert.ok(
    rules.some((rule) => /never rounded|не округляется/.test(rule)),
    "the rules say the settlement reading is not rounded",
  );
  assert.ok(rules.some((rule) => rule.includes("14:55 UTC")), "the rules state when order acceptance ends");
  // The observed local day is quoted from the reported window, never inferred from the betting boundary.
  assert.ok(
    rules.some((rule) => rule.includes("15:00 UTC") && !rule.includes("14:55 UTC")),
    "the rules quote the reported local-day window",
  );
  assert.ok(
    rules.every((rule) => !/five minutes|пять минут|пяти минут/.test(rule)),
    "the rules no longer approximate the local day from the betting boundary",
  );

  // A fallback probability must never be presented as an ensemble estimate, and its code is localised.
  for (const reason of ["EnsembleUnavailable", "EnsembleInsufficientMembers"] as const) {
    const fallback = weather({
      probabilitySource: "Fallback",
      fallbackReason: reason,
      fallbackDetail: "ensemble endpoint returned HTTP 503",
      ensembleMembers: 0,
    });
    const fallbackRules = naturalWeatherRules(
      fallback,
      { tradingClosesAt, closesAt: localDayEnd, expectedResolutionAt: null },
      locale,
    );
    const label = naturalFallbackReasonLabel(reason, locale)!;
    assert.ok(fallbackRules.some((rule) => rule.includes(label)), "the rules localise the fallback reason code");
    assert.ok(fallbackRules.some((rule) => /declared fallback|резервное значение/.test(rule)));
    assert.ok(
      fallbackRules.every((rule) => !rule.includes(reason) && !rule.includes("HTTP 503")),
      "neither the raw code nor the provider diagnostic is shown to a reader",
    );
    const fallbackDescription = naturalWeatherDescription(fallback, locale);
    assert.ok(fallbackDescription.includes(label), "the description says why the probability is a fallback");
    assert.ok(!fallbackDescription.includes("HTTP 503"), "the provider diagnostic stays out of reader copy");
  }
}

// `None` has no reader-facing wording: an ensemble probability is simply not a fallback.
assert.equal(naturalFallbackReasonLabel("None", "ru"), null);
assert.equal(naturalFallbackReasonLabel("None", "en"), null);
assert.equal(naturalFallbackReasonLabel("EnsembleUnavailable", "ru"), "ансамбль был недоступен");
assert.equal(naturalFallbackReasonLabel("EnsembleInsufficientMembers", "en"), "the ensemble returned too few valid members");
assert.ok(
  !naturalWeatherDescription(weather(), "en").includes("fallback"),
  "an ensemble probability is never described as a fallback",
);

// ---------------------------------------------------------------- event description selection

assert.equal(
  localizedNaturalEventDescription(earthquake(), null, "Служебный текст", "ru"),
  naturalEarthquakeDescription(earthquake(), "ru"),
);
assert.equal(
  localizedNaturalEventDescription(null, weather(), "Служебный текст", "en"),
  naturalWeatherDescription(weather(), "en"),
);
assert.equal(localizedNaturalEventDescription(null, null, "Manual event copy", "en"), "Manual event copy");
assert.equal(localizedNaturalEventDescription(null, null, null, "ru"), null);

assert.equal(
  localizedNaturalEventTitle(earthquake(), null, "Землетрясения в Япония — апрель 2026", "ru"),
  "Землетрясения в Японии — апрель 2026",
);
assert.equal(localizedNaturalEventTitle(null, weather(), "Температура в Токио", "en"), "Tokyo Temperature — August 5, 2026");
assert.equal(localizedNaturalEventTitle(null, null, "Ручное событие", "en"), "Ручное событие");

// ---------------------------------------------------------------- condition already met

assert.equal(naturalConditionMetBadge(earthquake(), "ru"), null);
assert.equal(naturalConditionMetBadge(null, "ru"), null);
const conditionMet = earthquake({ conditionMetAt: "2026-04-18T09:12:00.000Z" });
for (const result of [false, true]) {
  const final = earthquake({ conditionMetAt: conditionMet.conditionMetAt, result });
  assert.equal(naturalConditionMetBadge(final, "en"), null);
  assert.equal(naturalConditionMetNote(final, "ru"), null);
}
assert.equal(naturalConditionMetBadge(conditionMet, "ru"), "Условие уже выполнено");
assert.equal(naturalConditionMetBadge(conditionMet, "en"), "Condition already met");
assert.equal(
  naturalConditionMetNote(conditionMet, "ru"),
  "Ответ «Да» определён 18 апреля 2026 09:12 UTC: рынок ещё не рассчитан, выплата произойдёт после итоговой проверки полного периода.",
);
assert.equal(
  naturalConditionMetNote(conditionMet, "en"),
  "The Yes answer was determined on April 18, 2026 09:12 UTC: the market is not settled yet, and the payout follows the final full-period check.",
);
for (const locale of ["ru", "en"] as const) {
  const note = naturalConditionMetNote(conditionMet, locale)!;
  assert.ok(
    /not settled yet|ещё не рассчитан/.test(note),
    "the note says the market is not settled",
  );
  assert.ok(
    /payout follows the final full-period check|выплата произойдёт после итоговой проверки полного периода/.test(note),
    "the note says the payout waits for the final check",
  );
}
assert.equal(naturalConditionMetNote(earthquake(), "en"), null);

// ---------------------------------------------------------------- settlement evidence

assert.equal(naturalEarthquakeEvidence(earthquake(), "ru"), null);
assert.equal(naturalEarthquakeEvidence(earthquake({ result: true }), "ru"), null);
assert.deepEqual(
  naturalEarthquakeEvidence(earthquake({ result: true, observedMaximumMagnitude: 7.4 }), "ru"),
  {
    label: "Наблюдённая максимальная магнитуда",
    value: "Магнитуда 7,4 при пороге 7 — порог достигнут",
  },
);
assert.deepEqual(
  naturalEarthquakeEvidence(earthquake({ result: false, observedMaximumMagnitude: 6.1 }), "en"),
  {
    label: "Observed maximum magnitude",
    value: "Magnitude 6.1 against a threshold of 7 — threshold not reached",
  },
);
assert.deepEqual(
  naturalEarthquakeEvidence(earthquake({ kind: "EarthquakeCount", threshold: 12, result: true, observedCount: 14 }), "ru"),
  {
    label: "Наблюдённое количество событий",
    value: "Событий: 14 при пороге 12 — порог достигнут",
  },
);
assert.deepEqual(
  naturalEarthquakeEvidence(earthquake({ kind: "EarthquakeCount", threshold: 12, result: false, observedCount: 9 }), "en"),
  {
    label: "Observed event count",
    value: "9 events against a threshold of 12 — threshold not reached",
  },
);

assert.equal(naturalWeatherEvidence(weather(), "en"), null);
assert.equal(naturalWeatherEvidence(weather({ result: true }), "en"), null);
assert.deepEqual(
  naturalWeatherEvidence(weather({ result: true, actualCelsius: 34.2 }), "ru"),
  {
    label: "Наблюдённая максимальная температура",
    value: "34,2 °C при пороге 34 °C — порог достигнут",
  },
);
// The unrounded reading decides: 33.9 does not reach a threshold of 34.
assert.deepEqual(
  naturalWeatherEvidence(weather({ result: false, actualCelsius: 33.9 }), "en"),
  {
    label: "Observed maximum temperature",
    value: "33.9°C against a threshold of 34°C — threshold not reached",
  },
);
assert.deepEqual(
  naturalWeatherEvidence(weather({ kind: "MinimumTemperature", thresholdCelsius: -3, result: true, actualCelsius: -4.2 }), "ru"),
  {
    label: "Наблюдённая минимальная температура",
    value: "-4,2 °C при пороге -3 °C — порог достигнут",
  },
);

assert.deepEqual(
  naturalEvidence(earthquake({ result: true, observedMaximumMagnitude: 7.4 }), null, "en"),
  naturalEarthquakeEvidence(earthquake({ result: true, observedMaximumMagnitude: 7.4 }), "en"),
);
assert.deepEqual(
  naturalEvidence(null, weather({ result: true, actualCelsius: 34.2 }), "ru"),
  naturalWeatherEvidence(weather({ result: true, actualCelsius: 34.2 }), "ru"),
);
assert.equal(naturalEvidence(null, null, "ru"), null);

// Every generated headline stays distinct so a reader can tell the two markets of one occurrence apart.
const headlines = [
  naturalEarthquakeTitle(earthquake(), "ru"),
  naturalEarthquakeTitle(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "ru"),
  naturalEarthquakeTitle(earthquake(), "en"),
  naturalEarthquakeTitle(earthquake({ kind: "EarthquakeCount", threshold: 12 }), "en"),
  naturalWeatherTitle(weather(), "ru"),
  naturalWeatherTitle(weather({ kind: "MinimumTemperature", thresholdCelsius: 25 }), "ru"),
  naturalWeatherTitle(weather(), "en"),
  naturalWeatherTitle(weather({ kind: "MinimumTemperature", thresholdCelsius: 25 }), "en"),
];
assert.equal(new Set(headlines).size, headlines.length);

console.log("natural-copy tests passed");
