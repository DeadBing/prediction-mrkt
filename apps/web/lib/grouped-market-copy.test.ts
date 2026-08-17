import assert from "node:assert/strict";
import { groupedMarketRowLabel, marketOutcomeHref } from "./grouped-market-copy";
import type { EconomicReleaseFacts } from "./economic-release-copy";
import type { NaturalEarthquakeFacts, NaturalWeatherFacts } from "./natural-copy";

const release: EconomicReleaseFacts = {
  variant: "Increase",
  country: "US",
  eventName: "PPI m/m",
  eventType: "Other",
  publishTime: "2026-08-13T12:30:00.000Z",
  forecastValueRaw: "-0.3%",
  previousValueRaw: "-0.4%",
  actualValueRaw: null,
  result: null,
  epsilon: 0.05,
};

const earthquake: NaturalEarthquakeFacts = {
  kind: "MaximumMagnitude",
  countryCode: "JP",
  countryNameEn: "Japan",
  countryNameRu: "Япония",
  countryLocativeRu: "в Японии",
  periodStart: "2026-04-01T00:00:00.000Z",
  periodEnd: "2026-05-01T00:00:00.000Z",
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
};

const weather: NaturalWeatherFacts = {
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
};

assert.equal(
  groupedMarketRowLabel({ title: "US PPI m/m, 13 авг 2026: показатель вырастет относительно -0.4%?", economicRelease: release }, "en"),
  "Rise above -0.4%",
);
assert.equal(
  groupedMarketRowLabel({ title: "Will an earthquake of magnitude 7 or higher occur in Japan in April 2026?", naturalEarthquake: earthquake }, "ru"),
  "Магнитуда 7 или выше",
);
assert.equal(
  groupedMarketRowLabel({ title: "Will the maximum temperature in Tokyo reach 34°C or higher on August 5, 2026?", naturalWeather: weather }, "en"),
  "Maximum 34°C or higher",
);

// A manual market has no structured facts, so the authored title is the only honest label.
assert.equal(
  groupedMarketRowLabel({ title: "Will the committee confirm the nominee?" }, "en"),
  "Will the committee confirm the nominee?",
);

assert.equal(marketOutcomeHref("m-econ-increase", "m-econ-increase-yes"), "/markets/id/m-econ-increase?outcome=m-econ-increase-yes");
assert.equal(
  marketOutcomeHref("m 1", "yes & no"),
  "/markets/id/m 1?outcome=yes%20%26%20no",
);

console.log("grouped-market-copy tests passed");
