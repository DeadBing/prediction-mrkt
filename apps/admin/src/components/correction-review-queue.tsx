"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { useRouter } from "next/navigation";
import { useAdminI18n } from "@/i18n/provider";
import { AdminClientApiError, confirmResolutionCorrection, rejectResolutionCorrection } from "@/lib/admin-client-api";
import { getCurrentAdmin } from "@/lib/auth-api";
import type { ResolutionCorrectionSummary } from "@/lib/admin-types";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

const prettyJson = (value: string) => {
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
};

export function CorrectionReviewQueue({
  initialCorrections,
  mockMode,
}: {
  initialCorrections: ResolutionCorrectionSummary[];
  mockMode: boolean;
}) {
  const { locale, t } = useAdminI18n();
  const router = useRouter();
  const [corrections, setCorrections] = useState(initialCorrections);
  const [pending, setPending] = useState<{ id: string; action: "confirm" | "reject" } | null>(null);
  const [feedback, setFeedback] = useState<Record<string, string>>({});
  const [notice, setNotice] = useState<string | null>(null);
  const [currentAdminId, setCurrentAdminId] = useState<string | null>(null);
  const [identityState, setIdentityState] = useState<"loading" | "ready" | "error">(mockMode ? "ready" : "loading");

  useEffect(() => setCorrections(initialCorrections), [initialCorrections]);
  useEffect(() => {
    if (mockMode) {
      setIdentityState("ready");
      return;
    }
    let cancelled = false;
    void getCurrentAdmin().then((admin) => {
      if (!cancelled) {
        setCurrentAdminId(admin.id);
        setIdentityState("ready");
      }
    }).catch(() => {
      if (!cancelled) setIdentityState("error");
    });
    return () => { cancelled = true; };
  }, [mockMode]);

  const decide = async (correction: ResolutionCorrectionSummary, action: "confirm" | "reject") => {
    const confirmed = window.confirm(t(action === "confirm"
      ? "Подтвердить revision {revision}? Инцидент и связанные споры будут разрешены; для рассчитанного рынка возможна компенсация из казначейства."
      : "Отклонить revision {revision}? Инцидент останется открытым для нового proposal.", { revision: correction.revisionNumber }));
    if (!confirmed) return;

    setPending({ id: correction.id, action });
    setNotice(null);
    setFeedback((current) => {
      const next = { ...current };
      delete next[correction.id];
      return next;
    });
    try {
      const result = mockMode
        ? await new Promise<Pick<ResolutionCorrectionSummary, "compensationAtoms">>((resolve) => window.setTimeout(() => resolve({ compensationAtoms: 0 }), 300))
        : action === "confirm"
          ? await confirmResolutionCorrection(correction.id)
          : await rejectResolutionCorrection(correction.id);
      setCorrections((current) => current.filter((item) => item.id !== correction.id));
      setNotice(t(action === "confirm"
        ? "Revision {revision} подтверждён. Компенсация: {amount}."
        : "Revision {revision} отклонён; инцидент доступен для нового proposal.", {
        revision: correction.revisionNumber,
        amount: formatVusdFromAtoms(result.compensationAtoms, false, locale),
      }));
      router.refresh();
    } catch (error) {
      setFeedback((current) => ({
        ...current,
        [correction.id]: t(error instanceof AdminClientApiError ? error.message : "Не удалось обработать correction proposal"),
      }));
    } finally {
      setPending(null);
    }
  };

  return (
    <>
      <div className="list-toolbar correction-toolbar">
        <div>
          <Badge tone={corrections.length ? "warning" : "positive"} dot>{t("Second-admin gate")}</Badge>
          <span>{t("Предложений на проверке · {count}", { count: formatNumber(corrections.length, locale) })}</span>
        </div>
        {notice ? <span className="inline-feedback inline-feedback--success" role="status"><Icon name="check" width={14} height={14} /> {notice}</span> : <span className="correction-toolbar__hint"><Icon name="lock" width={14} height={14} /> {t("Автор proposal не может подтвердить его сам")}</span>}
      </div>
      {identityState === "error" ? <p className="inline-feedback inline-feedback--error" role="alert">{t("Не удалось проверить текущего администратора. Подтверждение отключено; обновите страницу.")}</p> : null}
      <div className="table-scroll">
        <table className="data-table correction-table">
          <thead><tr><th>{t("Revision")}</th><th>{t("Рынок и инцидент")}</th><th>{t("Тип и исход")}</th><th>{t("Payout vector")}</th><th>{t("Evidence")}</th><th>{t("Автор")}</th><th>{t("Действия")}</th></tr></thead>
          <tbody>
            {corrections.map((correction) => {
              const rowError = feedback[correction.id];
              const isPending = pending?.id === correction.id;
              const isOwnProposal = currentAdminId === correction.proposedByUserId;
              const isIdentityPending = !mockMode && identityState !== "ready";
              const confirmTitle = isOwnProposal
                ? t("Автор proposal не может подтвердить его сам")
                : isIdentityPending
                  ? t("Проверяем текущего администратора…")
                  : undefined;
              return (
                <tr key={correction.id}>
                  <td><Badge tone={correction.kind === "Correction" ? "warning" : "info"}>{t(correction.kind === "Correction" ? "Коррекция" : "Повторное подтверждение")}</Badge><strong className="correction-revision">v{formatNumber(correction.revisionNumber, locale)}</strong><small className="table-subline">{correction.id}</small></td>
                  <td><div className="correction-reference"><Link href={`/markets/${correction.marketId}`}>{t("Рынок")} · {correction.marketId}</Link><small>{t("Инцидент")} · {correction.incidentId}</small><small>{t("Baseline")} · {correction.baselineResolutionId}</small></div></td>
                  <td><strong>{t(correction.method === "Void" ? "Void рынка" : "Победивший исход")}</strong><small className="table-subline">{correction.winningOutcomeId ?? t("Равный payout всем исходам")}</small></td>
                  <td><div className="correction-payouts">{correction.payouts.map((payout) => <span key={payout.outcomeId}><code>{payout.outcomeId.slice(0, 8)}</code><strong>{formatVusdFromAtoms(payout.payoutAtoms, false, locale)}</strong></span>)}</div></td>
                  <td><div className="correction-evidence"><p>{correction.reason}</p><details><summary>{t("JSON evidence")}</summary><pre>{prettyJson(correction.evidenceJson)}</pre></details>{correction.sourceUrl ? <a href={correction.sourceUrl} target="_blank" rel="noreferrer">{t("Открыть источник")} <Icon name="external" width={12} height={12} /></a> : null}</div></td>
                  <td><strong><code>{correction.proposedByUserId}</code></strong><small className="table-subline"><LocalDateTime value={correction.proposedAt} /></small></td>
                  <td><div className="correction-actions"><button className="button button--primary" type="button" onClick={() => void decide(correction, "confirm")} disabled={pending !== null || isOwnProposal || isIdentityPending} title={confirmTitle}>{isPending && pending.action === "confirm" ? <span className="button-spinner" /> : <Icon name="check" width={13} height={13} />} {t("Подтвердить")}</button><button className="button button--danger" type="button" onClick={() => void decide(correction, "reject")} disabled={pending !== null}>{isPending && pending.action === "reject" ? <span className="button-spinner" /> : <Icon name="x" width={13} height={13} />} {t("Отклонить")}</button>{isOwnProposal ? <small className="table-subline">{t("Автор proposal не может подтвердить его сам")}</small> : null}{rowError ? <small className="inline-feedback inline-feedback--error" role="alert">{rowError}</small> : null}</div></td>
                </tr>
              );
            })}
            {!corrections.length ? <tr><td colSpan={7}><div className="table-empty"><strong>{t("Нет correction proposals на подтверждение")}</strong><span>{t("Новый proposal появится после проверки открытого инцидента.")}</span></div></td></tr> : null}
          </tbody>
        </table>
      </div>
    </>
  );
}
