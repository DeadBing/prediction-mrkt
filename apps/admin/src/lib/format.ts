import type { EventStatus, MarketStatus, Tone } from "./admin-types";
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
  `${new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(probabilityPercent / 100)} VUSD`;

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

export const translatedCadence = (cadence: string, t: Translate) =>
  t(cadence === "worker cycle"
    ? "цикл обработчика"
    : cadence === "worker session"
      ? "сессия обработчика"
      : cadence);
