import type {
  EventStatus,
  MarketStatus,
  NaturalFallbackReason,
  NaturalOccurrenceStatus,
  NaturalProbabilitySource,
  NaturalThresholdSource,
  Tone,
} from "./admin-types";
import { localeTag, type AdminLocale } from "@/i18n/core";
import type { TranslationValues } from "@/i18n/core";

type Translate = (message: string, values?: TranslationValues) => string;

export const formatVusdFromAtoms = (atoms: number, compact = false, locale: AdminLocale = "ru") => {
  const value = atoms / 10_000;
  const formatted = new Intl.NumberFormat(localeTag(locale), {
    notation: compact ? "compact" : "standard",
    maximumFractionDigits: compact ? 1 : 2,
  }).format(value);
  return `${formatted} VUSD`;
};

export const formatContractPrice = (probabilityPercent: number, locale: AdminLocale = "ru") =>
  `${new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(probabilityPercent / 100)} VUSD`;

export const formatNumber = (value: number, locale: AdminLocale = "ru") =>
  new Intl.NumberFormat(localeTag(locale)).format(value);

export const marketStatus: Record<MarketStatus, { label: string; tone: Tone }> = {
  draft: { label: "Черновик", tone: "neutral" },
  scheduled: { label: "Запланирован", tone: "info" },
  open: { label: "Торгуется", tone: "positive" },
  suspended: { label: "Приостановлен", tone: "warning" },
  closing: { label: "Закрывается", tone: "warning" },
  closed: { label: "Закрыт", tone: "neutral" },
  resolution_pending: { label: "Ждёт решения", tone: "warning" },
  settling: { label: "Расчёт", tone: "info" },
  settled: { label: "Рассчитан", tone: "neutral" },
  cancelled: { label: "Отменён", tone: "danger" },
};

export const eventStatus: Record<EventStatus, { label: string; tone: Tone }> = {
  draft: { label: "Черновик", tone: "neutral" },
  scheduled: { label: "Запланировано", tone: "info" },
  live: { label: "В эфире", tone: "positive" },
  finished: { label: "Завершено", tone: "neutral" },
};

export const translatedMarketStatus = (status: MarketStatus, t: Translate) => ({
  ...marketStatus[status],
  label: t(marketStatus[status].label),
});

export const translatedEventStatus = (status: EventStatus, t: Translate) => ({
  ...eventStatus[status],
  label: t(eventStatus[status].label),
});

const jobGroupLabels: Record<string, string> = {
  Outbox: "Доставка событий",
  Lifecycle: "Жизненный цикл",
  Settlement: "Расчёты",
  Storage: "Хранилище",
  Integrity: "Целостность",
  Notifications: "Уведомления",
  Matching: "Матчинг заявок",
};

export const translatedJobGroup = (group: string, t: Translate) =>
  t(jobGroupLabels[group] ?? group);

export const naturalOccurrenceStatus: Record<NaturalOccurrenceStatus, { label: string; tone: Tone }> = {
  MarketsCreated: { label: "Рынки созданы", tone: "info" },
  AwaitingObservation: { label: "Ждёт наблюдения", tone: "warning" },
  Stalled: { label: "Остановлена", tone: "danger" },
  Resolved: { label: "Разрешена", tone: "positive" },
};

export const translatedNaturalOccurrenceStatus = (status: NaturalOccurrenceStatus, t: Translate) => ({
  ...naturalOccurrenceStatus[status],
  label: t(naturalOccurrenceStatus[status].label),
});

const naturalThresholdSourceLabels: Record<NaturalThresholdSource, string> = {
  History: "По истории источника",
  LastKnownGood: "Последний успешный расчёт",
  Default: "Резервное значение",
};

export const translatedNaturalThresholdSource = (source: NaturalThresholdSource, t: Translate) =>
  t(naturalThresholdSourceLabels[source] ?? source);

const naturalProbabilitySourceLabels: Record<NaturalProbabilitySource, string> = {
  Ensemble: "По ансамблю",
  Fallback: "Резервная вероятность",
};

export const translatedNaturalProbabilitySource = (source: NaturalProbabilitySource, t: Translate) =>
  t(naturalProbabilitySourceLabels[source] ?? source);

const naturalFallbackReasonLabels: Record<NaturalFallbackReason, string> = {
  None: "Резерв не использовался",
  EnsembleUnavailable: "Ансамбль недоступен",
  EnsembleInsufficientMembers: "Недостаточно валидных членов ансамбля",
};

/**
 * The localised reason code. The provider's own diagnostic lives in `fallbackDetail` and is shown untranslated next to
 * this label, never in place of it.
 */
export const translatedNaturalFallbackReason = (reason: NaturalFallbackReason, t: Translate) =>
  t(naturalFallbackReasonLabels[reason] ?? reason);

/** A published probability arrives in basis points; the percentage is only produced where it is displayed. */
export const formatProbabilityBps = (bps: number, locale: AdminLocale = "ru") =>
  `${new Intl.NumberFormat(localeTag(locale), { maximumFractionDigits: 2 }).format(bps / 100)}%`;

export const formatCelsius = (value: number, locale: AdminLocale = "ru") =>
  `${new Intl.NumberFormat(localeTag(locale), { maximumFractionDigits: 3 }).format(value)} °C`;

export const formatMagnitude = (value: number, locale: AdminLocale = "ru") =>
  new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 20 }).format(value);

/**
 * A target day is a plain calendar date, so it is formatted from its parsed parts in UTC. Constructing a local `Date`
 * from `2026-01-01` would render December 31 in western time zones.
 */
export const formatCalendarDate = (value: string, locale: AdminLocale = "ru") => {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value.trim());
  if (!match) return value;
  const [, year, month, day] = match;
  return new Intl.DateTimeFormat(localeTag(locale), { day: "2-digit", month: "short", year: "numeric", timeZone: "UTC" })
    .format(new Date(Date.UTC(Number(year), Number(month) - 1, Number(day))));
};

export const translatedCadence = (cadence: string, t: Translate) =>
  /^\d+ s$/.test(cadence) ? t("каждые {seconds} сек", { seconds: cadence.split(" ")[0] }) : t(cadence === "worker cycle"
    ? "цикл обработчика"
    : cadence === "worker session"
      ? "сессия обработчика"
      : cadence);
