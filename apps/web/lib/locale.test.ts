import assert from "node:assert/strict";
import { legacyLocaleCookieName, localeCookieName, parseLocale, readPrefixedCookie, readStoredLocale } from "./locale";

assert.equal(localeCookieName, "premarex_locale");
assert.equal(legacyLocaleCookieName, "qanta_locale");
assert.equal(parseLocale("en"), "en");
assert.equal(parseLocale("ru"), "ru");
assert.equal(parseLocale(undefined), "ru");

const cookies: Record<string, string | undefined> = {};
assert.equal(readStoredLocale((name) => cookies[name]), "ru");

cookies.qanta_locale = "en";
assert.equal(readStoredLocale((name) => cookies[name]), "en");

cookies.premarex_locale = "ru";
assert.equal(readStoredLocale((name) => cookies[name]), "ru");

assert.equal(readPrefixedCookie("qanta_locale=en; premarex_theme=light", "qanta_locale"), "en");
assert.equal(readPrefixedCookie("premarex_locale=en", "qanta_locale"), undefined);

console.log("locale tests passed");
