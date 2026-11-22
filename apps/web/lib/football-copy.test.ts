import assert from "node:assert/strict";
import {
  footballDescription,
  footballEventTitle,
  footballEyebrow,
  footballFamilyEyebrow,
  footballLeagueTitle,
  footballRowLabel,
  footballRules,
  footballScoreEvidence,
  footballScoreLabel,
  footballTitle,
  footballVariantLabel,
  formatFootballKickoff,
  localizedFootballEventDescription,
  type FootballMatchFacts,
} from "./football-copy";

const kickoff = "2026-09-12T16:30:00.000Z";
const tradingClosesAt = "2026-09-12T16:25:00.000Z";
const expectedResolutionAt = "2026-09-12T18:30:00.000Z";

function facts(overrides: Partial<FootballMatchFacts> = {}): FootballMatchFacts {
  return {
    variant: "Home",
    sportKey: "soccer_germany_bundesliga",
    leagueTitleEn: "Bundesliga",
    leagueTitleRu: "Бундеслига",
    homeTeam: "Bayern Munich",
    awayTeam: "Borussia Dortmund",
    commenceTime: kickoff,
    externalEventId: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
    probabilitySource: "ConsensusOdds",
    homeScore: null,
    awayScore: null,
    result: null,
    ...overrides,
  };
}

assert.equal(footballLeagueTitle(facts(), "en"), "Bundesliga");
assert.equal(footballLeagueTitle(facts(), "ru"), "Бундеслига");
assert.equal(formatFootballKickoff(kickoff, "en"), "12 Sep 2026 16:30 UTC");
assert.equal(formatFootballKickoff(kickoff, "ru"), "12 сен 2026 16:30 UTC");
assert.equal(formatFootballKickoff("not-a-date", "en"), "not-a-date");

assert.equal(footballTitle(facts({ variant: "Home" }), "ru"), "Победит ли Bayern Munich в матче с Borussia Dortmund?");
assert.equal(footballTitle(facts({ variant: "Draw" }), "ru"), "Закончится ли матч Bayern Munich — Borussia Dortmund вничью?");
assert.equal(footballTitle(facts({ variant: "Away" }), "ru"), "Победит ли Borussia Dortmund в матче с Bayern Munich?");
assert.equal(footballTitle(facts({ variant: "Home" }), "en"), "Will Bayern Munich beat Borussia Dortmund?");
assert.equal(footballTitle(facts({ variant: "Draw" }), "en"), "Will Bayern Munich vs Borussia Dortmund end in a draw?");
assert.equal(footballTitle(facts({ variant: "Away" }), "en"), "Will Borussia Dortmund beat Bayern Munich?");

const titles = (["Home", "Draw", "Away"] as const).flatMap((variant) => [
  footballTitle(facts({ variant }), "ru"),
  footballTitle(facts({ variant }), "en"),
]);
assert.equal(new Set(titles).size, titles.length);

assert.equal(footballVariantLabel("Home", "ru"), "Хозяева");
assert.equal(footballVariantLabel("Draw", "en"), "Draw");
assert.equal(footballFamilyEyebrow("ru"), "Победитель матча");
assert.equal(footballEyebrow(facts({ variant: "Away" }), "en"), "Match winner · Away");
assert.equal(footballEventTitle(facts(), "ru"), "Bayern Munich vs Borussia Dortmund — Бундеслига");
assert.equal(footballRowLabel(facts({ variant: "Home" }), "en"), "Bayern Munich win");
assert.equal(footballRowLabel(facts({ variant: "Draw" }), "ru"), "Ничья");
assert.equal(footballRowLabel(facts({ variant: "Away" }), "en"), "Borussia Dortmund win");

assert.match(footballDescription(facts(), "en"), /Exactly one of the three outcomes/);
assert.match(footballDescription(facts(), "ru"), /Ровно один из трёх исходов/);
assert.equal(localizedFootballEventDescription(null, "Manual copy", "en"), "Manual copy");
assert.match(localizedFootballEventDescription(facts(), "ignored", "en") ?? "", /Bayern Munich vs Borussia Dortmund/);

const enRules = footballRules(facts(), tradingClosesAt, expectedResolutionAt, "en");
assert.ok(enRules.some((rule) => rule.includes("Yes wins when Bayern Munich wins")));
assert.ok(enRules.some((rule) => rule.includes("Score equality belongs to DRAW")));
assert.ok(enRules.some((rule) => rule.includes("frozen consensus")));
assert.ok(enRules.some((rule) => rule.includes("never selects a winner")));
assert.ok(enRules.some(rule => rule.includes("two different administrators") && rule.includes("90 minutes")));
assert.ok(enRules.some(rule => rule.includes("live Odds API supplies only the overall score")));

const ruFallback = footballRules(facts({ variant: "Draw", probabilitySource: "Fallback" }), tradingClosesAt, expectedResolutionAt, "ru");
assert.ok(ruFallback.some((rule) => rule.includes("вничью в основное время")));
assert.ok(ruFallback.some((rule) => rule.includes("40/20/40")));
assert.ok(ruFallback.some(rule => rule.includes("два разных администратора") && rule.includes("трёх рынков")));
assert.ok(ruFallback.some(rule => rule.includes("The Odds API сообщает только итоговый счёт")));

assert.equal(footballScoreLabel(facts(), "en"), null);
assert.equal(
  footballScoreLabel(facts({ homeScore: 2, awayScore: 1, result: "Home" }), "en"),
  "Recorded score 2–1 — Bayern Munich",
);
assert.equal(
  footballScoreLabel(facts({ homeScore: 1, awayScore: 1, result: "Draw" }), "ru"),
  "Зафиксированный счёт 1:1 — Ничья",
);
assert.equal(footballScoreEvidence(facts({ homeScore: 0, awayScore: 3, result: "Away" }), "en")?.label, "Confirmed score");

console.log("football-copy tests passed");
