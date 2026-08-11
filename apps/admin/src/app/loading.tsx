"use client";

import { Icon } from "@/components/icon";
import { useAdminI18n } from "@/i18n/provider";

export default function Loading() {
  const { t } = useAdminI18n();
  return (
    <section className="route-state" aria-label={t("Страница загружается")} aria-busy="true">
      <span className="route-state__icon route-state__icon--loading"><Icon name="refresh" width={24} height={24} /></span>
      <div><h1>{t("Загрузка…")}</h1><p>{t("Запрашиваем актуальный серверный снимок.")}</p></div>
    </section>
  );
}
