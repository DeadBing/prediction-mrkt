export type EconomicReleaseLocale = "ru" | "en";

export type EconomicReleaseVariant = "Increase" | "Decrease" | "Unchanged";
export type EconomicReleaseDirection = "Up" | "Down" | "Unchanged";

/**
 * The structured facts the API reports for one variant market. Copy is composed from these values rather than
 * parsed out of the authored title, so both languages stay correct as the wording evolves.
 */
export type EconomicReleaseFacts = {
  variant: EconomicReleaseVariant;
  country: string;
  eventName: string;
  eventType: string;
  publishTime: string;
  forecastValueRaw: string;
  previousValueRaw: string;
  actualValueRaw: string | null;
  result: EconomicReleaseDirection | null;
  /** The comparison tolerance frozen when the market was created; the rules quote this exact value. */
  epsilon: number;
};

/** Prints the tolerance the way the backend authored it, without exponent notation. */
function formatEpsilon(epsilon: number): string {
  if (!Number.isFinite(epsilon)) return String(epsilon);
  return epsilon.toFixed(28).replace(/0+$/, "").replace(/\.$/, "") || "0";
}

const RU_SHORT_MONTHS = ["янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];
const EN_SHORT_MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** `US PPI m/m` — the country code in front of the untranslated indicator name. */
export function economicReleaseIndicatorLabel(facts: Pick<EconomicReleaseFacts, "country" | "eventName">): string {
  return `${facts.country} ${facts.eventName}`.trim();
}

export function formatEconomicReleaseDate(publishTime: string, locale: EconomicReleaseLocale): string {
  const parsed = new Date(publishTime);
  if (Number.isNaN(parsed.getTime())) return publishTime;
  const day = parsed.getUTCDate();
  const month = (locale === "en" ? EN_SHORT_MONTHS : RU_SHORT_MONTHS)[parsed.getUTCMonth()];
  return `${day} ${month} ${parsed.getUTCFullYear()}`;
}

export function formatEconomicReleaseDateTime(publishTime: string, locale: EconomicReleaseLocale): string {
  const parsed = new Date(publishTime);
  if (Number.isNaN(parsed.getTime())) return publishTime;
  const hours = String(parsed.getUTCHours()).padStart(2, "0");
  const minutes = String(parsed.getUTCMinutes()).padStart(2, "0");
  return `${formatEconomicReleaseDate(publishTime, locale)} ${hours}:${minutes} UTC`;
}

export function economicReleaseVariantLabel(variant: EconomicReleaseVariant, locale: EconomicReleaseLocale): string {
  if (locale === "en") {
    return variant === "Increase" ? "Increase" : variant === "Decrease" ? "Decrease" : "Unchanged";
  }
  return variant === "Increase" ? "Рост" : variant === "Decrease" ? "Снижение" : "Без изменений";
}

export function economicReleaseTitle(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string {
  const label = economicReleaseIndicatorLabel(facts);
  const date = formatEconomicReleaseDate(facts.publishTime, locale);
  if (locale === "en") {
    const movement = facts.variant === "Increase"
      ? "rise above"
      : facts.variant === "Decrease"
        ? "fall below"
        : "stay equal to";
    return `${label}, ${date}: will the reading ${movement} ${facts.previousValueRaw}?`;
  }
  const movement = facts.variant === "Increase"
    ? "вырастет"
    : facts.variant === "Decrease"
      ? "снизится"
      : "не изменится";
  return `${label}, ${date}: показатель ${movement} относительно ${facts.previousValueRaw}?`;
}

/** The family name without a variant, used on a grouped event that lists every variant as its own row. */
export function economicReleaseFamilyEyebrow(locale: EconomicReleaseLocale): string {
  return locale === "en" ? "Economic release" : "Экономический релиз";
}

/** The eyebrow shown above the title in lists and on the market page. */
export function economicReleaseEyebrow(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string {
  return `${economicReleaseFamilyEyebrow(locale)} · ${economicReleaseVariantLabel(facts.variant, locale)}`;
}

export function economicReleaseEventTitle(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string {
  const label = economicReleaseIndicatorLabel(facts);
  const date = formatEconomicReleaseDate(facts.publishTime, locale);
  return locale === "en" ? `${label} — released ${date}` : `${label} — публикация ${date}`;
}

/**
 * The row label inside a grouped event. The event heading already names the indicator and date, so the row only
 * states this variant's Yes condition against the frozen previous value.
 */
export function economicReleaseRowLabel(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string {
  if (locale === "en") {
    if (facts.variant === "Increase") return `Rise above ${facts.previousValueRaw}`;
    if (facts.variant === "Decrease") return `Fall below ${facts.previousValueRaw}`;
    return `Stay equal to ${facts.previousValueRaw}`;
  }
  if (facts.variant === "Increase") return `Вырастет относительно ${facts.previousValueRaw}`;
  if (facts.variant === "Decrease") return `Снизится относительно ${facts.previousValueRaw}`;
  return `Не изменится относительно ${facts.previousValueRaw}`;
}

export function economicReleaseDescription(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string {
  const label = economicReleaseIndicatorLabel(facts);
  return locale === "en"
    ? `${label} is published on ${formatEconomicReleaseDateTime(facts.publishTime, locale)}. Forecast ${facts.forecastValueRaw}, previous ${facts.previousValueRaw}. Each variant settles by comparing the actual reading with the previous value.`
    : `${label} публикуется ${formatEconomicReleaseDateTime(facts.publishTime, locale)}. Прогноз ${facts.forecastValueRaw}, предыдущее значение ${facts.previousValueRaw}. Каждый вариант рассчитывается сравнением факта с предыдущим значением.`;
}

/** Uses structured release facts instead of the authored mixed-language event description. */
export function localizedEconomicReleaseEventDescription(
  facts: EconomicReleaseFacts | null | undefined,
  authoredDescription: string | null,
  locale: EconomicReleaseLocale,
): string | null {
  return facts ? economicReleaseDescription(facts, locale) : authoredDescription;
}

/**
 * Rules shown on the market page. The decisive sentence is always that the actual reading is compared with the
 * frozen previous value and never with the forecast.
 */
export function economicReleaseRules(
  facts: EconomicReleaseFacts,
  closesAt: string,
  locale: EconomicReleaseLocale,
): string[] {
  const label = economicReleaseIndicatorLabel(facts);
  if (locale === "en") {
    const movement = facts.variant === "Increase"
      ? "strictly above"
      : facts.variant === "Decrease"
        ? "strictly below"
        : "equal to";
    return [
      `Indicator: ${label}. Published ${formatEconomicReleaseDateTime(facts.publishTime, locale)}.`,
      `Yes wins when the actual reading is ${movement} the frozen previous value ${facts.previousValueRaw}. Otherwise No wins.`,
      `The outcome compares the actual reading with the previous value ${facts.previousValueRaw}. The forecast ${facts.forecastValueRaw} is context only and is never used.`,
      "The previous value is frozen when the market is created and does not change even if the source revises it after publication.",
        `A difference smaller than ${formatEpsilon(facts.epsilon)} counts as no change, and the unchanged variant wins.`,
      `Order acceptance ends ${formatEconomicReleaseDateTime(closesAt, locale)}, five minutes before publication.`,
      "Exactly one of the three variants (increase, decrease, unchanged) settles as Yes.",
      "Source: the ForexFactory economic calendar, read through two agreeing confirmations.",
    ];
  }
  const movement = facts.variant === "Increase"
    ? "строго выше"
    : facts.variant === "Decrease"
      ? "строго ниже"
      : "равно";
  return [
    `Показатель: ${label}. Публикация ${formatEconomicReleaseDateTime(facts.publishTime, locale)}.`,
    `«Да» побеждает, если фактическое значение ${movement} зафиксированного предыдущего значения ${facts.previousValueRaw}. Иначе побеждает «Нет».`,
    `Результат определяется сравнением факта с предыдущим значением ${facts.previousValueRaw}. Прогноз ${facts.forecastValueRaw} приведён только как контекст и в расчёте не участвует.`,
    "Предыдущее значение зафиксировано при создании рынка и не меняется, даже если источник пересмотрит его после публикации.",
    `Разница меньше ${formatEpsilon(facts.epsilon)} считается отсутствием изменения: в этом случае побеждает вариант «без изменений».`,
    `Приём заявок прекращается ${formatEconomicReleaseDateTime(closesAt, locale)}, за пять минут до публикации.`,
    "Ровно один из трёх вариантов (рост, снижение, без изменений) получает «Да».",
    "Источник: экономический календарь ForexFactory, прочитанный двумя совпавшими подтверждениями.",
  ];
}

/** The published reading, once the source has confirmed it. */
export function economicReleaseActualLabel(facts: EconomicReleaseFacts, locale: EconomicReleaseLocale): string | null {
  if (!facts.actualValueRaw || !facts.result) return null;
  const direction = facts.result;
  const movement = direction === "Up"
    ? locale === "en" ? "higher than" : "выше"
    : direction === "Down"
      ? locale === "en" ? "lower than" : "ниже"
      : locale === "en" ? "equal to" : "равно";
  return locale === "en"
    ? `Actual ${facts.actualValueRaw} — ${movement} the previous ${facts.previousValueRaw}`
    : `Факт ${facts.actualValueRaw} — ${movement} предыдущего ${facts.previousValueRaw}`;
}

/** One testable row for the resolved-market evidence panel. */
export function economicReleaseActualEvidence(
  facts: EconomicReleaseFacts,
  locale: EconomicReleaseLocale,
): { label: string; value: string } | null {
  const value = economicReleaseActualLabel(facts, locale);
  return value ? {
    label: locale === "en" ? "Published reading" : "Опубликованное значение",
    value,
  } : null;
}
