export type NaturalLocale = "ru" | "en";

export type NaturalEarthquakeKind = "MaximumMagnitude" | "EarthquakeCount";
export type NaturalWeatherKind = "MaximumTemperature" | "MinimumTemperature";
export type NaturalThresholdSource = "History" | "LastKnownGood" | "Default";
export type NaturalProbabilitySource = "Ensemble" | "Fallback";
/** A stable code, so the reason a probability is a fallback can be localised instead of shown as provider prose. */
export type NaturalFallbackReason = "None" | "EnsembleUnavailable" | "EnsembleInsufficientMembers";

/**
 * The structured facts the API reports for one earthquake market. Every string a reader sees is composed from these
 * values, never parsed out of the authored Russian title, so both languages stay correct as the wording evolves.
 *
 * Probabilities stay in basis points exactly as the wire reports them: the field names keep the `Bps` suffix and the
 * conversion to a percentage happens only where the value is formatted.
 */
export type NaturalEarthquakeFacts = {
  kind: NaturalEarthquakeKind;
  countryCode: string;
  countryNameEn: string;
  countryNameRu: string;
  /** The complete Russian «в …»/«на …» phrase, preposition included, so no client inflects a country name itself. */
  countryLocativeRu: string;
  /** First instant of the traded month, as a UTC instant. */
  periodStart: string;
  /** Exclusive end of the traded month, as a UTC instant. */
  periodEnd: string;
  /** Frozen magnitude for `MaximumMagnitude`, frozen event count for `EarthquakeCount`. */
  threshold: number;
  minimumMagnitude: number;
  rawProbabilityBps: number;
  baseProbabilityBps: number;
  thresholdSource: NaturalThresholdSource;
  historyMonths: number;
  geoVersion: string;
  /** The Yes answer is already determined. This is not a settlement: payout waits for the final full-period check. */
  conditionMetAt: string | null;
  observedMaximumMagnitude: number | null;
  observedCount: number | null;
  result: boolean | null;
};

/** The structured facts the API reports for one daily temperature market. Probabilities are basis points. */
export type NaturalWeatherFacts = {
  kind: NaturalWeatherKind;
  cityCode: string;
  cityNameEn: string;
  cityNameRu: string;
  /** The complete Russian «в …» phrase, preposition included. */
  cityLocativeRu: string;
  countryCode: string;
  countryNameEn: string;
  countryNameRu: string;
  /** A local calendar day such as `2026-08-05`, never an instant. */
  targetDate: string;
  timeZoneId: string;
  /** Inclusive start of the observed local day, as a UTC instant. */
  localDayStart: string;
  /** Exclusive end of the observed local day, as a UTC instant. */
  localDayEnd: string;
  /** The frozen threshold, rounded half-up from the forecast. */
  thresholdCelsius: number;
  forecastCelsius: number;
  rawProbabilityBps: number;
  baseProbabilityBps: number;
  probabilitySource: NaturalProbabilitySource;
  /** `None` whenever the probability came from the ensemble. */
  fallbackReason: NaturalFallbackReason;
  /** The provider diagnostic behind the fallback: English prose, never localised and never a contract value. */
  fallbackDetail: string | null;
  ensembleMembers: number;
  ensembleModel: string;
  /** The unrounded settlement reading. */
  actualCelsius: number | null;
  result: boolean | null;
};

const EN_MONTHS = [
  "January", "February", "March", "April", "May", "June",
  "July", "August", "September", "October", "November", "December",
];
const RU_MONTHS_NOMINATIVE = [
  "январь", "февраль", "март", "апрель", "май", "июнь",
  "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь",
];
const RU_MONTHS_PREPOSITIONAL = [
  "январе", "феврале", "марте", "апреле", "мае", "июне",
  "июле", "августе", "сентябре", "октябре", "ноябре", "декабре",
];
const RU_MONTHS_GENITIVE = [
  "января", "февраля", "марта", "апреля", "мая", "июня",
  "июля", "августа", "сентября", "октября", "ноября", "декабря",
];

