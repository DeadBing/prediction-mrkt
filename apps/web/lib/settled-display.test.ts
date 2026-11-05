import assert from "node:assert/strict";
import {
  applyResolvedOutcomePresentation,
  isChallengeWindowOpen,
  isResolvedMarketStatus,
  LOSER_OUTCOME_COLOR,
  NO_OUTCOME_COLOR,
  probabilityFromPayout,
  settledOutcomeProbability,
  shouldShowConfirmedOutcomePresentation,
  WINNER_OUTCOME_COLOR,
  YES_OUTCOME_COLOR,
} from "./settled-display";
import type { Outcome } from "./types";

const yes: Outcome = {
  id: "yes-1",
  label: "Да",
  shortLabel: "YES",
  probability: 35,
  priceChange: null,
  color: "#c9ff65",
};
const no: Outcome = {
  id: "no-1",
  label: "Нет",
  shortLabel: "NO",
  probability: 65,
  priceChange: null,
  color: "#6ee7ff",
};

assert.equal(isResolvedMarketStatus("settled"), true);
assert.equal(isResolvedMarketStatus("open"), false);
assert.equal(shouldShowConfirmedOutcomePresentation("resolving", { winningOutcomeId: "no-1", payouts: [{ outcomeId: "no-1", payout: 1 }] }), true);
assert.equal(shouldShowConfirmedOutcomePresentation("resolving", null), false);
assert.equal(shouldShowConfirmedOutcomePresentation("settling", { winningOutcomeId: "no-1" }), true);
assert.equal(isChallengeWindowOpen("2026-08-18T05:03:00.000Z", 5, Date.parse("2026-08-18T05:06:00.000Z")), true);
assert.equal(isChallengeWindowOpen("2026-08-18T05:03:00.000Z", 5, Date.parse("2026-08-18T05:08:00.000Z")), false);
assert.equal(probabilityFromPayout(1), 100);
assert.equal(probabilityFromPayout(0), 0);
assert.equal(settledOutcomeProbability("yes-1", { payouts: [{ outcomeId: "yes-1", payout: 0 }] }), 0);

{
  const presented = applyResolvedOutcomePresentation([yes, no], "settled", {
    winningOutcomeId: "no-1",
    payouts: [
      { outcomeId: "yes-1", payout: 0 },
      { outcomeId: "no-1", payout: 1 },
    ],
  });
  assert.equal(presented[0].probability, 0);
  assert.equal(presented[1].probability, 100);
  assert.equal(presented[0].color, LOSER_OUTCOME_COLOR);
  assert.equal(presented[1].color, WINNER_OUTCOME_COLOR);
}

{
  const presented = applyResolvedOutcomePresentation([yes, no], "resolving", {
    winningOutcomeId: "no-1",
    payouts: [
      { outcomeId: "yes-1", payout: 0 },
      { outcomeId: "no-1", payout: 1 },
    ],
  });
  assert.equal(presented[0].probability, 0);
  assert.equal(presented[1].probability, 100);
  assert.equal(presented[0].color, LOSER_OUTCOME_COLOR);
  assert.equal(presented[1].color, WINNER_OUTCOME_COLOR);
}

{
  const presented = applyResolvedOutcomePresentation([yes, no], "open", {
    winningOutcomeId: "no-1",
    payouts: [
      { outcomeId: "yes-1", payout: 0 },
      { outcomeId: "no-1", payout: 1 },
    ],
  });
  assert.equal(presented[0].probability, 35);
  assert.equal(presented[0].color, YES_OUTCOME_COLOR);
  assert.equal(presented[1].color, NO_OUTCOME_COLOR);
}

console.log("settled-display tests passed");
