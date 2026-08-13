import assert from "node:assert/strict";
import { isStrongPassword, normalizeHandle, validateAuthForm } from "./auth-validation";

const valid = {
  email: "trader@example.com",
  password: "Strong-Password-1!",
  displayName: "Демо Трейдер",
  handle: "demo_trader",
};

assert.equal(validateAuthForm("register", valid), null);
assert.equal(validateAuthForm("login", valid), null);

// Empty and malformed input is caught in JavaScript rather than by the browser, so the
// message can follow the page locale.
assert.equal(validateAuthForm("login", { ...valid, email: "" }), "email_required");
assert.equal(validateAuthForm("login", { ...valid, email: "   " }), "email_required");
assert.equal(validateAuthForm("login", { ...valid, email: "trader" }), "email_invalid");
assert.equal(validateAuthForm("login", { ...valid, email: "trader@example" }), "email_invalid");
assert.equal(validateAuthForm("login", { ...valid, email: "trader @example.com" }), "email_invalid");
assert.equal(validateAuthForm("login", { ...valid, password: "" }), "password_required");

// Login must not apply registration password strength to existing accounts.
assert.equal(validateAuthForm("login", { ...valid, password: "short" }), null);
assert.equal(validateAuthForm("register", { ...valid, password: "short" }), "password_weak");

assert.equal(validateAuthForm("register", { ...valid, displayName: "A" }), "display_name_length");
assert.equal(validateAuthForm("register", { ...valid, displayName: "A".repeat(41) }), "display_name_length");
assert.equal(validateAuthForm("register", { ...valid, displayName: "AB" }), null);

assert.equal(validateAuthForm("register", { ...valid, handle: "ab" }), "handle_invalid");
assert.equal(validateAuthForm("register", { ...valid, handle: "_leading" }), "handle_invalid");
assert.equal(validateAuthForm("register", { ...valid, handle: "has space" }), "handle_invalid");
assert.equal(validateAuthForm("register", { ...valid, handle: "кириллица" }), "handle_invalid");
assert.equal(validateAuthForm("register", { ...valid, handle: "a".repeat(25) }), "handle_invalid");

// Handles are stored lowercase, so a typed uppercase handle must still pass.
assert.equal(normalizeHandle("  Demo_Trader  "), "demo_trader");
assert.equal(validateAuthForm("register", { ...valid, handle: "Demo_Trader" }), null);

assert.equal(isStrongPassword("Strong-Password-1!"), true);
assert.equal(isStrongPassword("nouppercase-1!"), false);
assert.equal(isStrongPassword("NOLOWERCASE-1!"), false);
assert.equal(isStrongPassword("NoDigits-Here!"), false);
assert.equal(isStrongPassword("NoSymbols1here"), false);
assert.equal(isStrongPassword("Short-1!"), false);

// Email is reported before the other fields so the first visible error matches the first field.
assert.equal(validateAuthForm("register", { ...valid, email: "", displayName: "A", handle: "ab" }), "email_required");

console.log("auth-validation tests passed");