/** Reads UTC components so the server render and the first client render always agree. */
function utcParts(instant: string): { year: number; month: number; day: number; hours: number; minutes: number } | null {
  const parsed = new Date(instant);
  if (Number.isNaN(parsed.getTime())) return null;
  return {
    year: parsed.getUTCFullYear(),
    month: parsed.getUTCMonth(),
    day: parsed.getUTCDate(),
    hours: parsed.getUTCHours(),
    minutes: parsed.getUTCMinutes(),
  };
}

/** A plain calendar date is read as text: constructing a `Date` from it would shift the day in western time zones. */
function calendarParts(date: string): { year: number; month: number; day: number } | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date.trim());
  if (!match) return null;
  const [, year, month, day] = match;
  const monthIndex = Number(month) - 1;
  const dayNumber = Number(day);
  if (monthIndex < 0 || monthIndex > 11 || dayNumber < 1 || dayNumber > 31) return null;
  return { year: Number(year), month: monthIndex, day: dayNumber };
}

/** `апрель 2026` / `April 2026`, read from the UTC instant of the period start. */
export function formatNaturalMonth(periodStart: string, locale: NaturalLocale): string {
  const parts = utcParts(periodStart);
  if (!parts) return periodStart;
  const month = locale === "en" ? EN_MONTHS[parts.month] : RU_MONTHS_NOMINATIVE[parts.month];
  return `${month} ${parts.year}`;
}

/** `апреле 2026` / `April 2026` — the form a Russian sentence needs after «в». */
export function formatNaturalMonthIn(periodStart: string, locale: NaturalLocale): string {
  const parts = utcParts(periodStart);
  if (!parts) return periodStart;
  return locale === "en"
    ? `${EN_MONTHS[parts.month]} ${parts.year}`
    : `${RU_MONTHS_PREPOSITIONAL[parts.month]} ${parts.year}`;
}

/** `5 августа 2026` / `August 5, 2026` from a plain calendar date. */
export function formatNaturalCalendarDate(targetDate: string, locale: NaturalLocale): string {
  const parts = calendarParts(targetDate);
  if (!parts) return targetDate;
  return locale === "en"
    ? `${EN_MONTHS[parts.month]} ${parts.day}, ${parts.year}`
    : `${parts.day} ${RU_MONTHS_GENITIVE[parts.month]} ${parts.year}`;
}

/** `5 августа 2026` / `August 5, 2026` from a UTC instant. */
export function formatNaturalInstantDate(instant: string, locale: NaturalLocale): string {
  const parts = utcParts(instant);
  if (!parts) return instant;
  return locale === "en"
    ? `${EN_MONTHS[parts.month]} ${parts.day}, ${parts.year}`
    : `${parts.day} ${RU_MONTHS_GENITIVE[parts.month]} ${parts.year}`;
}

export function formatNaturalInstant(instant: string, locale: NaturalLocale): string {
  const parts = utcParts(instant);
  if (!parts) return instant;
  const hours = String(parts.hours).padStart(2, "0");
  const minutes = String(parts.minutes).padStart(2, "0");
  return `${formatNaturalInstantDate(instant, locale)} ${hours}:${minutes} UTC`;
}

/** Deterministic decimal rendering: the host locale is never consulted. */
export function formatNaturalDecimal(value: number, locale: NaturalLocale, fractionDigits?: number): string {
  if (!Number.isFinite(value)) return String(value);
  const fixed = fractionDigits === undefined
    ? String(value)
    : value.toFixed(fractionDigits);
  return locale === "en" ? fixed : fixed.replace(".", ",");
}

function formatMagnitude(value: number, locale: NaturalLocale): string {
  return formatNaturalDecimal(value, locale, 1);
}

function formatProbability(bps: number, locale: NaturalLocale): string {
  const percent = bps / 100;
  const text = Number.isInteger(percent) ? String(percent) : percent.toFixed(2).replace(/0+$/, "").replace(/\.$/, "");
  return `${locale === "en" ? text : text.replace(".", ",")}%`;
}

