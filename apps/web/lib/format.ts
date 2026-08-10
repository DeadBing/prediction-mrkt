const pointsFormatter = new Intl.NumberFormat("ru-RU", {
  maximumFractionDigits: 0,
});

const compactFormatter = new Intl.NumberFormat("ru-RU", {
  notation: "compact",
  maximumFractionDigits: 1,
});

export function formatPoints(value: number): string {
  return `${pointsFormatter.format(value)} кр.`;
}

export function formatCompactPoints(value: number): string {
  return `${compactFormatter.format(value)} кр.`;
}

export function formatSignedPoints(value: number): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${pointsFormatter.format(value)} кр.`;
}

export function formatProbability(value: number): string {
  return `${Math.round(value)}%`;
}

export function formatSignedPercent(value: number): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${value.toFixed(1).replace(".", ",")} п.п.`;
}

export function formatMarketDate(value: string): string {
  return new Intl.DateTimeFormat("ru-RU", {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
    timeZone: "Europe/Moscow",
  }).format(new Date(value));
}

export function formatShortDate(value: string): string {
  return new Intl.DateTimeFormat("ru-RU", {
    day: "numeric",
    month: "short",
    year: "numeric",
  }).format(new Date(value));
}
