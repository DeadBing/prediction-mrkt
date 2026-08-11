"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { AdminClientApiError, changeMarketLifecycle } from "@/lib/admin-client-api";
import type { MarketLifecycleAction, MarketStatus } from "@/lib/admin-types";
import { useAdminI18n } from "@/i18n/provider";
import { Icon, type IconName } from "./icon";

const nextAction: Partial<Record<MarketStatus, { action: MarketLifecycleAction; label: string; icon: IconName }>> = {
  draft: { action: "schedule", label: "Запланировать", icon: "calendar" },
  scheduled: { action: "open", label: "Открыть торги", icon: "play" },
  open: { action: "suspend", label: "Приостановить", icon: "pause" },
  suspended: { action: "resume", label: "Возобновить", icon: "play" },
};

const resultingStatus: Record<MarketLifecycleAction, MarketStatus> = {
  schedule: "scheduled",
  open: "open",
  suspend: "suspended",
  resume: "open",
  close: "closed",
};

export function MarketLifecycleControl({ marketId, initialStatus, mockMode }: { marketId: string; initialStatus: MarketStatus; mockMode: boolean }) {
  const router = useRouter();
  const { t } = useAdminI18n();
  const [status, setStatus] = useState(initialStatus);
  const [reason, setReason] = useState("");
  const [pending, setPending] = useState<MarketLifecycleAction | null>(null);
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const primary = nextAction[status];
  const canClose = status === "open" || status === "suspended";
  const hasAction = Boolean(primary) || canClose;
  const normalizedReason = reason.trim();
  const reasonValid = normalizedReason.length >= 5;

  const run = async (action: MarketLifecycleAction) => {
    if (!reasonValid) {
      setFeedback({ tone: "error", text: t("Укажите содержательную причину изменения.") });
      return;
    }
    if (action === "close" && !window.confirm(t("Закрыть рынок и снять все открытые ордера?"))) return;
    setPending(action);
    setFeedback(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else await changeMarketLifecycle(marketId, action, { reason: normalizedReason });
      setStatus(resultingStatus[action]);
      setReason("");
      setFeedback({ tone: "success", text: t(mockMode ? "Mock lifecycle обновлён" : "Статус рынка обновлён") });
      if (!mockMode) router.refresh();
    } catch (error) {
      setFeedback({ tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось изменить статус рынка") });
    } finally {
      setPending(null);
    }
  };

  return (
    <div className="lifecycle-control">
      {hasAction ? <label className="admin-action-reason">
        <span>{t("Причина изменения")}</span>
        <input value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} placeholder={t("Например: источник временно недоступен")} disabled={pending !== null} />
        <small>{t("Обязательно · попадёт в системный аудит")}</small>
      </label> : <small className="muted-value">{t("Ручных lifecycle-действий для этого статуса нет.")}</small>}
      {hasAction ? <div className="lifecycle-control__actions">
        {primary ? <button className="button button--secondary" type="button" onClick={() => void run(primary.action)} disabled={pending !== null || !reasonValid}>{pending === primary.action ? <span className="button-spinner button-spinner--dark" /> : <Icon name={primary.icon} width={16} height={16} />} {t(pending === primary.action ? "Выполняем…" : primary.label)}</button> : null}
        {canClose ? <button className="button button--danger" type="button" onClick={() => void run("close")} disabled={pending !== null || !reasonValid}>{pending === "close" ? <span className="button-spinner" /> : <Icon name="lock" width={16} height={16} />} {t("Закрыть")}</button> : null}
      </div> : null}
      {feedback ? <small className={`inline-feedback inline-feedback--${feedback.tone}`} role="status">{feedback.text}</small> : null}
    </div>
  );
}