export function naturalEarthquakeKindLabel(kind: NaturalEarthquakeKind, locale: NaturalLocale): string {
  if (locale === "en") return kind === "MaximumMagnitude" ? "magnitude" : "event count";
  return kind === "MaximumMagnitude" ? "магнитуда" : "количество событий";
}

export function naturalWeatherKindLabel(kind: NaturalWeatherKind, locale: NaturalLocale): string {
  if (locale === "en") return kind === "MaximumTemperature" ? "maximum" : "minimum";
  return kind === "MaximumTemperature" ? "максимум" : "минимум";
}

export function naturalThresholdSourceLabel(source: NaturalThresholdSource, locale: NaturalLocale): string {
  if (locale === "en") {
    return source === "History"
      ? "computed from source history"
      : source === "LastKnownGood"
        ? "the source was unavailable, so the last successful calculation for this country was reused"
        : "the source was unavailable and no earlier calculation existed, so a fallback value was used";
  }
  return source === "History"
    ? "рассчитан по истории источника"
    : source === "LastKnownGood"
      ? "источник был недоступен, использован последний успешный расчёт для этой страны"
      : "источник был недоступен и предыдущего расчёта не было, использовано резервное значение";
}

export function naturalProbabilitySourceLabel(source: NaturalProbabilitySource, locale: NaturalLocale): string {
  if (locale === "en") return source === "Ensemble" ? "Ensemble" : "Fallback";
  return source === "Ensemble" ? "Ансамбль" : "Резервное значение";
}

/**
 * Why a published probability is a declared fallback rather than an ensemble estimate. The provider's own diagnostic
 * stays in `fallbackDetail` and is never shown to a reader as if it were part of the contract.
 */
export function naturalFallbackReasonLabel(reason: NaturalFallbackReason, locale: NaturalLocale): string | null {
  if (reason === "None") return null;
  if (locale === "en") {
    return reason === "EnsembleUnavailable"
      ? "the ensemble was unavailable"
      : "the ensemble returned too few valid members";
  }
  return reason === "EnsembleUnavailable"
    ? "ансамбль был недоступен"
    : "ансамбль вернул слишком мало валидных членов";
}

/** The family name without a kind, used on a grouped event that lists both questions as rows. */
export function naturalEarthquakeFamilyEyebrow(locale: NaturalLocale): string {
  return locale === "en" ? "Earthquakes" : "Землетрясения";
}

export function naturalWeatherFamilyEyebrow(locale: NaturalLocale): string {
  return locale === "en" ? "Temperature" : "Температура";
}

/** The eyebrow shown above the title in lists and on the market page. */
export function naturalEarthquakeEyebrow(facts: NaturalEarthquakeFacts, locale: NaturalLocale): string {
  return `${naturalEarthquakeFamilyEyebrow(locale)} · ${naturalEarthquakeKindLabel(facts.kind, locale)}`;
}

export function naturalWeatherEyebrow(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  return `${naturalWeatherFamilyEyebrow(locale)} · ${naturalWeatherKindLabel(facts.kind, locale)}`;
}

/** The English wording is the product specification's question and must stay byte-identical to it. */
export function naturalEarthquakeTitle(facts: NaturalEarthquakeFacts, locale: NaturalLocale): string {
  if (locale === "en") {
    const period = formatNaturalMonthIn(facts.periodStart, "en");
    return facts.kind === "MaximumMagnitude"
      ? `Will an earthquake of magnitude ${facts.threshold} or higher occur in ${facts.countryNameEn} in ${period}?`
      : `Will ${facts.threshold} or more earthquakes occur in ${facts.countryNameEn} in ${period}?`;
  }
  // The locative phrase already carries its preposition, so the sentence must not add another one.
  const where = facts.countryLocativeRu;
  const period = formatNaturalMonthIn(facts.periodStart, "ru");
  return facts.kind === "MaximumMagnitude"
    ? `Произойдёт ли ${where} землетрясение магнитудой ${facts.threshold} или выше в ${period}?`
    : `Произойдёт ли ${where} ${facts.threshold} или больше землетрясений в ${period}?`;
}

