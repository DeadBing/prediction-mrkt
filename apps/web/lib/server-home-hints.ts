import "server-only";

import { cookies } from "next/headers";
import { hasSessionCookie, isOnboardingHintDismissed, onboardingHintCookieName, sessionCookieName } from "./onboarding-hint";

export interface HomePresentationHints {
  onboardingHintDismissed: boolean;
  /** A session cookie is present. Presentation only: the header still verifies the session with the API. */
  sessionCookiePresent: boolean;
}

export async function getHomePresentationHints(): Promise<HomePresentationHints> {
  const store = await cookies();
  return {
    onboardingHintDismissed: isOnboardingHintDismissed(store.get(onboardingHintCookieName)?.value),
    sessionCookiePresent: hasSessionCookie(store.get(sessionCookieName)?.value),
  };
}
