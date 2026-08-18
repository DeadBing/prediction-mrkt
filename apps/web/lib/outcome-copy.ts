import { pick, type Locale } from "./locale";

export type OutcomePolarity = "yes" | "no";

function polarityFromTitle(title: string): OutcomePolarity | null {
  const value = title.trim();
  if (
    value === "NO" ||
    value === "NOT_UP" ||
    value === "Нет / NOT_UP" ||
    value === "No / NOT_UP" ||
    value === "Нет" ||
    value === "No" ||
    /NOT[_\s-]?UP/i.test(value)
  ) {
    return "no";
  }
  if (
    value === "YES" ||
    value === "UP" ||
    value === "Да / UP" ||
    value === "Yes / UP" ||
    value === "Да" ||
    value === "Yes" ||
    /(?:^|[^A-Z_])UP(?:$|[^A-Z_])/i.test(value)
  ) {
    return "yes";
  }
  return null;
}

function polarityFromId(id: string): OutcomePolarity | null {
  const value = id.trim().toLocaleLowerCase("en");
  if (/(?:^|[-_])(?:no|not[-_]?up)$/.test(value)) return "no";
  if (/(?:^|[-_])(?:yes|up)$/.test(value)) return "yes";
  return null;
}

export function outcomePolarity(outcome: BinaryOutcomeSource): OutcomePolarity | null {
  return polarityFromTitle(outcome.shortLabel)
    ?? (outcome.label ? polarityFromTitle(outcome.label) : null)
    ?? polarityFromId(outcome.id);
}

export function displayOutcomeTitle(title: string, locale: Locale): string {
  const polarity = polarityFromTitle(title) ?? polarityFromDecision(title);
  if (polarity === "no") return pick(locale, "Нет", "No");
  if (polarity === "yes") return pick(locale, "Да", "Yes");
  return title;
}

/** Resolution evidence stores HourlyCandleDecision as Up/Down and family titles as UP/YES. */
export function displayResolutionDecision(value: string, locale: Locale): string {
  return displayOutcomeTitle(value, locale);
}

function polarityFromDecision(value: string): OutcomePolarity | null {
  const normalized = value.trim();
  if (normalized === "Up" || normalized === "UP" || normalized === "YES") return "yes";
  if (normalized === "Down" || normalized === "NOT_UP" || normalized === "NO") return "no";
  return null;
}

export type BinaryOutcomeSource = {
  id: string;
  shortLabel: string;
  label?: string;
};

/**
 * The Yes and No sides of a binary market, resolved by label or id — never by array index. A reversed payload
 * still paints the Yes chip green. Custom labels without a Yes/No identity are left unmatched.
 */
export function binaryYesNoOutcomes<T extends BinaryOutcomeSource>(outcomes: readonly T[]): {
  yes: T | undefined;
  no: T | undefined;
} {
  return {
    yes: outcomes.find((outcome) => outcomePolarity(outcome) === "yes"),
    no: outcomes.find((outcome) => outcomePolarity(outcome) === "no"),
  };
}
