"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { AdminClientApiError, setWhiteLabelVisibility } from "@/lib/admin-client-api";
import type { WhiteLabelSummary } from "@/lib/admin-types";
import { useAdminI18n } from "@/i18n/provider";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

/**
 * The operator's site switch for one brand. It is independent of the publication status and of the domain: a
 * switched-off brand answers 404 on every public read, and switching it back on restores it exactly as it was.
 */
export function WhiteLabelVisibilityControl({ brand, mockMode }: { brand: WhiteLabelSummary; mockMode: boolean }) {
  const router = useRouter();
  const { t } = useAdminI18n();
  const [disabledAt, setDisabledAt] = useState<string | null>(brand.disabledAt);
  const [pending, setPending] = useState(false);
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const disabled = disabledAt !== null;
  const blockedAsDefault = !disabled && brand.isDefault;

  const toggle = async () => {
    const action = disabled ? "enable" : "disable";
    const question = disabled
      ? t("Включить бренд «{name}»? Его страница снова откроется посетителям.", { name: brand.name })
      : t("Отключить бренд «{name}»? Его страница, превью и тема перестанут открываться, посетители увидят «не найдено».", { name: brand.name });
    if (!window.confirm(question)) return;

    setPending(true);
    setFeedback(null);
    try {
      if (mockMode) {
        await new Promise((resolve) => window.setTimeout(resolve, 300));
        setDisabledAt(disabled ? null : new Date().toISOString());
      } else {
        const result = await setWhiteLabelVisibility(brand.id, action);
        setDisabledAt(result.disabledAt);
        router.refresh();
      }
      setFeedback({ tone: "success", text: t(disabled ? "Бренд включён" : "Бренд отключён") });
    } catch (error) {
      const message = error instanceof AdminClientApiError ? error.message : "Не удалось изменить статус бренда";
      setFeedback({ tone: "error", text: t(message) });
    } finally {
      setPending(false);
    }
  };

  return (
    <section className="panel wl-visibility">
      <div className="wl-visibility__copy">
        <div>
          <strong>{t("Статус на сайте")}</strong>
          <Badge tone={disabled ? "danger" : "positive"} dot>{t(disabled ? "Отключён" : "Включён")}</Badge>
        </div>
        <small>
          {disabled
            ? <>{t("Страница бренда сейчас не открывается: посетители видят «не найдено».")} {t("Отключён")} · <LocalDateTime value={disabledAt} /></>
            : t("Бренд открывается посетителям по своей ссылке.")}
        </small>
        {blockedAsDefault ? <small>{t("Бренд по умолчанию нельзя отключить")}</small> : null}
        {feedback ? <small className={`inline-feedback inline-feedback--${feedback.tone}`} role="status">{feedback.text}</small> : null}
      </div>
      <button
        className={`button ${disabled ? "button--primary" : "button--danger"}`}
        type="button"
        onClick={() => void toggle()}
        disabled={pending || blockedAsDefault}
      >
        {pending ? <span className="button-spinner" /> : <Icon name={disabled ? "play" : "pause"} width={16} height={16} />}
        {" "}{t(pending ? "Выполняем…" : disabled ? "Включить" : "Отключить")}
      </button>
    </section>
  );
}
