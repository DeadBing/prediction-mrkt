"use client";

import { useSyncExternalStore } from "react";
import { localeTag, type Locale } from "@/lib/locale";
import { useI18n } from "./i18n-provider";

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
  locale: Locale,
  options: Intl.DateTimeFormatOptions = defaultOptions,
): string {
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? "—" : new Intl.DateTimeFormat(localeTag(locale), options).format(date);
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
  const { locale } = useI18n();
  const ready = useBrowserTimeReady();
  return <time dateTime={value}>{ready ? formatBrowserDateTime(value, locale, options) : placeholder}</time>;
}

export function LocalDateInterval({ start, end }: { start: string; end: string }) {
  const { locale } = useI18n();
  const ready = useBrowserTimeReady();
  return <>{ready ? <>
    <time dateTime={start}>{formatBrowserDateTime(start, locale)}</time>
    {" — "}
    <time dateTime={end}>{formatBrowserDateTime(end, locale)}</time>
  </> : "—"}</>;
}
