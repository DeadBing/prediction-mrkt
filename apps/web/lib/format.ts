const vusdFormatter = new Intl.NumberFormat("ru-RU", {
  minimumFractionDigits: 0,
  maximumFractionDigits: 2,
});

const compactFormatter = new Intl.NumberFormat("ru-RU", {
  notation: "compact",
  maximumFractionDigits: 1,
});

export function formatPoints(value: number): string {
  return `${vusdFormatter.format(value)} VUSD`;
}

export function formatCompactPoints(value: number): string {
  return `${compactFormatter.format(value)} VUSD`;
}

export function formatSignedPoints(value: number): string {
  const sign = value > 0 ? "+" : "";
  return `${sign}${vusdFormatter.format(value)} VUSD`;
}

export function formatContractPrice(value: number): string {
  return `${new Intl.NumberFormat("ru-RU", { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)} VUSD`;
}

export function formatUtcInterval(start: string, end: string): string {
  const formatter = new Intl.DateTimeFormat("ru-RU", {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
    timeZone: "UTC",
  });
  return `${formatter.format(new Date(start))} — ${formatter.format(new Date(end))} UTC`;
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
