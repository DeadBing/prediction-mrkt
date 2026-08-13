import assert from "node:assert/strict";
import { displayOutcomeTitle } from "./outcome-copy";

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

console.log("outcome-copy tests passed");
