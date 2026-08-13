import type { Locale } from "./locale";

export function homeDiscoveryCopy(locale: Locale): { kicker: string; title: string } {
  return locale === "en"
    ? { kicker: "Prediction markets", title: "Current markets and events" }
    : { kicker: "Рынки прогнозов", title: "Актуальные рынки и события" };
}
