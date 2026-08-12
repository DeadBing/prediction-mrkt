"use client";

import { Icon } from "@/components/icon";
import { useAdminI18n } from "@/i18n/provider";

export default function ErrorState({ reset }: { error: Error & { digest?: string }; reset: () => void }) {
  const { t } = useAdminI18n();
  return (
    <section className="route-state" role="alert">
      <span className="route-state__icon route-state__icon--error"><Icon name="flag" width={24} height={24} /></span>
      <div><h1>{t("Не удалось загрузить данные")}</h1><p>{t("Попробуйте обновить страницу.")}</p></div>
      <button className="button button--secondary" type="button" onClick={reset}><Icon name="refresh" width={16} height={16} /> {t("Повторить")}</button>
    </section>
  );
}
