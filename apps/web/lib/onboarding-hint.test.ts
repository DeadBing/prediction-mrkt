import assert from "node:assert/strict";
import { dismissOnboardingHintCookie, hasSessionCookie, isOnboardingHintDismissed, onboardingHintCookieName } from "./onboarding-hint";

assert.equal(isOnboardingHintDismissed("dismissed"), true);
assert.equal(isOnboardingHintDismissed(undefined), false);
assert.equal(isOnboardingHintDismissed(null), false);
assert.equal(isOnboardingHintDismissed(""), false);
assert.equal(isOnboardingHintDismissed("DISMISSED"), false);

const cookie = dismissOnboardingHintCookie();
assert.ok(cookie.startsWith(`${onboardingHintCookieName}=dismissed;`));
assert.match(cookie, /Path=\//);
assert.match(cookie, /Max-Age=31536000/);
assert.match(cookie, /SameSite=Lax/);

assert.equal(hasSessionCookie("opaque-ticket"), true);
assert.equal(hasSessionCookie(""), false);
assert.equal(hasSessionCookie(undefined), false);

console.log("onboarding-hint tests passed");
