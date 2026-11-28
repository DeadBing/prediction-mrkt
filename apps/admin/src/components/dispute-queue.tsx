"use client";

import Link from "next/link";
import { isPublicSourceUrl } from "@/lib/source-url";
import { Fragment, useState } from "react";
import { useRouter } from "next/navigation";
import { useAdminI18n } from "@/i18n/provider";
import { AdminClientApiError, decideDispute, getMarketOutcomes, proposeResolutionCorrection } from "@/lib/admin-client-api";
import type { AdminDispute, DisputeStatus, Tone } from "@/lib/admin-types";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

type StatusFilter = "All" | DisputeStatus;
type DecisionAction = "accept" | "reject";

const statusConfig: Record<DisputeStatus, { label: string; tone: Tone }> = {
  PendingReview: { label: "Ожидает проверки", tone: "warning" },
  Accepted: { label: "Принят", tone: "info" },
  Rejected: { label: "Отклонён", tone: "danger" },
  Resolved: { label: "Разрешён", tone: "positive" },
};

const bondConfig: Record<AdminDispute["bondStatus"], { label: string; tone: Tone }> = {
  AwaitingDeposit: { label: "Залог отложен до восстановления", tone: "warning" },
  Reserved: { label: "В резерве", tone: "warning" },
  Released: { label: "Залог возвращён", tone: "positive" },
  Forfeited: { label: "Списан", tone: "danger" },
};

const decisionLabel = { Accept: "Принят", Reject: "Отклонён" } as const;

const isMeaningfulReason = (value: string, maximumLength = 500) => {
  const normalized = value.trim();
  return normalized.length >= 5 && normalized.length <= maximumLength && (normalized.match(/[\p{L}\p{N}]/gu)?.length ?? 0) >= 3;
};

const isJsonObject = (value: string) => {
  try {
    const parsed: unknown = JSON.parse(value);
    return typeof parsed === "object" && parsed !== null && !Array.isArray(parsed);
  } catch {
    return false;
  }
};

const formatSnapshot = (value: string) => {
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
};

