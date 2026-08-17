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

export function displayOutcomeTitle(title: string, locale: Locale): string {
  const polarity = polarityFromTitle(title);
  if (polarity === "no") return pick(locale, "Нет", "No");
  if (polarity === "yes") return pick(locale, "Да", "Yes");
  return title;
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
  const polarityOf = (outcome: T): OutcomePolarity | null =>
    polarityFromTitle(outcome.shortLabel) ?? (outcome.label ? polarityFromTitle(outcome.label) : null) ?? polarityFromId(outcome.id);

  return {
    yes: outcomes.find((outcome) => polarityOf(outcome) === "yes"),
    no: outcomes.find((outcome) => polarityOf(outcome) === "no"),
  };
}
