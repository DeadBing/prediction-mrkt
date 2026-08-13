import { pick, type Locale } from "./locale";

export function displayOutcomeTitle(title: string, locale: Locale): string {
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
    return pick(locale, "Нет", "No");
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
    return pick(locale, "Да", "Yes");
  }
  return title;
}
