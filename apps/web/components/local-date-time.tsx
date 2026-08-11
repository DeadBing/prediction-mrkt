"use client";

import { useSyncExternalStore } from "react";

const subscribe = () => () => {};
const clientSnapshot = () => true;
const serverSnapshot = () => false;
const defaultOptions: Intl.DateTimeFormatOptions = {
  day: "numeric",
  month: "short",
  hour: "2-digit",
  minute: "2-digit",
  timeZoneName: "short",
};

export function useBrowserTimeReady(): boolean {
  return useSyncExternalStore(subscribe, clientSnapshot, serverSnapshot);
}

export function formatBrowserDateTime(
  value: string | number | Date,
  options: Intl.DateTimeFormatOptions = defaultOptions,
): string {
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? "—" : new Intl.DateTimeFormat("ru-RU", options).format(date);
}

export function LocalDateTime({
  value,
  options,
  placeholder = "—",
}: {
  value: string;
  options?: Intl.DateTimeFormatOptions;
  placeholder?: string;
}) {
  const ready = useBrowserTimeReady();
  return <time dateTime={value}>{ready ? formatBrowserDateTime(value, options) : placeholder}</time>;
}

export function LocalDateInterval({ start, end }: { start: string; end: string }) {
  const ready = useBrowserTimeReady();
  return <>{ready ? <>
    <time dateTime={start}>{formatBrowserDateTime(start)}</time>
    {" — "}
    <time dateTime={end}>{formatBrowserDateTime(end)}</time>
  </> : "—"}</>;
}
