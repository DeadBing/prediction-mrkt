import assert from "node:assert/strict";
import { defaultTheme, parseTheme, themeCookieName } from "./theme";

assert.equal(themeCookieName, "premarex_theme");
assert.equal(defaultTheme, "dark");
assert.equal(parseTheme("light"), "light");
assert.equal(parseTheme("dark"), "dark");
assert.equal(parseTheme(undefined), "dark");
assert.equal(parseTheme(null), "dark");
assert.equal(parseTheme("LIGHT"), "dark");
assert.equal(parseTheme(""), "dark");

console.log("theme tests passed");
