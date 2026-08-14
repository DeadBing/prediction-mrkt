import assert from "node:assert/strict";
import { defaultTheme, legacyThemeCookieName, parseTheme, readStoredTheme, themeCookieName, themeInitScript } from "./theme";

assert.equal(themeCookieName, "premarex_theme");
assert.equal(legacyThemeCookieName, "qanta_theme");
assert.equal(defaultTheme, "dark");
assert.equal(parseTheme("light"), "light");
assert.equal(parseTheme("dark"), "dark");
assert.equal(parseTheme(undefined), "dark");
assert.equal(parseTheme(null), "dark");
assert.equal(parseTheme("LIGHT"), "dark");
assert.equal(parseTheme(""), "dark");

const cookies: Record<string, string | undefined> = {};
assert.equal(readStoredTheme((name) => cookies[name]), "dark");
cookies.qanta_theme = "light";
assert.equal(readStoredTheme((name) => cookies[name]), "light");
cookies.premarex_theme = "dark";
assert.equal(readStoredTheme((name) => cookies[name]), "dark");

assert.match(themeInitScript, /premarex_theme/);
assert.match(themeInitScript, /qanta_theme/);

console.log("theme tests passed");
