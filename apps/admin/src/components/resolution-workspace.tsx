"use client";

import { isPublicSourceUrl } from "@/lib/source-url";
import { useAdminSession } from "./admin-shell";
import { hasPermission } from "@/lib/auth-api";
import { useRef, useState } from "react";
import { AdminClientApiError, confirmResolution, getMarketOutcomes, isMeaningfulReason, previewResolution, rejectResolution } from "@/lib/admin-client-api";
import type { ResolutionCandidate, ResolutionPreviewResult } from "@/lib/admin-types";
import { formatVusdFromAtoms } from "@/lib/format";
import { formatNumber } from "@/lib/format";
import { localizedEventTitle, localizedMarketRules, localizedMarketTitle } from "@/lib/catalog-localization";
import { localeTag } from "@/i18n/core";
import { useAdminI18n } from "@/i18n/provider";
import { Badge } from "./ui";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";

const VOID_CHOICE = "__void__";

type OutcomeOption = NonNullable<ResolutionCandidate["outcomes"]>[number];

const availableOutcomes = (item: ResolutionCandidate): OutcomeOption[] => item.outcomes?.length
  ? [...item.outcomes].sort((left, right) => (left.sortOrder ?? 0) - (right.sortOrder ?? 0))
  : [
    { id: `legacy:${item.marketId}:yes`, slug: "yes", title: "ДА", sortOrder: 0 },
    { id: `legacy:${item.marketId}:no`, slug: "no", title: "НЕТ", sortOrder: 1 },
  ];

const choiceForCandidate = (item: ResolutionCandidate) => {
  if (item.proposedWinningOutcomeId) return item.proposedWinningOutcomeId;
  const outcomes = availableOutcomes(item);
  if (needsEvidence(item)) return outcomes[0]?.id ?? VOID_CHOICE;
  if (item.proposedOutcome.toUpperCase() === "CANCEL") return VOID_CHOICE;
  return outcomes.find((outcome) =>
    outcome.slug.toUpperCase() === item.proposedOutcome.toUpperCase() ||
    outcome.title.toUpperCase() === item.proposedOutcome.toUpperCase())?.id ?? outcomes[0]?.id ?? VOID_CHOICE;
};

const choiceLabel = (item: ResolutionCandidate, choice: string) =>
  choice === VOID_CHOICE
    ? "Отмена · поровну"
    : availableOutcomes(item).find((outcome) => outcome.id === choice)?.title ?? item.proposedOutcome;

const choiceBadgeLabel = (item: ResolutionCandidate, choice: string) => {
  if (choice === VOID_CHOICE) return "VOID";
  const label = choiceLabel(item, choice);
  return label.length > 7 ? `${label.slice(0, 6)}…` : label;
};

const choiceBadgeClass = (item: ResolutionCandidate, choice: string) => {
  if (choice === VOID_CHOICE) return "cancel";
  const slug = availableOutcomes(item).find((outcome) => outcome.id === choice)?.slug.toLowerCase();
  return slug === "yes" ? "yes" : slug === "no" ? "no" : "generic";
};

