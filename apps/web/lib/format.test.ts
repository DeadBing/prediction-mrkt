import assert from "node:assert/strict";
import { formatAtomAmount, formatContractPrice, formatContractPriceNumber } from "./format";

assert.equal(formatContractPriceNumber(0.6, "ru"), "0,60");
assert.equal(formatContractPriceNumber(0.6, "en"), "0.60");
assert.equal(formatContractPrice(0.6, "ru"), "0,60 VUSD");
assert.equal(formatContractPrice(0.2, "en"), "0.20 VUSD");
assert.equal(formatAtomAmount(1, "en"), "0.0001 VUSD");
assert.equal(formatAtomAmount(4998, "ru"), "0,4998 VUSD");

assert.equal(formatContractPriceNumber(0.5025, "en"), "0.5025");
assert.equal(formatContractPriceNumber(0.0001, "ru"), "0,0001");

console.log("format tests passed");