export function naturalWeatherTitle(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  if (locale === "en") {
    const date = formatNaturalCalendarDate(facts.targetDate, "en");
    return facts.kind === "MaximumTemperature"
      ? `Will the maximum temperature in ${facts.cityNameEn} reach ${facts.thresholdCelsius}°C or higher on ${date}?`
      : `Will the minimum temperature in ${facts.cityNameEn} fall to ${facts.thresholdCelsius}°C or lower on ${date}?`;
  }
  const where = facts.cityLocativeRu;
  const date = formatNaturalCalendarDate(facts.targetDate, "ru");
  return facts.kind === "MaximumTemperature"
    ? `Достигнет ли максимальная температура ${where} ${facts.thresholdCelsius} °C или выше ${date}?`
    : `Опустится ли минимальная температура ${where} до ${facts.thresholdCelsius} °C или ниже ${date}?`;
}

export function naturalEarthquakeEventTitle(facts: NaturalEarthquakeFacts, locale: NaturalLocale): string {
  return locale === "en"
    ? `Earthquakes in ${facts.countryNameEn} — ${formatNaturalMonth(facts.periodStart, "en")}`
    : `Землетрясения ${facts.countryLocativeRu} — ${formatNaturalMonth(facts.periodStart, "ru")}`;
}

export function naturalWeatherEventTitle(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  return locale === "en"
    ? `${facts.cityNameEn} Temperature — ${formatNaturalCalendarDate(facts.targetDate, "en")}`
    : `Температура ${facts.cityLocativeRu} — ${formatNaturalCalendarDate(facts.targetDate, "ru")}`;
}

/**
 * The row label inside a grouped earthquake event. The event heading already names the country and month, so the
 * row only states this market's threshold.
 */
export function naturalEarthquakeRowLabel(facts: NaturalEarthquakeFacts, locale: NaturalLocale): string {
  if (locale === "en") {
    return facts.kind === "MaximumMagnitude"
      ? `Magnitude ${facts.threshold} or higher`
      : `${facts.threshold} or more earthquakes`;
  }
  return facts.kind === "MaximumMagnitude"
    ? `Магнитуда ${facts.threshold} или выше`
    : `${facts.threshold} или больше землетрясений`;
}

/**
 * The row label inside a grouped temperature event. The event heading already names the city and day, so the row
 * only states this market's threshold.
 */
export function naturalWeatherRowLabel(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  if (locale === "en") {
    return facts.kind === "MaximumTemperature"
      ? `Maximum ${facts.thresholdCelsius}°C or higher`
      : `Minimum ${facts.thresholdCelsius}°C or lower`;
  }
  return facts.kind === "MaximumTemperature"
    ? `Максимум ${facts.thresholdCelsius} °C или выше`
    : `Минимум ${facts.thresholdCelsius} °C или ниже`;
}

/** The event heading for whichever natural family the event's first market belongs to. */
export function localizedNaturalEventTitle(
  earthquake: NaturalEarthquakeFacts | null | undefined,
  weather: NaturalWeatherFacts | null | undefined,
  authoredTitle: string,
  locale: NaturalLocale,
): string {
  if (earthquake) return naturalEarthquakeEventTitle(earthquake, locale);
  if (weather) return naturalWeatherEventTitle(weather, locale);
  return authoredTitle;
}