export function DisputeQueue({
  initialDisputes,
  canManage,
  openIncidentIds,
  proposedCorrectionIncidentIds,
  mockMode,
}: {
  initialDisputes: AdminDispute[];
  canManage: boolean;
  openIncidentIds: string[];
  proposedCorrectionIncidentIds: string[];
  mockMode: boolean;
}) {
  const { locale, t } = useAdminI18n();
  const router = useRouter();
  const [disputes, setDisputes] = useState(initialDisputes);
  const [filter, setFilter] = useState<StatusFilter>("All");
  const [editor, setEditor] = useState<{ id: string; action: DecisionAction } | null>(null);
  const [reason, setReason] = useState("");
  const [pendingId, setPendingId] = useState<string | null>(null);
  const [outcomesLoadingId, setOutcomesLoadingId] = useState<string | null>(null);
  const [proposalPendingId, setProposalPendingId] = useState<string | null>(null);
  const [proposalEditor, setProposalEditor] = useState<{ id: string; outcomes: Array<{ outcomeId: string; title: string }> } | null>(null);
  const [proposalForm, setProposalForm] = useState({ outcome: "", reason: "", evidenceJson: "{}", sourceUrl: "" });
  const [feedback, setFeedback] = useState<Record<string, { tone: "success" | "error"; text: string }>>({});
  const visibleDisputes = disputes.filter((dispute) => filter === "All" || dispute.status === filter);
  const openIncidents = new Set(openIncidentIds);
  const proposedIncidents = new Set(proposedCorrectionIncidentIds);
  const busy = pendingId !== null || outcomesLoadingId !== null || proposalPendingId !== null;

  const [previousDisputes, setPreviousDisputes] = useState(initialDisputes);
  if (previousDisputes !== initialDisputes) {
    setPreviousDisputes(initialDisputes);
    setDisputes(initialDisputes);
  }

  const beginDecision = (id: string, action: DecisionAction) => {
    setEditor({ id, action });
    setReason("");
    setFeedback((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });
  };

  const closeEditor = () => {
    if (pendingId) return;
    setEditor(null);
    setReason("");
  };

  const closeProposal = (force = false) => {
    if (proposalPendingId && !force) return;
    setProposalEditor(null);
    setProposalForm({ outcome: "", reason: "", evidenceJson: "{}", sourceUrl: "" });
  };

  const beginProposal = async (dispute: AdminDispute) => {
    if (!dispute.incidentId) return;
    setOutcomesLoadingId(dispute.id);
    setFeedback((current) => {
      const next = { ...current };
      delete next[dispute.id];
      return next;
    });
    try {
      const market = await getMarketOutcomes(dispute.marketId);
      if (market.template === "EconomicRelease" || market.template === "FootballMatch") {
        router.push(`/markets/${encodeURIComponent(dispute.marketId)}`);
        return;
      }
      if (!market.outcomes.length) throw new Error("Market outcomes are unavailable");
      setProposalEditor({ id: dispute.id, outcomes: market.outcomes.map(({ outcomeId, title }) => ({ outcomeId, title })) });
      setProposalForm({ outcome: market.outcomes[0].outcomeId, reason: "", evidenceJson: "{}", sourceUrl: "" });
      setEditor(null);
      setReason("");
    } catch (error) {
      setFeedback((current) => ({
        ...current,
        [dispute.id]: { tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось загрузить исходы рынка") },
      }));
    } finally {
      setOutcomesLoadingId(null);
    }
  };

  const submitProposal = async (dispute: AdminDispute) => {
    const incidentId = dispute.incidentId;
    const reason = proposalForm.reason.trim();
    const evidenceJson = proposalForm.evidenceJson.trim();
    const sourceUrl = proposalForm.sourceUrl.trim();
    const isVoid = proposalForm.outcome === "__void__";
    if (!incidentId || !isMeaningfulReason(reason, 2_000) || !isJsonObject(evidenceJson) || (!!sourceUrl && !isPublicSourceUrl(sourceUrl)) || (!isVoid && !proposalForm.outcome)) {
      setFeedback((current) => ({
        ...current,
        [dispute.id]: { tone: "error", text: t("Проверьте исход, содержательную причину, JSON evidence и HTTP(S) URL источника.") },
      }));
      return;
    }

    setProposalPendingId(dispute.id);
    setFeedback((current) => {
      const next = { ...current };
      delete next[dispute.id];
      return next;
    });
    try {
      const result = await proposeResolutionCorrection(dispute.marketId, {
        incidentId,
        winningOutcomeId: isVoid ? null : proposalForm.outcome,
        void: isVoid,
        reason,
        evidenceJson,
        sourceUrl: sourceUrl || null,
      });
      closeProposal(true);
      setFeedback((current) => ({
        ...current,
        [dispute.id]: { tone: "success", text: t("Correction v{revision} предложена и ждёт второго администратора.", { revision: result.revisionNumber }) },
      }));
      router.refresh();
    } catch (error) {
      setFeedback((current) => ({
        ...current,
        [dispute.id]: { tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось создать correction proposal") },
      }));
    } finally {
      setProposalPendingId(null);
    }
  };

  const submitDecision = async (dispute: AdminDispute, action: DecisionAction) => {
    const normalizedReason = reason.trim();
    if (!isMeaningfulReason(normalizedReason)) {
      setFeedback((current) => ({
        ...current,
        [dispute.id]: { tone: "error", text: t("Причина должна содержать от 5 до 500 символов и не менее трёх букв или цифр.") },
      }));
      return;
    }

    setPendingId(dispute.id);
    setFeedback((current) => {
      const next = { ...current };
      delete next[dispute.id];
      return next;
    });

    try {
      const result = mockMode
        ? await new Promise<Pick<AdminDispute, "status" | "bondStatus">>((resolve) => window.setTimeout(() => resolve({
            status: action === "accept" ? "Accepted" : "Rejected",
            bondStatus: action === "accept" ? "Released" : "Forfeited",
          }), 350))
        : await decideDispute(dispute.id, action, normalizedReason);
      const decidedAt = new Date().toISOString();
      setDisputes((current) => current.map((item) => item.id === dispute.id ? {
        ...item,
        status: result.status,
        bondStatus: result.bondStatus,
        decision: {
          kind: action === "accept" ? "Accept" : "Reject",
          reason: normalizedReason,
          createdAt: decidedAt,
        },
      } : item));
      setEditor(null);
      setReason("");
      setFeedback((current) => ({
        ...current,
        [dispute.id]: {
          tone: "success",
          text: t(action === "accept"
            ? "Спор принят: залог возвращён, открыт инцидент корректировки."
            : "Спор отклонён: зарезервированный залог списан в казначейство."),
        },
      }));
      router.refresh();
    } catch (error) {
      setFeedback((current) => ({
        ...current,
        [dispute.id]: {
          tone: "error",
          text: t(error instanceof AdminClientApiError ? error.message : "Не удалось сохранить решение по спору"),
        },
      }));
      if (error instanceof AdminClientApiError && error.status === 409) router.refresh();
    } finally {
      setPendingId(null);
    }
  };

  const filters: StatusFilter[] = ["All", "PendingReview", "Accepted", "Rejected", "Resolved"];

  return (
    <>
      <div className="list-toolbar dispute-toolbar">
        <div className="segmented-control" aria-label={t("Фильтр статуса споров")}>
          {filters.map((status) => {
            const count = status === "All" ? disputes.length : disputes.filter((item) => item.status === status).length;
            return (
              <button
                type="button"
                className={filter === status ? "segmented-control__active" : ""}
                aria-pressed={filter === status}
                disabled={busy}
                onClick={() => { setFilter(status); closeEditor(); closeProposal(); }}
                key={status}
              >
                {t(status === "All" ? "Все" : statusConfig[status].label)} <b>{formatNumber(count, locale)}</b>
              </button>
            );
          })}
        </div>
        <span className="dispute-toolbar__hint"><Icon name="shield" width={14} height={14} /> {t("Решения защищены cookie-сессией и CSRF")}</span>
      </div>

      <div className="table-scroll">
        <table className="data-table dispute-table">
          <thead><tr><th>{t("Спор")}</th><th>{t("Основание")}</th><th>{t("Позиция при закрытии")}</th><th>{t("Залог")}</th><th>{t("Сроки")}</th><th>{t("Решение")}</th><th>{t("Действия")}</th></tr></thead>
          <tbody>
            {visibleDisputes.map((dispute) => {
              const rowFeedback = feedback[dispute.id];
              const editing = editor?.id === dispute.id;
              const proposing = proposalEditor?.id === dispute.id;
              const incidentOpen = dispute.incidentId ? openIncidents.has(dispute.incidentId) : false;
              const correctionProposed = dispute.incidentId ? proposedIncidents.has(dispute.incidentId) : false;
              return (
                <Fragment key={dispute.id}>
                  <tr>
                    <td>
                      <div className="dispute-id-cell">
                        <span><Icon name="flag" width={16} height={16} /></span>
                        <div>
                          <Badge tone={statusConfig[dispute.status].tone} dot>{t(statusConfig[dispute.status].label)}</Badge>
                          <strong>{dispute.id}</strong>
                          <small>
                            <Link href={`/markets/${dispute.marketId}`}>{t("Рынок")} {dispute.marketId.slice(0, 8)}</Link>
                            <Link href={`/events/${dispute.eventId}`}>{t("Событие")} {dispute.eventId.slice(0, 8)}</Link>
                          </small>
                        </div>
                      </div>
                    </td>
                    <td><p className="dispute-reason">{dispute.reason}</p><small className="table-subline">{t("Пользователь")} · {dispute.submittedByUserId}</small></td>
                    <td><strong>{formatNumber(dispute.eligibleQuantityAtClose, locale)} {t("контрактов")}</strong><small className="table-subline">{t("Экспозиция")} · {formatVusdFromAtoms(dispute.exposureAtomsAtClose, false, locale)}</small></td>
                    <td><strong>{formatVusdFromAtoms(dispute.bondAtoms, false, locale)}</strong><small className="table-subline"><Badge tone={bondConfig[dispute.bondStatus].tone}>{t(bondConfig[dispute.bondStatus].label)}</Badge></small></td>
                    <td><strong><LocalDateTime value={dispute.submittedAt} /></strong><small className="table-subline">{t("Окно спора до")} · <LocalDateTime value={dispute.challengeEndsAt} /></small></td>
                    <td>{dispute.decision ? <div className="dispute-existing-decision"><Badge tone={dispute.decision.kind === "Accept" ? "info" : "danger"}>{t(decisionLabel[dispute.decision.kind])}</Badge><span>{dispute.decision.reason}</span><small><LocalDateTime value={dispute.decision.createdAt} /></small></div> : dispute.status === "Resolved" ? <div className="dispute-existing-decision"><Badge tone="positive">{t("Разрешён коррекцией")}</Badge>{dispute.resolvedByResolutionId ? <small>{dispute.resolvedByResolutionId}</small> : null}</div> : <span className="muted-value">{t("Не рассмотрен")}</span>}</td>
                    <td>
                      <div className="dispute-actions">
                        {dispute.bondStatus === "AwaitingDeposit" ? <span className="muted-value">{t("Залог отложен до восстановления")}</span> : !canManage ? <span className="muted-value">{t("Только просмотр")}</span> : dispute.status === "PendingReview" ? (
                          <>
                            <button className="button button--primary" type="button" onClick={() => beginDecision(dispute.id, "accept")} disabled={busy || editor !== null || proposalEditor !== null}><Icon name="check" width={13} height={13} /> {t("Принять")}</button>
                            <button className="button button--danger" type="button" onClick={() => beginDecision(dispute.id, "reject")} disabled={busy || editor !== null || proposalEditor !== null}><Icon name="x" width={13} height={13} /> {t("Отклонить")}</button>
                          </>
                        ) : dispute.status === "Accepted" && dispute.incidentId && incidentOpen && !correctionProposed ? (
                          <button className="button button--secondary dispute-proposal-button" type="button" onClick={() => void beginProposal(dispute)} disabled={busy || editor !== null || proposalEditor !== null}>{outcomesLoadingId === dispute.id ? <span className="button-spinner button-spinner--dark" /> : <Icon name="refresh" width={13} height={13} />} {t("Создать proposal")}</button>
                        ) : dispute.status === "Accepted" && correctionProposed ? <span className="muted-value">{t("Proposal ждёт второго admin")}</span>
                          : dispute.status === "Accepted" && !dispute.incidentId ? <span className="muted-value">{t("Загрузка инцидента…")}</span>
                            : dispute.status === "Accepted" && !incidentOpen ? <span className="muted-value">{t("Инцидент закрыт")}</span>
                              : <span className="muted-value">{t("Действие завершено")}</span>}
                        {rowFeedback ? <small className={`inline-feedback inline-feedback--${rowFeedback.tone}`} role="status">{rowFeedback.text}</small> : null}
                      </div>
                    </td>
                  </tr>
                  {editing ? (
                    <tr className="dispute-decision-row">
                      <td colSpan={7}>
                        <div className={`dispute-decision-editor dispute-decision-editor--${editor.action}`}>
                          <div className="dispute-decision-editor__summary">
                            <span><Icon name={editor.action === "accept" ? "check" : "x"} width={20} height={20} /></span>
                            <div>
                              <strong>{t(editor.action === "accept" ? "Принять спор и открыть инцидент корректировки" : "Отклонить спор и списать залог")}</strong>
                              <p>{t(editor.action === "accept"
                                ? "Залог вернётся пользователю. Расчёт останется остановлен до подтверждённой коррекции или повторного подтверждения исхода."
                                : "Залог будет безвозвратно перечислен в казначейство. Проверьте eligibility snapshot и подробно обоснуйте отказ.")}</p>
                            </div>
                          </div>
                          <div className="dispute-evidence-grid">
                            <dl>
                              <div><dt>{t("Resolution ID")}</dt><dd><code>{dispute.resolutionId}</code></dd></div>
                              <div><dt>{t("Account ID")}</dt><dd><code>{dispute.accountId}</code></dd></div>
                              <div><dt>{t("Client request ID")}</dt><dd><code>{dispute.clientRequestId}</code></dd></div>
                            </dl>
                            <details>
                              <summary>{t("Показать eligibility snapshot")}</summary>
                              <pre>{formatSnapshot(dispute.eligibilitySnapshotJson)}</pre>
                            </details>
                          </div>
                          <label className="dispute-decision-reason">
                            <span>{t("Обязательное обоснование решения")}</span>
                            <textarea
                              value={reason}
                              onChange={(event) => setReason(event.target.value)}
                              minLength={5}
                              maxLength={500}
                              rows={3}
                              disabled={pendingId !== null}
                              placeholder={t("Опишите проверенные факты и основание решения")}
                              autoFocus
                            />
                            <small>{t("От 5 до 500 символов, минимум три буквы или цифры")} · {formatNumber(reason.trim().length, locale)}/500</small>
                          </label>
                          <div className="dispute-decision-editor__actions">
                            <button className="button button--ghost" type="button" onClick={closeEditor} disabled={pendingId !== null}>{t("Отмена")}</button>
                            <button
                              className={`button ${editor.action === "accept" ? "button--primary" : "button--danger"}`}
                              type="button"
                              onClick={() => void submitDecision(dispute, editor.action)}
                              disabled={pendingId !== null || !isMeaningfulReason(reason)}
                            >
                              {pendingId === dispute.id ? <span className="button-spinner" /> : <Icon name={editor.action === "accept" ? "check" : "lock"} width={14} height={14} />}
                              {t(pendingId === dispute.id ? "Сохраняем решение…" : editor.action === "accept" ? "Подтвердить принятие" : "Подтвердить отклонение")}
                            </button>
                          </div>
                        </div>
                      </td>
                    </tr>
                  ) : null}
                  {proposing ? (
                    <tr className="dispute-decision-row correction-proposal-row">
                      <td colSpan={7}>
                        <div className="correction-proposal-editor">
                          <div className="correction-proposal-editor__summary">
                            <span><Icon name="refresh" width={20} height={20} /></span>
                            <div><strong>{t("Предложить revision для открытого инцидента")}</strong><p>{t("Proposal не меняет активный payout до подтверждения другим администратором.")}</p><small>{t("Incident ID")} · {dispute.incidentId}</small></div>
                          </div>
                          <div className="correction-proposal-fields">
                            <label><span>{t("Новый исход")}</span><select value={proposalForm.outcome} onChange={(event) => setProposalForm((current) => ({ ...current, outcome: event.target.value }))} disabled={proposalPendingId !== null}>{proposalEditor.outcomes.map((outcome) => <option value={outcome.outcomeId} key={outcome.outcomeId}>{outcome.title} · {outcome.outcomeId.slice(0, 8)}</option>)}<option value="__void__">{t("Void · равный payout")}</option></select></label>
                            <label><span>{t("Источник · опционально")}</span><input type="url" value={proposalForm.sourceUrl} maxLength={2_048} onChange={(event) => setProposalForm((current) => ({ ...current, sourceUrl: event.target.value }))} placeholder="https://…" disabled={proposalPendingId !== null} /></label>
                            <label className="correction-proposal-fields__reason"><span>{t("Причина revision")}</span><textarea value={proposalForm.reason} maxLength={2_000} rows={3} onChange={(event) => setProposalForm((current) => ({ ...current, reason: event.target.value }))} placeholder={t("Что проверено и почему payout нужно изменить или подтвердить повторно")} disabled={proposalPendingId !== null} /></label>
                            <label className="correction-proposal-fields__evidence"><span>{t("Evidence · JSON object")}</span><textarea value={proposalForm.evidenceJson} maxLength={20_000} rows={3} spellCheck={false} onChange={(event) => setProposalForm((current) => ({ ...current, evidenceJson: event.target.value }))} disabled={proposalPendingId !== null} /></label>
                          </div>
                          <div className="correction-proposal-editor__actions">
                            <small>{t("Reason: 5–2000 символов · evidence: JSON object · source: HTTP(S)")}</small>
                            <button className="button button--ghost" type="button" onClick={() => closeProposal()} disabled={proposalPendingId !== null}>{t("Отмена")}</button>
                            <button className="button button--primary" type="button" onClick={() => void submitProposal(dispute)} disabled={proposalPendingId !== null || !isMeaningfulReason(proposalForm.reason, 2_000) || !isJsonObject(proposalForm.evidenceJson) || (!!proposalForm.sourceUrl && !isPublicSourceUrl(proposalForm.sourceUrl))}>{proposalPendingId === dispute.id ? <span className="button-spinner" /> : <Icon name="arrow-right" width={14} height={14} />} {t(proposalPendingId === dispute.id ? "Создаём proposal…" : "Отправить второму admin")}</button>
                          </div>
                        </div>
                      </td>
                    </tr>
                  ) : null}
                </Fragment>
              );
            })}
            {!visibleDisputes.length ? <tr><td colSpan={7}><div className="table-empty"><strong>{t("Споры не найдены")}</strong><span>{t("В выбранном статусе нет записей.")}</span></div></td></tr> : null}
          </tbody>
        </table>
      </div>
      <div className="table-footer"><span>{t("Показано {visible} из {total} споров в текущем серверном снимке", { visible: formatNumber(visibleDisputes.length, locale), total: formatNumber(disputes.length, locale) })}</span></div>
    </>
  );
}
