"use client";

import { useRouter } from "next/navigation";
import { useTransition } from "react";
import { writeLocaleCookie, type Locale } from "@/lib/locale";
import { useI18n } from "./i18n-provider";

export function LanguageSwitch({ mobile = false }: { mobile?: boolean }) {
  const { locale, t } = useI18n();
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  function select(nextLocale: Locale) {
    if (nextLocale === locale || pending) return;
    writeLocaleCookie(nextLocale);
    document.documentElement.setAttribute("lang", nextLocale);
    startTransition(() => router.refresh());
  }

  return (
    <div className={`language-switch${mobile ? " language-switch-mobile" : ""}`} role="group" aria-label={t("Выбор языка", "Language selection")} aria-busy={pending || undefined}>
      {(["ru", "en"] as const).map((item) => (
        <button
          key={item}
          type="button"
          className={locale === item ? "active" : undefined}
          aria-pressed={locale === item}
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
