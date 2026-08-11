"use client";

import { useRouter } from "next/navigation";
import { ADMIN_LOCALE_COOKIE, type AdminLocale } from "@/i18n/core";
import { useAdminI18n } from "@/i18n/provider";

export function LocaleSwitch({ standalone = false }: { standalone?: boolean }) {
  const { locale, t } = useAdminI18n();
  const router = useRouter();

  const select = (nextLocale: AdminLocale) => {
    if (nextLocale === locale) return;
    document.cookie = `${ADMIN_LOCALE_COOKIE}=${nextLocale}; Path=/; Max-Age=31536000; SameSite=Lax`;
    router.refresh();
  };

  return (
    <div className={`locale-switch ${standalone ? "locale-switch--standalone" : ""}`} role="group" aria-label={t("Сменить язык")}>
      <button type="button" aria-pressed={locale === "ru"} title={t("Русский")} onClick={() => select("ru")}>RU</button>
      <button type="button" aria-pressed={locale === "en"} title={t("Английский")} onClick={() => select("en")}>EN</button>
    </div>
  );
}
