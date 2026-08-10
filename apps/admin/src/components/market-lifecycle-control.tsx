"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { AdminClientApiError, changeMarketLifecycle } from "@/lib/admin-client-api";
import type { MarketLifecycleAction, MarketStatus } from "@/lib/admin-types";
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
  const [status, setStatus] = useState(initialStatus);
  const [pending, setPending] = useState<MarketLifecycleAction | null>(null);
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const primary = nextAction[status];
  const canClose = status === "open" || status === "suspended";

  const run = async (action: MarketLifecycleAction) => {
    if (action === "close" && !window.confirm("Закрыть рынок и снять все открытые ордера?")) return;
    setPending(action);
    setFeedback(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else await changeMarketLifecycle(marketId, action);
      setStatus(resultingStatus[action]);
      setFeedback({ tone: "success", text: mockMode ? "Mock lifecycle обновлён" : "Статус рынка обновлён" });
      if (!mockMode) router.refresh();
    } catch (error) {
      setFeedback({ tone: "error", text: error instanceof AdminClientApiError ? error.message : "Не удалось изменить статус рынка" });
    } finally {
      setPending(null);
    }
  };

  return (
    <div className="lifecycle-control">
      {feedback ? <small className={`inline-feedback inline-feedback--${feedback.tone}`}>{feedback.text}</small> : null}
      {primary ? <button className="button button--secondary" type="button" onClick={() => void run(primary.action)} disabled={pending !== null}>{pending === primary.action ? <span className="button-spinner button-spinner--dark" /> : <Icon name={primary.icon} width={16} height={16} />} {pending === primary.action ? "Выполняем…" : primary.label}</button> : null}
      {canClose ? <button className="button button--danger" type="button" onClick={() => void run("close")} disabled={pending !== null}>{pending === "close" ? <span className="button-spinner" /> : <Icon name="lock" width={16} height={16} />} Закрыть</button> : null}
    </div>
  );
}