export function naturalEarthquakeDescription(facts: NaturalEarthquakeFacts, locale: NaturalLocale): string {
  const condition = facts.kind === "MaximumMagnitude"
    ? locale === "en"
      ? `at least one earthquake of magnitude ${facts.threshold} or higher`
      : `хотя бы одно землетрясение магнитудой ${facts.threshold} или выше`
    : locale === "en"
      ? `${facts.threshold} or more earthquakes of magnitude ${formatMagnitude(facts.minimumMagnitude, locale)} or higher`
      : `${facts.threshold} или больше землетрясений магнитудой не ниже ${formatMagnitude(facts.minimumMagnitude, locale)}`;
  if (locale === "en") {
    const occurrence = facts.kind === "MaximumMagnitude" ? `${condition} occurs` : `${condition} occur`;
    return `Yes wins when ${occurrence} inside ${facts.countryNameEn} between `
      + `${formatNaturalInstant(facts.periodStart, locale)} and ${formatNaturalInstant(facts.periodEnd, locale)}. `
      + `The threshold is the rounded median of ${facts.historyMonths} completed calendar months `
      + `(${naturalThresholdSourceLabel(facts.thresholdSource, locale)}) and never changes after publication. `
      + `The published initial probability is ${formatProbability(facts.baseProbabilityBps, locale)}.`;
  }
  return `«Да» побеждает, если ${condition} произойдёт ${facts.countryLocativeRu} `
    + `в период с ${formatNaturalInstant(facts.periodStart, locale)} до ${formatNaturalInstant(facts.periodEnd, locale)}. `
    + `Порог — округлённая медиана ${facts.historyMonths} завершённых календарных месяцев `
    + `(${naturalThresholdSourceLabel(facts.thresholdSource, locale)}), после публикации он не меняется. `
    + `Опубликованная стартовая вероятность: ${formatProbability(facts.baseProbabilityBps, locale)}.`;
}

export function naturalWeatherDescription(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  const date = formatNaturalCalendarDate(facts.targetDate, locale);
  if (locale === "en") {
    const comparison = facts.kind === "MaximumTemperature"
      ? `the actual maximum air temperature in ${facts.cityNameEn} (${facts.countryNameEn}) is ${facts.thresholdCelsius}°C or higher`
      : `the actual minimum air temperature in ${facts.cityNameEn} (${facts.countryNameEn}) is ${facts.thresholdCelsius}°C or lower`;
    return `Yes wins when ${comparison} on ${date} in the city's local time (${facts.timeZoneId}). `
      + `The threshold is the ${formatNaturalDecimal(facts.forecastCelsius, locale)}°C forecast rounded half-up and frozen at publication; `
      + "the settlement reading itself is never rounded. "
      + `The published initial probability is ${formatProbability(facts.baseProbabilityBps, locale)}${naturalFallbackNote(facts, locale)}.`;
  }
  const comparison = facts.kind === "MaximumTemperature"
    ? `фактическая максимальная температура воздуха ${facts.cityLocativeRu} (${facts.countryNameRu}) окажется не ниже ${facts.thresholdCelsius} °C`
    : `фактическая минимальная температура воздуха ${facts.cityLocativeRu} (${facts.countryNameRu}) окажется не выше ${facts.thresholdCelsius} °C`;
  return `«Да» побеждает, если ${comparison} за ${date} по местному времени города (${facts.timeZoneId}). `
    + `Порог получен округлением прогноза ${formatNaturalDecimal(facts.forecastCelsius, locale)} °C по правилу «половина вверх» и зафиксирован при публикации; `
    + "фактическое значение при расчёте не округляется. "
    + `Опубликованная стартовая вероятность: ${formatProbability(facts.baseProbabilityBps, locale)}${naturalFallbackNote(facts, locale)}.`;
}

/**
 * Appended wherever a published probability is quoted, so a fallback is never read as an ensemble estimate. Empty for
 * an ensemble probability.
 */
function naturalFallbackNote(facts: NaturalWeatherFacts, locale: NaturalLocale): string {
  const reason = naturalFallbackReasonLabel(facts.fallbackReason, locale);
  if (facts.probabilitySource === "Ensemble" || !reason) return "";
  return locale === "en"
    ? ` — a declared fallback, not an ensemble estimate (${reason})`
    : ` — это объявленное резервное значение, а не ансамблевая оценка (${reason})`;
}

/**
 * Event copy comes from the structured facts of the event's first market, because the backend authors the event title
 * and description in Russian only.
 */
export function localizedNaturalEventDescription(
  earthquake: NaturalEarthquakeFacts | null | undefined,
  weather: NaturalWeatherFacts | null | undefined,
  authoredDescription: string | null,
  locale: NaturalLocale,
): string | null {
  if (earthquake) return naturalEarthquakeDescription(earthquake, locale);
  if (weather) return naturalWeatherDescription(weather, locale);
  return authoredDescription;
}

