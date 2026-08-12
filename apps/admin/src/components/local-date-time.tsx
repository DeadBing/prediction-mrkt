"use client";

import { useMemo, useSyncExternalStore } from "react";
import { localeTag } from "@/i18n/core";
import { useAdminI18n } from "@/i18n/provider";

const subscribe = () => () => {};

export function LocalDateTime({ value }: { value: string }) {
  const { locale } = useAdminI18n();
  const formatter = useMemo(() => new Intl.DateTimeFormat(localeTag(locale), {
    day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit",
  }), [locale]);
  const formatted = useSyncExternalStore(
    subscribe,
    () => {
      const date = new Date(value);
      return Number.isNaN(date.getTime()) ? "—" : formatter.format(date);
    },
    () => "—",
  );

  return <time dateTime={value}>{formatted}</time>;
}
