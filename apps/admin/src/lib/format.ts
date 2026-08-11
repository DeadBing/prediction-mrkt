import type { EventStatus, MarketStatus, Tone } from "./admin-types";

export const formatVusdFromAtoms = (atoms: number, compact = false) => {
  const value = atoms / 10_000;
  const formatted = new Intl.NumberFormat("ru-RU", {
    notation: compact ? "compact" : "standard",
    maximumFractionDigits: compact ? 1 : 2,
  }).format(value);
  return `${formatted} VUSD`;
};

export const formatContractPrice = (probabilityPercent: number) =>
  `${new Intl.NumberFormat("ru-RU", { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(probabilityPercent / 100)} VUSD`;

export const formatNumber = (value: number) =>
  new Intl.NumberFormat("ru-RU").format(value);

export const formatDateTime = (value: string) => {
  const parsed = new Date(value);
  if (Number.isNaN(parsed.getTime())) return "—";
  return new Intl.DateTimeFormat("ru-RU", {
    day: "2-digit",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
  }).format(parsed);
};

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