export function naturalEarthquakeRules(
  facts: NaturalEarthquakeFacts,
  timing: { closesAt: string; expectedResolutionAt: string | null },
  locale: NaturalLocale,
): string[] {
  const minimum = formatMagnitude(facts.minimumMagnitude, locale);
  const finalCheck = timing.expectedResolutionAt;
  if (locale === "en") {
    return [
      facts.kind === "MaximumMagnitude"
        ? `Yes wins when at least one earthquake of magnitude ${facts.threshold} or higher occurs inside ${facts.countryNameEn} between ${formatNaturalInstant(facts.periodStart, locale)} and ${formatNaturalInstant(facts.periodEnd, locale)}. Otherwise No wins.`
        : `Yes wins when ${facts.threshold} or more earthquakes of magnitude ${minimum} or higher occur inside ${facts.countryNameEn} between ${formatNaturalInstant(facts.periodStart, locale)} and ${formatNaturalInstant(facts.periodEnd, locale)}. Otherwise No wins.`,
      `Only events of type "earthquake" with magnitude ${minimum} or higher are counted, and each event is counted once by its source identifier.`,
      `The country is decided by the epicentre coordinates against the ${facts.geoVersion} country boundaries; the source's place text is never used.`,
      `The threshold is the rounded median of ${facts.historyMonths} completed calendar months (${naturalThresholdSourceLabel(facts.thresholdSource, locale)}) and does not change after publication.`,
      `Initial probability from history: ${formatProbability(facts.rawProbabilityBps, locale)}; published after the 5%–95% clamp: ${formatProbability(facts.baseProbabilityBps, locale)}.`,
      `Order acceptance stays open until ${formatNaturalInstant(timing.closesAt, locale)}.`,
      finalCheck
        ? `The full period is checked again no earlier than ${formatNaturalInstant(finalCheck, locale)}, and the market settles after that check.`
        : "The full period is checked again after the month ends, and the market settles after that check.",
      "An early Yes is recorded and published as soon as it happens, but the payout only follows the final full-period check.",
    ];
  }
  return [
    facts.kind === "MaximumMagnitude"
      ? `«Да» побеждает, если хотя бы одно землетрясение магнитудой ${facts.threshold} или выше произойдёт ${facts.countryLocativeRu} в период с ${formatNaturalInstant(facts.periodStart, locale)} до ${formatNaturalInstant(facts.periodEnd, locale)}. Иначе побеждает «Нет».`
      : `«Да» побеждает, если ${facts.countryLocativeRu} произойдёт ${facts.threshold} или больше землетрясений магнитудой не ниже ${minimum} в период с ${formatNaturalInstant(facts.periodStart, locale)} до ${formatNaturalInstant(facts.periodEnd, locale)}. Иначе побеждает «Нет».`,
    `Учитываются только события типа «earthquake» магнитудой не ниже ${minimum}; каждое событие учитывается один раз по идентификатору источника.`,
    `Страна определяется по координатам эпицентра и границам стран из набора ${facts.geoVersion}; поле place источника не используется.`,
    `Порог — округлённая медиана ${facts.historyMonths} завершённых календарных месяцев (${naturalThresholdSourceLabel(facts.thresholdSource, locale)}); после публикации он не меняется.`,
    `Исходная вероятность «Да» по истории: ${formatProbability(facts.rawProbabilityBps, locale)}; опубликованная после ограничения 5–95%: ${formatProbability(facts.baseProbabilityBps, locale)}.`,
    `Приём заявок открыт до ${formatNaturalInstant(timing.closesAt, locale)}.`,
    finalCheck
      ? `Итоговая проверка полного периода выполняется не ранее ${formatNaturalInstant(finalCheck, locale)}, после чего рынок рассчитывается.`
      : "Итоговая проверка полного периода выполняется после окончания месяца, после чего рынок рассчитывается.",
    "Досрочное выполнение условия фиксируется и публикуется сразу, но выплата происходит только после итоговой проверки полного периода.",
  ];
}

