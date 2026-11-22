"use client";

import { SiteLink as Link } from "@/components/site-link";
import { ArrowLeft, RefreshCw } from "lucide-react";
import { useEffect } from "react";
import { useI18n } from "@/components/i18n-provider";

export default function ErrorPage({ error, reset }: { error: Error & { digest?: string }; reset: () => void }) {
  const { t } = useI18n();

  useEffect(() => {
    console.error(error);
  }, [error]);

  return (
    <section className="shell not-found-page" role="alert">
      <span>{t("Ошибка загрузки", "Loading error")}</span>
      <h1>{t("Не удалось открыть этот раздел.", "This section could not be opened.")}</h1>
      <p>{t("Попробуйте повторить запрос. Если ошибка сохранится, вернитесь к списку рынков.", "Try the request again. If the error persists, return to the market list.")}</p>
      <div className="error-page-actions">
        <button className="button button-primary" type="button" onClick={reset}><RefreshCw size={18} /> {t("Повторить", "Retry")}</button>
        <Link className="button button-ghost" href="/"><ArrowLeft size={18} /> {t("К рынкам", "Back to markets")}</Link>
      </div>
    </section>
  );
}
