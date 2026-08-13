import assert from "node:assert/strict";
import { formatContractCount } from "./format";

// Russian counted nouns take three forms; a single "контрактов" would misread most counts.
assert.equal(formatContractCount(1, "ru"), "1 контракт");
assert.equal(formatContractCount(2, "ru"), "2 контракта");
assert.equal(formatContractCount(4, "ru"), "4 контракта");
assert.equal(formatContractCount(5, "ru"), "5 контрактов");
assert.equal(formatContractCount(8, "ru"), "8 контрактов");
assert.equal(formatContractCount(17, "ru"), "17 контрактов");
assert.equal(formatContractCount(26, "ru"), "26 контрактов");
assert.equal(formatContractCount(43, "ru"), "43 контракта");

// The teens keep the plural form even though they end in 1 to 4.
assert.equal(formatContractCount(11, "ru"), "11 контрактов");
assert.equal(formatContractCount(12, "ru"), "12 контрактов");
assert.equal(formatContractCount(14, "ru"), "14 контрактов");
assert.equal(formatContractCount(21, "ru"), "21 контракт");
assert.equal(formatContractCount(101, "ru"), "101 контракт");
assert.equal(formatContractCount(0, "ru"), "0 контрактов");

assert.equal(formatContractCount(1, "en"), "1 contract");
assert.equal(formatContractCount(0, "en"), "0 contracts");
assert.equal(formatContractCount(43, "en"), "43 contracts");

console.log("format tests passed");
