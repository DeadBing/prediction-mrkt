"use client";

import { useRouter } from "next/navigation";
import { useEffect, useState, useTransition } from "react";
import { writeLocaleCookie, type Locale } from "@/lib/locale";
import { useI18n } from "./i18n-provider";

export function LanguageSwitch({ mobile = false }: { mobile?: boolean }) {
  const { locale, t } = useI18n();
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [selected, setSelected] = useState(locale);

  useEffect(() => {
    writeLocaleCookie(locale);
  }, [locale]);

  useEffect(() => {
    if (selected === locale) return;
    writeLocaleCookie(selected);
    document.documentElement.lang = selected;
    startTransition(() => router.refresh());
  }, [locale, router, selected]);

  function select(nextLocale: Locale) {
    if (nextLocale === selected || pending) return;
    setSelected(nextLocale);
  }

  return (
    <div className={`language-switch${mobile ? " language-switch-mobile" : ""}`} role="group" aria-label={t("Выбор языка", "Language selection")} aria-busy={pending || undefined}>
      {(["ru", "en"] as const).map((item) => (
        <button
          key={item}
          type="button"
          className={selected === item ? "active" : undefined}
          aria-pressed={selected === item}
          aria-label={item === "ru" ? t("Русский", "Russian") : t("Английский", "English")}
          disabled={pending}
          onClick={() => select(item)}
        >
          {item.toUpperCase()}
        </button>
      ))}
    </div>
  );
}
