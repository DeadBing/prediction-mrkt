import assert from "node:assert/strict";
import {
  discoveryMarketMatchesQuery,
  discoveryMarketRowLabel,
  groupedEventEyebrow,
  groupedMarketRowLabel,
  marketOutcomeHref,
} from "./grouped-market-copy";
import type { EconomicReleaseFacts } from "./economic-release-copy";
import type { FootballMatchFacts } from "./football-copy";
import { homeSnapshot } from "./mock-data";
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

const football: FootballMatchFacts = {
  variant: "Home",
  sportKey: "soccer_germany_bundesliga",
  leagueTitleEn: "Bundesliga",
  leagueTitleRu: "Бундеслига",
  homeTeam: "Bayern Munich",
  awayTeam: "Borussia Dortmund",
  commenceTime: "2026-09-12T16:30:00.000Z",
  externalEventId: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
  probabilitySource: "ConsensusOdds",
  homeScore: null,
  awayScore: null,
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
assert.equal(
  groupedMarketRowLabel({ title: "Победит ли Bayern Munich в матче с Borussia Dortmund?", footballMatch: football }, "en"),
  "Bayern Munich win",
);

// A manual market has no structured facts, so the authored title is the only honest label.
assert.equal(
  groupedMarketRowLabel({ title: "Will the committee confirm the nominee?" }, "en"),
  "Will the committee confirm the nominee?",
);

assert.equal(
  groupedEventEyebrow({
    eyebrow: "Экономика · Экономический релиз · Рост",
    category: "economy",
    economicRelease: release,
  }, "en"),
  "Economy · Economic release",
);
assert.equal(
  groupedEventEyebrow({
    eyebrow: "Экономика · Экономический релиз · Рост",
    category: "economy",
    economicRelease: { ...release, variant: "Decrease" },
  }, "ru"),
  "Экономика · Экономический релиз",
);
assert.ok(!groupedEventEyebrow({
  eyebrow: "Экономика · Экономический релиз · Рост",
  category: "economy",
  economicRelease: release,
}, "ru").includes("Рост"));

assert.equal(
  groupedEventEyebrow({
    eyebrow: "Природа · Землетрясения · магнитуда",
    category: "natural",
    naturalEarthquake: earthquake,
  }, "en"),
  "Natural · Earthquakes",
);
assert.equal(
  groupedEventEyebrow({
    eyebrow: "Природа · Температура · максимум",
    category: "natural",
    naturalWeather: weather,
  }, "ru"),
  "Природа · Температура",
);
assert.equal(
  groupedEventEyebrow({
    eyebrow: "Politics · Confirmation",
    category: "politics",
  }, "en"),
  "Politics · Confirmation",
);
assert.equal(
  groupedEventEyebrow({
    eyebrow: "Спорт · Победитель матча · Хозяева",
    category: "sports",
    footballMatch: football,
  }, "en"),
  "Sports · Match winner",
);
assert.ok(!groupedEventEyebrow({
  eyebrow: "Спорт · Победитель матча · Хозяева",
  category: "sports",
  footballMatch: football,
}, "ru").includes("Хозяева"));

const searchable = {
  title: "US PPI m/m, 13 Aug 2026: will the reading rise above -0.4%?",
  eyebrow: "Economy · Economic release · Increase",
  economicRelease: release,
};
assert.equal(discoveryMarketMatchesQuery(searchable, "", "en"), true);
assert.equal(discoveryMarketMatchesQuery(searchable, "PPI", "en"), true);
assert.equal(discoveryMarketMatchesQuery(searchable, "Rise above", "en"), true);
assert.equal(discoveryMarketMatchesQuery(searchable, "вырастет относительно", "ru"), true);
assert.equal(discoveryMarketMatchesQuery(searchable, "earthquake", "en"), false);

const earthquakeSearch = {
  title: "Произойдёт ли в Японии землетрясение магнитудой 7 или выше в апреле 2026?",
  eyebrow: "Природа · Землетрясения · магнитуда",
  naturalEarthquake: earthquake,
};
assert.equal(discoveryMarketMatchesQuery(earthquakeSearch, "Магнитуда", "ru"), true);
assert.equal(discoveryMarketMatchesQuery(earthquakeSearch, "Magnitude", "en"), true);

const mockBtc = homeSnapshot.markets.find((market) => market.id === "m-btc-current");
const mockIncrease = homeSnapshot.markets.find((market) => market.id === "m-econ-increase");
const mockMagnitude = homeSnapshot.markets.find((market) => market.naturalEarthquake?.kind === "MaximumMagnitude");
const mockFootballHome = homeSnapshot.markets.find((market) => market.id === "m-fb-01-home");
assert.ok(mockBtc, "the mock BTC hourly market exists");
assert.match(discoveryMarketRowLabel(mockBtc, "ru"), /Выше 118\s500/);
assert.equal(discoveryMarketRowLabel(mockBtc, "en"), "Above 118,500");
assert.equal(discoveryMarketMatchesQuery(mockBtc, "Выше", "ru"), true);
assert.equal(discoveryMarketMatchesQuery(mockBtc, "Above", "en"), true);
assert.ok(mockIncrease, "the mock CPI increase market exists");
assert.ok(mockMagnitude, "the mock magnitude market exists");
assert.equal(discoveryMarketMatchesQuery(mockIncrease, "Вырастет", "ru"), true);
assert.equal(discoveryMarketMatchesQuery(mockIncrease, "2.4%", "ru"), true);
assert.equal(discoveryMarketMatchesQuery(mockMagnitude, "Магнитуда", "ru"), true);
assert.equal(groupedEventEyebrow(mockIncrease, "ru"), "Экономика · Экономический релиз");
assert.ok(!groupedEventEyebrow(mockIncrease, "ru").includes("Рост"));
assert.equal(groupedEventEyebrow(mockMagnitude, "ru"), "Природа · Землетрясения");
assert.ok(mockFootballHome, "the mock Bundesliga home market exists");
assert.equal(discoveryMarketRowLabel(mockFootballHome, "en"), "Bayern Munich win");
assert.equal(discoveryMarketMatchesQuery(mockFootballHome, "Bayern", "en"), true);
assert.equal(groupedEventEyebrow(mockFootballHome, "ru"), "Спорт · Победитель матча");
assert.ok(!groupedEventEyebrow(mockFootballHome, "ru").includes("Хозяева"));

assert.equal(marketOutcomeHref("m-econ-increase", "m-econ-increase-yes"), "/markets/id/m-econ-increase?outcome=m-econ-increase-yes");
assert.equal(
  marketOutcomeHref("m 1", "yes & no"),
  "/markets/id/m%201?outcome=yes%20%26%20no",
);

console.log("grouped-market-copy tests passed");