export function naturalWeatherRules(
  facts: NaturalWeatherFacts,
  timing: { tradingClosesAt: string | null; closesAt: string; expectedResolutionAt: string | null },
  locale: NaturalLocale,
): string[] {
  const date = formatNaturalCalendarDate(facts.targetDate, locale);
  const forecast = formatNaturalDecimal(facts.forecastCelsius, locale);
  const acceptanceEndsAt = timing.tradingClosesAt ?? timing.closesAt;
  // The observed local day is reported by the API, so the rules quote it exactly instead of inferring it.
  const dayStart = formatNaturalInstant(facts.localDayStart, locale);
  const dayEnd = formatNaturalInstant(facts.localDayEnd, locale);
  const reason = naturalFallbackReasonLabel(facts.fallbackReason, locale);
  if (locale === "en") {
    return [
      facts.kind === "MaximumTemperature"
        ? `Yes wins when the actual maximum air temperature in ${facts.cityNameEn} (${facts.countryNameEn}) on ${date} in the city's local time (${facts.timeZoneId}) is ${facts.thresholdCelsius}°C or higher. Otherwise No wins.`
        : `Yes wins when the actual minimum air temperature in ${facts.cityNameEn} (${facts.countryNameEn}) on ${date} in the city's local time (${facts.timeZoneId}) is ${facts.thresholdCelsius}°C or lower. Otherwise No wins.`,
      `The observed local day runs from ${dayStart} to ${dayEnd}.`,
      `The threshold is the ${forecast}°C forecast rounded half-up and does not change after publication.`,
      "The settlement reading is never rounded: 33.9°C does not reach a 34°C threshold.",
      facts.probabilitySource === "Ensemble"
        ? `The probability comes from the ${facts.ensembleModel} ensemble (${facts.ensembleMembers} valid members): ${formatProbability(facts.rawProbabilityBps, locale)} initially, ${formatProbability(facts.baseProbabilityBps, locale)} after the 5%–95% clamp.`
        : `The published probability ${formatProbability(facts.baseProbabilityBps, locale)} is a declared fallback rather than an ensemble estimate, because ${reason ?? "the ensemble could not be used"}.`,
      `Order acceptance ends ${formatNaturalInstant(acceptanceEndsAt, locale)}, before the observed local day starts.`,
      timing.expectedResolutionAt
        ? `Settlement runs no earlier than ${formatNaturalInstant(timing.expectedResolutionAt, locale)} on the final data for the target day.`
        : "Settlement runs on the final data for the target day once the local day has ended.",
    ];
  }
  return [
    facts.kind === "MaximumTemperature"
      ? `«Да» побеждает, если фактическая максимальная температура воздуха ${facts.cityLocativeRu} (${facts.countryNameRu}) за ${date} по местному времени (${facts.timeZoneId}) окажется не ниже ${facts.thresholdCelsius} °C. Иначе побеждает «Нет».`
      : `«Да» побеждает, если фактическая минимальная температура воздуха ${facts.cityLocativeRu} (${facts.countryNameRu}) за ${date} по местному времени (${facts.timeZoneId}) окажется не выше ${facts.thresholdCelsius} °C. Иначе побеждает «Нет».`,
    `Наблюдаемые местные сутки: с ${dayStart} до ${dayEnd}.`,
    `Порог получен округлением прогноза ${forecast} °C по правилу «половина вверх» и после публикации не меняется.`,
    "Фактическая температура при расчёте не округляется: 33,9 °C не считается достижением порога 34 °C.",
    facts.probabilitySource === "Ensemble"
      ? `Вероятность рассчитана по ансамблю ${facts.ensembleModel} (${facts.ensembleMembers} валидных членов): исходная ${formatProbability(facts.rawProbabilityBps, locale)}, опубликованная после ограничения 5–95% — ${formatProbability(facts.baseProbabilityBps, locale)}.`
      : `Опубликованная вероятность ${formatProbability(facts.baseProbabilityBps, locale)} — объявленное резервное значение, а не ансамблевая оценка, потому что ${reason ?? "ансамбль не удалось использовать"}.`,
    `Приём заявок прекращается ${formatNaturalInstant(acceptanceEndsAt, locale)}, до начала наблюдаемых местных суток.`,
    timing.expectedResolutionAt
      ? `Расчёт выполняется не ранее ${formatNaturalInstant(timing.expectedResolutionAt, locale)} по итоговым данным за целевые сутки.`
      : "Расчёт выполняется по итоговым данным за целевые сутки после окончания местных суток.",
  ];
}

