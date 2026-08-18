import assert from "node:assert/strict";
import { binaryYesNoOutcomes, displayOutcomeTitle, displayResolutionDecision, outcomePolarity } from "./outcome-copy";

assert.equal(displayOutcomeTitle("UP", "ru"), "Да");
assert.equal(displayOutcomeTitle("UP", "en"), "Yes");
assert.equal(displayOutcomeTitle("NOT_UP", "ru"), "Нет");
assert.equal(displayOutcomeTitle("NOT_UP", "en"), "No");
assert.equal(displayOutcomeTitle("YES", "ru"), "Да");
assert.equal(displayOutcomeTitle("YES", "en"), "Yes");
assert.equal(displayOutcomeTitle("NO", "ru"), "Нет");
assert.equal(displayOutcomeTitle("NO", "en"), "No");

assert.equal(displayOutcomeTitle("Да / UP", "ru"), "Да");
assert.equal(displayOutcomeTitle("Да / UP", "en"), "Yes");
assert.equal(displayOutcomeTitle("Yes / UP", "ru"), "Да");
assert.equal(displayOutcomeTitle("Yes / UP", "en"), "Yes");
assert.equal(displayOutcomeTitle("Нет / NOT_UP", "ru"), "Нет");
assert.equal(displayOutcomeTitle("Нет / NOT_UP", "en"), "No");
assert.equal(displayOutcomeTitle("No / NOT_UP", "ru"), "Нет");
assert.equal(displayOutcomeTitle("No / NOT_UP", "en"), "No");

assert.equal(displayOutcomeTitle("Да", "ru"), "Да");
assert.equal(displayOutcomeTitle("Да", "en"), "Yes");
assert.equal(displayOutcomeTitle("Yes", "ru"), "Да");
assert.equal(displayOutcomeTitle("Нет", "en"), "No");
assert.equal(displayOutcomeTitle("No", "ru"), "Нет");

assert.equal(displayOutcomeTitle("Candidate A", "ru"), "Candidate A");
assert.equal(displayOutcomeTitle("Rain", "en"), "Rain");
assert.equal(displayOutcomeTitle("GROUP", "en"), "GROUP");
assert.equal(displayResolutionDecision("Up", "ru"), "Да");
assert.equal(displayResolutionDecision("Down", "en"), "No");
assert.equal(outcomePolarity({ id: "m-up", shortLabel: "UP" }), "yes");

{
  const reversed = [
    { id: "m-1-no", shortLabel: "Нет", label: "Нет" },
    { id: "m-1-yes", shortLabel: "Да", label: "Да" },
  ];
  const sides = binaryYesNoOutcomes(reversed);
  assert.equal(sides.yes?.id, "m-1-yes");
  assert.equal(sides.no?.id, "m-1-no");
}

{
  const byId = [
    { id: "hourly-not-up", shortLabel: "NOT_UP", label: "NOT_UP" },
    { id: "hourly-up", shortLabel: "UP", label: "UP" },
  ];
  const sides = binaryYesNoOutcomes(byId);
  assert.equal(sides.yes?.id, "hourly-up");
  assert.equal(sides.no?.id, "hourly-not-up");
}

{
  const custom = [
    { id: "nominee-a", shortLabel: "Candidate A", label: "Candidate A" },
    { id: "nominee-b", shortLabel: "Candidate B", label: "Candidate B" },
  ];
  const sides = binaryYesNoOutcomes(custom);
  assert.equal(sides.yes, undefined);
  assert.equal(sides.no, undefined);
}

console.log("outcome-copy tests passed");
