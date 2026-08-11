"use client";

import { useState } from "react";
import { AdminClientApiError, confirmResolution, getMarketOutcomes, previewResolution } from "@/lib/admin-client-api";
import type { ResolutionCandidate, ResolutionPreviewResult } from "@/lib/admin-types";
import { formatVusdFromAtoms } from "@/lib/format";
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
const isValidSourceUrl = (value: string) => {
  try {
    return ["http:", "https:"].includes(new URL(value).protocol);
  } catch {
    return false;
  }
};

export function ResolutionWorkspace({ items, mockMode }: { items: ResolutionCandidate[]; mockMode: boolean }) {
  const [selectedId, setSelectedId] = useState(items[0]?.id);
  const [previewOutcome, setPreviewOutcome] = useState(() => items[0] ? choiceForCandidate(items[0]) : VOID_CHOICE);
  const [confirming, setConfirming] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const [confirmedIds, setConfirmedIds] = useState<string[]>([]);
  const [serverPreviews, setServerPreviews] = useState<Record<string, ResolutionPreviewResult>>({});
  const [actionState, setActionState] = useState<"idle" | "previewing" | "confirming">("idle");
  const [actionError, setActionError] = useState<string | null>(null);
  const [sourceName, setSourceName] = useState(() => needsEvidence(items[0]) ? "" : items[0]?.sourceName ?? "");
  const [sourceUrl, setSourceUrl] = useState(() => items[0]?.sourceUrl ?? "");
  const [evidenceNote, setEvidenceNote] = useState(() => needsEvidence(items[0]) ? "" : items[0]?.note ?? "");
  const selected = items.find((item) => item.id === selectedId) ?? items[0];

  if (!selected) return <div className="panel">Нет рынков, ожидающих решения.</div>;

  const serverPreview = serverPreviews[selected.id] ?? null;
  const existingPreview = !mockMode && selected.id !== selected.marketId;
  const effectivePreview = serverPreview ?? (existingPreview ? { id: selected.id, status: "Proposed", payouts: [] } : null);
  const checklist = selected.checklist.map((check) => {
    if (check.label.includes("Источник")) return { ...check, passed: Boolean(sourceName.trim()) && isValidSourceUrl(sourceUrl.trim()) };
    if (check.label.includes("Evidence") || check.label.includes("evidence")) return { ...check, passed: Boolean(evidenceNote.trim()) };
    return check;
  });
  const blockers = checklist.filter((check) => !check.passed);
  const confirmed = confirmedIds.includes(selected.id);
  const displayedOutcome = existingPreview ? choiceForCandidate(selected) : previewOutcome;
  // A complete outcome set always redistributes the full collateral, regardless of the winner.
  const payout = selected.exposureAtoms;

  const selectItem = (item: ResolutionCandidate) => {
    setSelectedId(item.id);
    setPreviewOutcome(choiceForCandidate(item));
    setConfirming(false);
    setAcknowledged(false);
    setActionState("idle");
    setActionError(null);
    setSourceName(needsEvidence(item) ? "" : item.sourceName);
    setSourceUrl(item.sourceUrl);
    setEvidenceNote(needsEvidence(item) ? "" : item.note);
  };

  const preparePreview = async () => {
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
          outcome.title.toLocaleLowerCase("ru-RU") === selectedOption?.title.toLocaleLowerCase("ru-RU"))?.outcomeId ?? null;
      }
      if (!mockMode && previewOutcome !== VOID_CHOICE && !winningOutcomeId) throw new Error("API рынка не вернул ID выбранного исхода");
      const result = mockMode
        ? (await new Promise<ResolutionPreviewResult>((resolve) => window.setTimeout(() => resolve({ id: `mock-resolution-${selected.marketId}`, status: "Proposed", payouts: [] }), 400)))
        : await previewResolution(selected.marketId, {
          winningOutcomeId,
          void: previewOutcome === VOID_CHOICE,
          evidenceJson: JSON.stringify({
            evidenceHash: selected.evidenceHash,
            sourceName: sourceName.trim(),
            sourceTimestamp: selected.sourceTimestamp,
            proposedOutcomeId: winningOutcomeId,
            proposedOutcome: choiceLabel(selected, previewOutcome),
            note: evidenceNote.trim(),
          }),
          sourceUrl: sourceUrl.trim() || null,
        });
      setServerPreviews((current) => ({ ...current, [selected.id]: result }));
      setConfirming(mockMode);
      setAcknowledged(false);
    } catch (error) {
      setActionError(error instanceof AdminClientApiError ? error.message : "Не удалось создать preview расчёта");
    } finally {
      setActionState("idle");
    }
  };

  const submitConfirmation = async () => {
    if (!effectivePreview || !acknowledged) return;
    setActionState("confirming");
    setActionError(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 400));
      else await confirmResolution(effectivePreview.id);
      setConfirmedIds((current) => current.includes(selected.id) ? current : [...current, selected.id]);
      setConfirming(false);
      setAcknowledged(false);
    } catch (error) {
      setActionError(error instanceof AdminClientApiError ? error.message : "Не удалось подтвердить решение");
    } finally {
      setActionState("idle");
    }
  };

  return (
    <div className="resolution-workspace">
      <aside className="resolution-inbox panel panel--flush">
        <div className="resolution-inbox__head"><div><strong>Ожидают решения</strong><small>{items.length} рынка для проверки</small></div><button className="icon-button" type="button" aria-label="Фильтры"><Icon name="filter" width={16} height={16} /></button></div>
        <div className="resolution-inbox__tabs"><button className="active" type="button">Все</button><button type="button">Высокий риск</button><button type="button">Отмена</button></div>
        <div className="resolution-inbox__list">
          {items.map((item) => {
            const warnings = item.checklist.filter((check) => !check.passed).length;
            const itemConfirmed = confirmedIds.includes(item.id);
            const proposedChoice = choiceForCandidate(item);
            return (
              <button type="button" className={item.id === selected.id ? "active" : ""} onClick={() => selectItem(item)} key={item.id}>
                <span className={`outcome-badge outcome-badge--${choiceBadgeClass(item, proposedChoice)}`} title={choiceLabel(item, proposedChoice)}>{choiceBadgeLabel(item, proposedChoice)}</span>
                <span><small>{item.eventTitle}</small><strong>{item.marketTitle}</strong><em>{formatVusdFromAtoms(item.exposureAtoms, true)} · {item.holdersCount.toLocaleString("ru-RU")} держателей</em></span>
                {itemConfirmed ? <Icon name="lock" width={16} height={16} /> : warnings ? <b>{warnings}</b> : <Icon name="check" width={16} height={16} />}
              </button>
            );
          })}
        </div>
      </aside>

      <section className="resolution-review">
        <div className="resolution-review__heading">
          <div><Badge tone={confirmed ? "positive" : blockers.length ? "warning" : "info"} dot>{confirmed ? "Исход подтверждён" : blockers.length ? "Есть блокирующие проверки" : "Готово к подтверждению"}</Badge><h2>{selected.marketTitle}</h2><p>{selected.eventTitle} · ID {selected.marketId}</p></div>
          <button type="button" className="icon-button" aria-label="Больше действий"><Icon name="dots" width={18} height={18} /></button>
        </div>

        <div className="resolution-columns">
          <div className="resolution-document panel">
            <div className="document-title"><span className="section-icon"><Icon name="document" width={18} height={18} /></span><div><strong>{effectivePreview ? "Подготовленный исход" : "Новый preview"}</strong><small>{effectivePreview ? <>{selected.proposedBy} · <LocalDateTime value={selected.proposedAt} /></> : "Заполните evidence и выберите исход"}</small></div><Badge tone={displayedOutcome === VOID_CHOICE ? "warning" : "info"}>{choiceLabel(selected, displayedOutcome)}</Badge></div>
            {effectivePreview ? <blockquote>{evidenceNote || selected.note}</blockquote> : <label className="field field--wide resolution-evidence-note"><span>Evidence / обоснование</span><textarea rows={5} value={evidenceNote} onChange={(event) => setEvidenceNote(event.target.value)} placeholder="Зафиксируйте опубликованное значение и связь с правилами рынка." /></label>}
            <div className={`evidence-card ${effectivePreview ? "" : "evidence-card--editable"}`}>
              <div className="evidence-card__icon"><Icon name="archive" width={21} height={21} /></div>
              {effectivePreview ? <div><span>Зафиксированное evidence</span><strong>{sourceName || selected.sourceName}</strong><small>{serverPreview ? `Сохранено сервером · resolution ${serverPreview.id}` : <><LocalDateTime value={selected.sourceTimestamp} /> · SHA-256 {selected.evidenceHash}</>}</small></div> : <div className="evidence-inputs"><label><span>Название источника</span><input value={sourceName} onChange={(event) => setSourceName(event.target.value)} placeholder="Официальный источник" /></label><label><span>URL источника</span><input type="url" value={sourceUrl} onChange={(event) => setSourceUrl(event.target.value)} placeholder="https://…" /></label></div>}
              {sourceUrl ? <a href={sourceUrl} target="_blank" rel="noreferrer" className="table-arrow" aria-label="Открыть источник"><Icon name="external" width={16} height={16} /></a> : null}
            </div>
            <div className="rules-snapshot"><div><strong>Снимок правил · версия 1</strong><Badge tone="neutral"><Icon name="lock" width={11} height={11} /> Неизменяемо</Badge></div><p>{selected.rules || "Решение принимается строго по опубликованным правилам рынка и зафиксированному первичному источнику."}</p></div>
            <div className="resolution-checklist">
              <strong>Проверки перед решением</strong>
              {checklist.map((item) => <div className={item.passed ? "passed" : "failed"} key={item.label}><span>{item.passed ? <Icon name="check" width={13} height={13} /> : <Icon name="x" width={13} height={13} />}</span><p>{item.label}</p><small>{item.passed ? "Пройдено" : "Нужно устранить"}</small></div>)}
            </div>
          </div>

          <aside className="settlement-preview panel">
            <div className="settlement-preview__head"><span className="section-icon"><Icon name="eye" width={18} height={18} /></span><div><strong>Предпросмотр расчёта</strong><small>{confirmed ? "Решение зафиксировано" : "VUSD ещё не начислены"}</small></div></div>
            <label>Проверить расчёт для исхода</label>
            <div className="outcome-switch">
              {[...availableOutcomes(selected).map((outcome) => outcome.id), VOID_CHOICE].map((outcome) => <button className={previewOutcome === outcome ? `active active--${choiceBadgeClass(selected, outcome)}` : ""} type="button" onClick={() => { setPreviewOutcome(outcome); setConfirming(false); setAcknowledged(false); setActionError(null); }} disabled={confirmed || actionState !== "idle" || Boolean(effectivePreview)} key={outcome}>{choiceLabel(selected, outcome)}</button>)}
            </div>
            <div className="payout-hero"><span>Будет начислено</span><strong>{formatVusdFromAtoms(payout)}</strong><small>{serverPreview ? `Server payout vector · ${serverPreview.payouts.length} исхода` : `${selected.holdersCount.toLocaleString("ru-RU")} держателям · комиссия 0 VUSD`}</small></div>
            <dl className="settlement-facts"><div><dt>Escrow до</dt><dd>{formatVusdFromAtoms(selected.exposureAtoms)}</dd></div><div><dt>Ожидаемая выплата</dt><dd>{formatVusdFromAtoms(payout)}</dd></div><div><dt>Outcome vector</dt><dd>{serverPreview ? `${serverPreview.payouts.length} значений` : "после preview"}</dd></div><div><dt>Settlement</dt><dd>{confirmed ? "поставлен в очередь" : "не запущен"}</dd></div></dl>
            <div className="settlement-balance"><span><Icon name="shield" width={15} height={15} /> Инварианты проверит settlement worker</span><Badge tone="neutral">Pending</Badge></div>

            {confirmed ? (
              <div className="resolution-confirmed"><span><Icon name="lock" width={18} height={18} /></span><div><strong>Решение необратимо зафиксировано</strong><small>Evidence и payout vector сохранены в записи resolution; settlement выполнит worker.</small></div></div>
            ) : confirming ? (
              <div className="resolution-confirmation">
                <div><Icon name="flag" width={17} height={17} /><p><strong>Последняя проверка</strong><small>После подтверждения изменить исход или выплаты из этой панели будет нельзя.</small></p></div>
                <label><input type="checkbox" checked={acknowledged} onChange={(event) => setAcknowledged(event.target.checked)} /><span>Я сверил правила, evidence и preview для исхода «{choiceLabel(selected, previewOutcome)}».</span></label>
                <div><button className="button button--secondary" type="button" onClick={() => { setConfirming(false); setAcknowledged(false); }}>Подтвердить позже</button><button className="button button--danger" type="button" disabled={!acknowledged || actionState !== "idle"} onClick={() => void submitConfirmation()}>{actionState === "confirming" ? <span className="button-spinner" /> : <Icon name="lock" width={15} height={15} />} {actionState === "confirming" ? "Подтверждаем…" : "Подтвердить необратимо"}</button></div>
              </div>
            ) : (
              <div className="single-approval">
                <div><Icon name="shield" width={16} height={16} /><span><strong>{effectivePreview ? "Нужно подтверждение второго администратора" : "Сначала создаётся неизменяемый preview"}</strong><small>{effectivePreview ? `Автор preview не сможет подтвердить его сам · Resolution ID ${effectivePreview.id}` : "Исход, evidence и payout vector будут сохранены; финальное подтверждение выполняет другой администратор."}</small></span></div>
                <button className="button button--primary" type="button" disabled={blockers.length > 0 || actionState !== "idle"} onClick={() => void preparePreview()}>{actionState === "previewing" ? <span className="button-spinner" /> : <Icon name={effectivePreview ? "arrow-right" : "eye"} width={16} height={16} />} {actionState === "previewing" ? "Создаём preview…" : effectivePreview ? "Продолжить подтверждение" : `Создать preview «${choiceLabel(selected, previewOutcome)}»`}</button>
                {blockers.length ? <p className="resolution-blocker"><Icon name="flag" width={14} height={14} /> Сначала устраните {blockers.length} блокирующую проверку.</p> : null}
              </div>
            )}
            {actionError ? <div className="inline-feedback inline-feedback--error"><Icon name="flag" width={14} height={14} /> {actionError}</div> : null}
          </aside>
        </div>
      </section>
    </div>
  );
}