const needsEvidence = (item?: ResolutionCandidate) => !item || item.proposedBy === "Не назначен" || item.sourceName === "Ожидает preview";
export function ResolutionWorkspace({ items, initialSelectedId, mockMode }: { items: ResolutionCandidate[]; initialSelectedId?: string; mockMode: boolean }) {
  const { locale, t } = useAdminI18n();
  const session = useAdminSession();
  const canManage = hasPermission(session, "platform.markets");
  const initialItem = items.find((item) => item.id === initialSelectedId || item.marketId === initialSelectedId) ?? items[0];
  const [selectedId, setSelectedId] = useState(initialItem?.marketId);
  const [previewOutcome, setPreviewOutcome] = useState(() => initialItem ? choiceForCandidate(initialItem) : VOID_CHOICE);
  const [confirming, setConfirming] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const [confirmedIds, setConfirmedIds] = useState<string[]>([]);
  const [updates, setUpdates] = useState<Record<string, ResolutionCandidate>>({});
  const previewRequest = useRef<{ signature: string; id: string } | null>(null);
  const [rejecting, setRejecting] = useState(false);
  const [reason, setReason] = useState("");
  const [actionState, setActionState] = useState<"idle" | "previewing" | "confirming" | "rejecting">("idle");
  const [actionError, setActionError] = useState<string | null>(null);
  const [sourceName, setSourceName] = useState(() => needsEvidence(initialItem) ? "" : initialItem?.sourceName ?? "");
  const [sourceUrl, setSourceUrl] = useState(() => initialItem?.sourceUrl ?? "");
  const [evidenceDraft, setEvidenceDraft] = useState<string | null>(null);
  const candidates = items.map(item => updates[item.marketId] ?? item);
  const selected = candidates.find((item) => item.marketId === selectedId) ?? candidates[0];
  const evidenceNote = evidenceDraft ?? (!selected || needsEvidence(selected) ? "" : t(selected.note));

  if (!selected) return <div className="panel panel-empty"><strong>{t("Нет рынков, ожидающих решения.")}</strong></div>;

  const marketLabel = (item: ResolutionCandidate) => ({
    title: item.marketTitle,
    template: item.template,
    rules: item.rules,
    sourceProvider: item.sourceProvider,
    sourceSymbol: item.sourceSymbol,
    sourceInterval: item.sourceInterval,
  });
  const displayMarketTitle = (item: ResolutionCandidate) => localizedMarketTitle(marketLabel(item), locale);
  const displayEventTitle = (item: ResolutionCandidate) => localizedEventTitle({ title: item.eventTitle, markets: [marketLabel(item)] }, locale);

  const existingPreview = selected.id !== selected.marketId && !!selected.proposedPayouts?.length;
  const effectivePreview = existingPreview ? { id: selected.id, payouts: selected.proposedPayouts! } : null;
  const checklist = selected.checklist.map((check) => {
    if (check.label.includes("Источник")) return { ...check, passed: Boolean(sourceName.trim()) && (!sourceUrl.trim() || isPublicSourceUrl(sourceUrl)) };
    if (check.label.includes("Evidence") || check.label.includes("evidence")) return { ...check, passed: Boolean(evidenceNote.trim()) };
    return check;
  });
  const ownProposal = existingPreview && selected.proposedByAdminId === session?.id;
  const blockers = checklist.filter((check) => !check.passed);
  const confirmed = confirmedIds.includes(selected.id);
  const displayedOutcome = existingPreview ? choiceForCandidate(selected) : previewOutcome;
  // A complete outcome set always redistributes the full collateral, regardless of the winner.
  const payout = selected.exposureAtoms;

  const selectItem = (item: ResolutionCandidate) => {
    setSelectedId(item.marketId);
    setPreviewOutcome(choiceForCandidate(item));
    setConfirming(false);
    setAcknowledged(false);
    setActionState("idle");
    setActionError(null);
    setRejecting(false);
    setReason("");
    setSourceName(needsEvidence(item) ? "" : item.sourceName);
    setSourceUrl(item.sourceUrl);
    setEvidenceDraft(null);
  };

  const preparePreview = async () => {
    if (!canManage || ownProposal) return;
    if (effectivePreview) {
      setConfirming(true);
      return;
    }

    const selectedOption = availableOutcomes(selected).find((outcome) => outcome.id === previewOutcome);
    let winningOutcomeId = previewOutcome === VOID_CHOICE || selectedOption?.id.startsWith("legacy:")
      ? null
      : selectedOption?.id ?? null;

    setActionState("previewing");
    setActionError(null);
    try {
      if (!mockMode && previewOutcome !== VOID_CHOICE && !winningOutcomeId) {
        const market = await getMarketOutcomes(selected.marketId);
        winningOutcomeId = market.outcomes.find((outcome) =>
          outcome.title.toLocaleLowerCase(localeTag(locale)) === selectedOption?.title.toLocaleLowerCase(localeTag(locale)))?.outcomeId ?? null;
      }
      if (!mockMode && previewOutcome !== VOID_CHOICE && !winningOutcomeId) throw new Error(t("API рынка не вернул ID выбранного исхода"));
      const evidenceJson = JSON.stringify({
        sourceName: sourceName.trim(),
        proposedOutcomeId: winningOutcomeId, proposedOutcome: choiceLabel(selected, previewOutcome), note: evidenceNote.trim(),
      });
      const input = { winningOutcomeId, void: previewOutcome === VOID_CHOICE, evidenceJson, sourceUrl: sourceUrl.trim() || null,
        expectedRejectedProposalId: selected.lastRejection?.id ?? null };
      const signature = JSON.stringify([selected.marketId, input]);
      if (previewRequest.current?.signature !== signature) previewRequest.current = { signature, id: crypto.randomUUID() };
      const result = mockMode
        ? (await new Promise<ResolutionPreviewResult>((resolve) => window.setTimeout(() => resolve({ id: previewRequest.current!.id, status: "Proposed", payouts: availableOutcomes(selected).map((item, index, outcomes) => ({
            outcomeId: item.id, payoutAtoms: previewOutcome === VOID_CHOICE ? Math.floor(10_000 / outcomes.length) + (index < 10_000 % outcomes.length ? 1 : 0) : item.id === previewOutcome ? 10_000 : 0,
          })) }), 400)))
        : await previewResolution(selected.marketId, { ...input, clientRequestId: previewRequest.current.id });
      const proposedAt = new Date().toISOString();
      setUpdates(current => ({ ...current, [selected.marketId]: {
        ...selected, id: result.id, proposedWinningOutcomeId: winningOutcomeId, proposedPayouts: result.payouts,
        proposedOutcome: input.void ? "CANCEL" : choiceLabel(selected, previewOutcome),
        proposedByAdminId: session?.id, proposedBy: session?.displayName ?? "Администратор", proposedAt, sourceTimestamp: proposedAt,
        sourceName: sourceName.trim(), sourceUrl: input.sourceUrl ?? "", evidenceJson, note: evidenceNote.trim(), evidenceHash: "",
      } }));
      setConfirming(false);
      setAcknowledged(false);
    } catch (error) {
      setActionError(t(error instanceof AdminClientApiError ? error.message : "Не удалось создать preview расчёта"));
    } finally {
      setActionState("idle");
    }
  };

  const rejectPreview = async () => {
    if (!canManage || !effectivePreview || !isMeaningfulReason(reason) || actionState !== "idle") return;
    setActionState("rejecting");
    setActionError(null);
    try {
      const rejected = mockMode ? { id: effectivePreview.id, revision: selected.proposalRevision ?? 1,
        reason: reason.trim(), rejectedAt: new Date().toISOString() } : await rejectResolution(effectivePreview.id, reason.trim());
      const next: ResolutionCandidate = { ...selected, id: selected.marketId, proposedByAdminId: null, proposedWinningOutcomeId: null,
        proposedPayouts: [], proposedOutcome: "", proposedBy: "Не назначен", evidenceJson: null, note: "", evidenceHash: "",
        sourceName: "Ожидает preview", sourceUrl: "", lastRejection: rejected, proposalRevision: rejected.revision + 1 };
      setUpdates(current => ({ ...current, [next.marketId]: next }));
      selectItem(next);
    } catch (error) {
      setActionError(t(error instanceof AdminClientApiError ? error.message : "Не удалось отклонить предложение"));
    } finally {
      setActionState("idle");
    }
  };

  const submitConfirmation = async () => {
    if (!canManage || ownProposal || !effectivePreview?.payouts.length || !acknowledged) return;
    setActionState("confirming");
    setActionError(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 400));
      else await confirmResolution(effectivePreview.id);
      setConfirmedIds((current) => current.includes(selected.id) ? current : [...current, selected.id]);
      setConfirming(false);
      setAcknowledged(false);
    } catch (error) {
      setActionError(t(error instanceof AdminClientApiError ? error.message : "Не удалось подтвердить решение"));
    } finally {
      setActionState("idle");
    }
  };

  return (
    <div className="resolution-workspace">
      <aside className="resolution-inbox panel panel--flush">
        <div className="resolution-inbox__head"><div><strong>{t("Ожидают решения")}</strong><small>{t("Рынков для проверки · {count}", { count: formatNumber(items.length, locale) })}</small></div></div>
        <div className="resolution-inbox__list">
          {candidates.map((item) => {
            const warnings = item.checklist.filter((check) => !check.passed).length;
            const itemConfirmed = confirmedIds.includes(item.id);
            const proposedChoice = choiceForCandidate(item);
            return (
              <button type="button" disabled={actionState !== "idle"} className={item.id === selected.id ? "active" : ""} onClick={() => selectItem(item)} key={item.marketId}>
                <span className={`outcome-badge outcome-badge--${choiceBadgeClass(item, proposedChoice)}`} title={t(choiceLabel(item, proposedChoice))}>{t(choiceBadgeLabel(item, proposedChoice))}</span>
                <span><small>{displayEventTitle(item)}</small><strong>{displayMarketTitle(item)}</strong><em>{formatVusdFromAtoms(item.exposureAtoms, true, locale)} · {t("Держатели · {count}", { count: formatNumber(item.holdersCount, locale) })}</em></span>
                {itemConfirmed ? <Icon name="lock" width={16} height={16} /> : warnings ? <b>{warnings}</b> : <Icon name="check" width={16} height={16} />}
              </button>
            );
          })}
        </div>
      </aside>

      <section className="resolution-review">
        <div className="resolution-review__heading">
          <div><Badge tone={confirmed ? "positive" : blockers.length ? "warning" : "info"} dot>{t(confirmed ? "Исход подтверждён" : blockers.length ? "Есть блокирующие проверки" : "Готово к подтверждению")}</Badge><h2>{displayMarketTitle(selected)}</h2><p>{displayEventTitle(selected)} · ID {selected.marketId}</p></div>
        </div>

        <div className="resolution-columns">
          <div className="resolution-document panel">
            <div className="document-title"><span className="section-icon"><Icon name="document" width={18} height={18} /></span><div><strong>{t(effectivePreview ? "Подготовленный исход" : "Новый preview")}</strong><small>{effectivePreview ? <>{t(selected.proposedBy)} · <LocalDateTime value={selected.proposedAt} /></> : t("Заполните evidence и выберите исход")}</small></div><Badge tone={displayedOutcome === VOID_CHOICE ? "warning" : "info"}>{t(choiceLabel(selected, displayedOutcome))}</Badge></div>
            {effectivePreview ? <blockquote>{t(evidenceNote || selected.note)}</blockquote> : <label className="field field--wide resolution-evidence-note"><span>{t("Evidence / обоснование")}</span><textarea rows={5} disabled={!canManage} value={evidenceNote} onChange={(event) => setEvidenceDraft(event.target.value)} placeholder={t("Зафиксируйте опубликованное значение и связь с правилами рынка.")} /></label>}
            <div className={`evidence-card ${effectivePreview ? "" : "evidence-card--editable"}`}>
              <div className="evidence-card__icon"><Icon name="archive" width={21} height={21} /></div>
              {effectivePreview ? <div><span>{t("Зафиксированное evidence")}</span><strong>{sourceName || selected.sourceName}</strong><small><LocalDateTime value={selected.sourceTimestamp} />{selected.evidenceHash && <> · SHA-256 {selected.evidenceHash}</>}</small></div> : <div className="evidence-inputs"><label><span>{t("Название источника")}</span><input disabled={!canManage} value={sourceName} onChange={(event) => setSourceName(event.target.value)} placeholder={t("Официальный источник")} /></label><label><span>{t("URL источника")}</span><input type="url" disabled={!canManage} value={sourceUrl} onChange={(event) => setSourceUrl(event.target.value)} placeholder="https://…" /></label></div>}
              {isPublicSourceUrl(sourceUrl) ? <a href={sourceUrl} target="_blank" rel="noreferrer" className="table-arrow" aria-label={t("Открыть источник")}><Icon name="external" width={16} height={16} /></a> : null}
            </div>
            {effectivePreview && selected.evidenceJson && <details><summary>{t("Полная запись источника")}</summary>
              <pre style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{selected.evidenceJson}</pre></details>}
            {selected.lastRejection && <div className="inline-feedback"><div><strong>{t("Версия {revision} отклонена", { revision: selected.lastRejection.revision })}</strong>
              <p>{selected.lastRejection.reason}</p></div></div>}
            <div className="rules-snapshot"><div><strong>{t("Снимок правил · версия 1")}</strong><Badge tone="neutral"><Icon name="lock" width={11} height={11} /> {t("Неизменяемо")}</Badge></div><p>{localizedMarketRules(marketLabel(selected), locale) || t("Решение принимается строго по опубликованным правилам рынка и зафиксированному первичному источнику.")}</p></div>
            <div className="resolution-checklist">
              <strong>{t("Проверки перед решением")}</strong>
              {checklist.map((item) => <div className={item.passed ? "passed" : "failed"} key={item.label}><span>{item.passed ? <Icon name="check" width={13} height={13} /> : <Icon name="x" width={13} height={13} />}</span><p>{t(item.label)}</p><small>{t(item.passed ? "Пройдено" : "Нужно устранить")}</small></div>)}
            </div>
          </div>

          <aside className="settlement-preview panel">
            <div className="settlement-preview__head"><span className="section-icon"><Icon name="eye" width={18} height={18} /></span><div><strong>{t("Предпросмотр расчёта")}</strong><small>{t(confirmed ? "Решение зафиксировано" : "VUSD ещё не начислены")}</small></div></div>
            <label>{t("Проверить расчёт для исхода")}</label>
            <div className="outcome-switch">
              {[...availableOutcomes(selected).map((outcome) => outcome.id), VOID_CHOICE].map((outcome) => <button className={previewOutcome === outcome ? `active active--${choiceBadgeClass(selected, outcome)}` : ""} type="button" onClick={() => { setPreviewOutcome(outcome); setConfirming(false); setAcknowledged(false); setActionError(null); }} disabled={!canManage || confirmed || actionState !== "idle" || Boolean(effectivePreview)} key={outcome}>{t(choiceLabel(selected, outcome))}</button>)}
            </div>
            <div className="payout-hero"><span>{t("Будет начислено")}</span><strong>{formatVusdFromAtoms(payout, false, locale)}</strong><small>{effectivePreview ? t("Серверный вектор выплат · {count}", { count: formatNumber(effectivePreview.payouts.length, locale) }) : t("Держателям · {count} · комиссия 0 VUSD", { count: formatNumber(selected.holdersCount, locale) })}</small></div>
            <dl className="settlement-facts"><div><dt>{t("Эскроу до")}</dt><dd>{formatVusdFromAtoms(selected.exposureAtoms, false, locale)}</dd></div><div><dt>{t("Ожидаемая выплата")}</dt><dd>{formatVusdFromAtoms(payout, false, locale)}</dd></div><div><dt>{t("Вектор исходов")}</dt><dd>{effectivePreview ? effectivePreview.payouts.map(row => <div key={row.outcomeId}>{t(availableOutcomes(selected).find(outcome => outcome.id === row.outcomeId)?.title ?? row.outcomeId)} · {formatVusdFromAtoms(row.payoutAtoms, false, locale)}</div>) : t("после preview")}</dd></div><div><dt>{t("Расчёт")}</dt><dd>{t(confirmed ? "поставлен в очередь" : "не запущен")}</dd></div></dl>
            <div className="settlement-balance"><span><Icon name="shield" width={15} height={15} /> {t("Инварианты проверит settlement worker")}</span><Badge tone="neutral">{t("Ожидает")}</Badge></div>

            {confirmed ? (
              <div className="resolution-confirmed"><span><Icon name="lock" width={18} height={18} /></span><div><strong>{t("Решение необратимо зафиксировано")}</strong><small>{t("Evidence и payout vector сохранены в записи resolution; settlement выполнит worker.")}</small></div></div>
            ) : confirming ? (
              <div className="resolution-confirmation">
                <div><Icon name="flag" width={17} height={17} /><p><strong>{t("Последняя проверка")}</strong><small>{t("После подтверждения изменить исход или выплаты из этой панели будет нельзя.")}</small></p></div>
                <label><input type="checkbox" checked={acknowledged} onChange={(event) => setAcknowledged(event.target.checked)} /><span>{t("Я сверил правила, evidence и preview для исхода «{outcome}».", { outcome: t(choiceLabel(selected, previewOutcome)) })}</span></label>
                <div><button className="button button--secondary" type="button" onClick={() => { setConfirming(false); setAcknowledged(false); }}>{t("Подтвердить позже")}</button><button className="button button--danger" type="button" disabled={!canManage || ownProposal || !acknowledged || actionState !== "idle"} onClick={() => void submitConfirmation()}>{actionState === "confirming" ? <span className="button-spinner" /> : <Icon name="lock" width={15} height={15} />} {t(actionState === "confirming" ? "Подтверждаем…" : "Подтвердить необратимо")}</button></div>
              </div>
            ) : (
              <div className="single-approval">
                <div><Icon name="shield" width={16} height={16} /><span><strong>{t(effectivePreview ? "Нужно подтверждение второго администратора" : "Сначала создаётся неизменяемый preview")}</strong><small>{effectivePreview ? t("Автор preview не сможет подтвердить его сам · Resolution ID {id}", { id: effectivePreview.id }) : t("Исход, evidence и payout vector будут сохранены; финальное подтверждение выполняет другой администратор.")}</small></span></div>
                <button className="button button--primary" type="button" disabled={!canManage || ownProposal || rejecting || blockers.length > 0 || actionState !== "idle"} onClick={() => void preparePreview()}>{actionState === "previewing" ? <span className="button-spinner" /> : <Icon name={effectivePreview ? "arrow-right" : "eye"} width={16} height={16} />} {t(actionState === "previewing" ? "Создаём preview…" : effectivePreview ? "Продолжить подтверждение" : "Создать preview «{outcome}»", { outcome: t(choiceLabel(selected, previewOutcome)) })}</button>
                {blockers.length ? <p className="resolution-blocker"><Icon name="flag" width={14} height={14} /> {t("Сначала устраните блокирующие проверки · {count}", { count: formatNumber(blockers.length, locale) })}</p> : null}
              </div>
            )}
            {canManage && effectivePreview && !confirmed && (rejecting ? <div className="single-approval">
              <label className="field"><span>{t("Причина возврата")}</span><textarea rows={3} maxLength={500} value={reason}
                onChange={event => setReason(event.target.value)} /></label>
              <button className="button button--danger" disabled={actionState !== "idle" || !isMeaningfulReason(reason)}
                onClick={() => void rejectPreview()}>{t("Отклонить предложение")}</button>
              <button className="button button--secondary" disabled={actionState !== "idle"} onClick={() => setRejecting(false)}>{t("Отмена")}</button>
            </div> : <button className="button button--secondary" disabled={actionState !== "idle"} onClick={() => {
              setConfirming(false); setAcknowledged(false); setRejecting(true);
            }}>{t("Вернуть на доработку")}</button>)}
            {actionError ? <div className="inline-feedback inline-feedback--error"><Icon name="flag" width={14} height={14} /> {actionError}
              {!mockMode && <button type="button" onClick={() => window.location.reload()}>{t("Обновить очередь")}</button>}</div> : null}
          </aside>
        </div>
      </section>
    </div>
  );
}