/**
 * The short badge for an earthquake whose Yes answer is already determined. It deliberately never says "settled":
 * the payout still waits for the final full-period check.
 */
export function naturalConditionMetBadge(
  facts: NaturalEarthquakeFacts | null | undefined,
  locale: NaturalLocale,
): string | null {
  if (!facts?.conditionMetAt) return null;
  return locale === "en" ? "Condition already met" : "Условие уже выполнено";
}

/** The sentence that explains the badge: the answer is determined, the payout is not made yet. */
export function naturalConditionMetNote(
  facts: NaturalEarthquakeFacts | null | undefined,
  locale: NaturalLocale,
): string | null {
  if (!facts?.conditionMetAt) return null;
  const at = formatNaturalInstant(facts.conditionMetAt, locale);
  return locale === "en"
    ? `The Yes answer was determined on ${at}: the market is not settled yet, and the payout follows the final full-period check.`
    : `Ответ «Да» определён ${at}: рынок ещё не рассчитан, выплата произойдёт после итоговой проверки полного периода.`;
}

/** One testable row for the resolved-market evidence panel: what the source actually reported. */
export function naturalEarthquakeEvidence(
  facts: NaturalEarthquakeFacts,
  locale: NaturalLocale,
): { label: string; value: string } | null {
  if (facts.result === null) return null;
  const reached = facts.result
    ? locale === "en" ? "threshold reached" : "порог достигнут"
    : locale === "en" ? "threshold not reached" : "порог не достигнут";
  if (facts.kind === "MaximumMagnitude") {
    if (facts.observedMaximumMagnitude === null) return null;
    return {
      label: locale === "en" ? "Observed maximum magnitude" : "Наблюдённая максимальная магнитуда",
      value: locale === "en"
        ? `Magnitude ${formatMagnitude(facts.observedMaximumMagnitude, locale)} against a threshold of ${facts.threshold} — ${reached}`
        : `Магнитуда ${formatMagnitude(facts.observedMaximumMagnitude, locale)} при пороге ${facts.threshold} — ${reached}`,
    };
  }
  if (facts.observedCount === null) return null;
  return {
    label: locale === "en" ? "Observed event count" : "Наблюдённое количество событий",
    value: locale === "en"
      ? `${facts.observedCount} events against a threshold of ${facts.threshold} — ${reached}`
      : `Событий: ${facts.observedCount} при пороге ${facts.threshold} — ${reached}`,
  };
}

export function naturalWeatherEvidence(
  facts: NaturalWeatherFacts,
  locale: NaturalLocale,
): { label: string; value: string } | null {
  if (facts.result === null || facts.actualCelsius === null) return null;
  const reached = facts.result
    ? locale === "en" ? "threshold reached" : "порог достигнут"
    : locale === "en" ? "threshold not reached" : "порог не достигнут";
  const actual = formatNaturalDecimal(facts.actualCelsius, locale);
  return {
    label: facts.kind === "MaximumTemperature"
      ? locale === "en" ? "Observed maximum temperature" : "Наблюдённая максимальная температура"
      : locale === "en" ? "Observed minimum temperature" : "Наблюдённая минимальная температура",
    value: locale === "en"
      ? `${actual}°C against a threshold of ${facts.thresholdCelsius}°C — ${reached}`
      : `${actual} °C при пороге ${facts.thresholdCelsius} °C — ${reached}`,
  };
}

/** The evidence row for whichever natural family the market belongs to. */
export function naturalEvidence(
  earthquake: NaturalEarthquakeFacts | null | undefined,
  weather: NaturalWeatherFacts | null | undefined,
  locale: NaturalLocale,
): { label: string; value: string } | null {
  if (earthquake) return naturalEarthquakeEvidence(earthquake, locale);
  if (weather) return naturalWeatherEvidence(weather, locale);
  return null;
}
