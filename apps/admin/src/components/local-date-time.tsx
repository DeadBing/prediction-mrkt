"use client";

import { useSyncExternalStore } from "react";

const formatter = new Intl.DateTimeFormat("ru-RU", {
  day: "2-digit",
  month: "short",
  hour: "2-digit",
  minute: "2-digit",
});

const subscribe = () => () => {};

export function LocalDateTime({ value }: { value: string }) {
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
