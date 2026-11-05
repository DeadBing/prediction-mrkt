/**
 * The one-line onboarding hint on the home page can be dismissed. The choice lives in a first-party cookie, so the
 * server renders the page without the hint once it was closed and there is no flash after hydration.
 */
export const onboardingHintCookieName = "premarex_onboarding_hint";
export const onboardingHintDismissedValue = "dismissed";

export function isOnboardingHintDismissed(value: string | null | undefined): boolean {
  return value === onboardingHintDismissedValue;
}

export function dismissOnboardingHintCookie(): string {
  return `${onboardingHintCookieName}=${onboardingHintDismissedValue}; Path=/; Max-Age=31536000; SameSite=Lax`;
}

/**
 * The session cookie issued by the API for password and Google sign-in (see docs/api-contract.md). Its presence is
 * only a hint for presentation — whether to offer "Create account" — and never an authorization decision.
 */
export const sessionCookieName = "prediction_market_session";

export function hasSessionCookie(value: string | null | undefined): boolean {
  return typeof value === "string" && value.length > 0;
}
