"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { automaticFields, automaticInfo } from "@/lib/automatic-market-making-fields";
import { automaticCeilingKeys, automaticCentralCeiling, automaticDraft, automaticErrorMessages, automaticFieldText, automaticModes, automaticOverridesFromDraft, automaticProfile, automaticSettingsRequest, formatAutomaticAtoms, resolveAutomaticOptions, theoreticalLmsrLoss, type AutomaticDraft, type AutomaticScope, type AutomaticSettingsRequest, type AutomaticSnapshot, type AutomaticTradingOptions } from "@/lib/automatic-market-making";
import { mmVusdToAtoms } from "@/lib/market-making";
import type { AutomaticLossStop, AutomaticLossStopResetRequest } from "@/lib/automatic-market-making";
import { LocalDateTime } from "./local-date-time";
import { MmInfo } from "./mm-info";

export function AutomaticSettingsEditor({ snapshot, section, selectedMarket, busy, onSave, onResetLossStop }: {
  snapshot: AutomaticSnapshot; section: "p2p" | "automatic"; selectedMarket: string | null; busy: boolean;
  onSave: (request: AutomaticSettingsRequest) => Promise<void>;
  onResetLossStop: (request: AutomaticLossStopResetRequest) => Promise<void>;
}) {
  const { t, locale } = useAdminI18n();
  const [scope, setScope] = useState<AutomaticScope>(selectedMarket ? "Market" : "Global");
  const [scopeId, setScopeId] = useState<string | null>(selectedMarket);
  const stop = snapshot.lossStops?.find(item => item.scope === scope && item.scopeId === scopeId);
  const [drafts, setDrafts] = useState<Record<string, { revision: number; draft: AutomaticDraft; reason: string; costs?: string }>>({});
  const [review, setReview] = useState<AutomaticSettingsRequest | null>(null);
  const [error, setError] = useState("");
  const dialog = useRef<HTMLDialogElement>(null);
  const draftKey = `${scope}:${scopeId ?? ""}`;
  const entry = drafts[draftKey];
  const saved = automaticProfile(snapshot, scope, scopeId);
  const draft = entry?.draft ?? automaticDraft(saved?.overrides ?? {});
  const reason = entry?.reason ?? "";
  const inheritedSnapshot = { ...snapshot, profiles: snapshot.profiles.filter(profile => profile.scope !== scope || profile.scopeId !== scopeId) };
  const inherited = resolveAutomaticOptions(inheritedSnapshot, scope, scopeId);
  const effective = (() => { try { return resolveAutomaticOptions(inheritedSnapshot, scope, scopeId, automaticOverridesFromDraft(draft)); } catch { return saved?.effective ?? inherited; } })();
  const global = resolveAutomaticOptions(snapshot, "Global", null);
  const savedCosts = snapshot.markets.find(m => m.marketId === scopeId)?.otherCostsAtoms ?? 0;
  const costsChanged = entry?.costs !== undefined && entry.costs !== String(savedCosts / 10_000);
  const changed = costsChanged || JSON.stringify(draft) !== JSON.stringify(automaticDraft(saved?.overrides ?? {}));
  const affectedMarkets = snapshot.markets.filter(market => scope === "Global" || scope === "Category" && market.categoryId === scopeId || scope === "Market" && market.marketId === scopeId);
  const lmsrLocked = affectedMarkets.some(market => market.hasOpenMmPositions);
  const title = scope === "Global" ? t("Глобальные настройки") : scope === "Category" ? snapshot.categories.find(category => category.id === scopeId)?.title : snapshot.markets.find(market => market.marketId === scopeId)?.title;
  function edit(key: string, value?: string) {
    const next = { ...draft };
    if (value === undefined) delete next[key]; else next[key] = value;
    setError("");
    setDrafts(current => ({ ...current, [draftKey]: { revision: entry?.revision ?? snapshot.revision, draft: next, costs: entry?.costs, reason } }));
  }
  function changeScope(nextScope: AutomaticScope, nextId: string | null) { setScope(nextScope); setScopeId(nextId); setError(""); }
  function reset() { setDrafts(current => { const next = { ...current }; delete next[draftKey]; return next; }); setError(""); }
  function prepare() {
    try {
      setError("");
      const request = automaticSettingsRequest({ ...snapshot, revision: entry?.revision ?? snapshot.revision }, scope, scopeId, draft, reason);
      if (costsChanged && entry?.costs !== undefined) request.otherCostsAtoms = mmVusdToAtoms(entry.costs);
      setReview(request);
    }
    catch (failure) { setError(failure instanceof Error ? failure.message : automaticErrorMessages.automatic_settings_invalid); }
  }
  async function save() {
    if (!review || busy) return;
    try { await onSave({ ...review, confirmActivation: true }); reset(); setReview(null); dialog.current?.close(); }
    catch (failure) { setError(failure instanceof Error ? failure.message : "Не удалось сохранить настройки Automatic."); }
  }
  useEffect(() => { if (review && !dialog.current?.open) dialog.current?.showModal(); }, [review]);
  const names: Record<string, string> = { general: "Общие параметры Automatic", lmsr: "Параметры LMSR", risk: "Риск-лимиты Automatic", switching: "Автопереключение по ликвидности", p2p: "Торговля и комиссия P2P" };
  const groups = section === "p2p" ? ["p2p"] : ["general", "lmsr", "risk", "switching"];
  return <div className="amm-editor">
    <section className="panel mm-settings-panel">
      <div className="section-heading"><div><h2>{t(section === "p2p" ? "Настройки P2P" : "Настройки Automatic")}</h2><p>{t("Глобальные → категория → рынок. Каждое поле можно наследовать; глобальные потолки риска и капитала обязательны.")}</p></div></div>
      <div className="amm-scope-grid">
        <div className="ops-field"><label htmlFor="amm-scope">{t("Уровень настроек")}</label><select id="amm-scope" value={scope} disabled={busy} onChange={event => { const value = event.target.value as AutomaticScope; changeScope(value, value === "Global" ? null : value === "Category" ? snapshot.categories[0]?.id ?? null : snapshot.markets[0]?.marketId ?? null); }}><option value="Global">{t("Глобальные настройки")}</option><option value="Category" disabled={!snapshot.categories.length}>{t("Категория")}</option><option value="Market" disabled={!snapshot.markets.length}>{t("Рынок")}</option></select></div>
        {scope !== "Global" && <div className="ops-field"><label htmlFor="amm-scope-id">{t(scope === "Category" ? "Категория" : "Рынок")}</label><select id="amm-scope-id" value={scopeId ?? ""} disabled={busy} onChange={event => changeScope(scope, event.target.value)}>{scope === "Category" ? snapshot.categories.map(category => <option value={category.id} key={category.id}>{t(category.title)}</option>) : snapshot.markets.map(market => <option value={market.marketId} key={market.marketId}>{t(market.title)}</option>)}</select></div>}
        <div className="ops-field"><span className="mm-field-label"><label htmlFor="amm-trading-mode">{t("Режим исполнения")}</label><MmInfo label={t("Режим исполнения")} tip={automaticInfo.mode} /></span><select id="amm-trading-mode" value={draft.tradingMode ?? ""} disabled={!snapshot.canManage || busy} onChange={event => edit("tradingMode", event.target.value || undefined)}><option value="">{t("Наследовать")} · {automaticModes.find(mode => mode.value === inherited.tradingMode)?.label}</option>{automaticModes.map(mode => <option key={mode.value} value={mode.value}>{mode.label}</option>)}</select></div>
      </div>
      <p className="amm-effective">{t("Действующий режим: {mode}", { mode: automaticModes.find(mode => mode.value === effective.tradingMode)?.label ?? effective.tradingMode })}</p>
      {section === "p2p" && effective.tradingMode === "ClassicMm" && <p className="ops-notice">{t("Classic MM сохраняет действующие комиссии и правила исполнения. Эти параметры применяются к новым заявкам P2P Only и Automatic.")}</p>}
      {section === "automatic" && <div className="amm-fixed-options"><span>{t("Ценообразование")}: <strong>LMSR</strong><MmInfo label={t("Ценообразование")} tip={automaticInfo.pricing} /></span><span>{t("Приоритет исполнения")}: <strong>P2P First</strong><MmInfo label={t("Приоритет исполнения")} tip={automaticInfo.priority} /></span></div>}
    </section>
    {section === "automatic" && stop && <LossStopForm key={stop.stopId} stop={stop} disabled={busy || !snapshot.canManage} onReset={onResetLossStop} />}
    {groups.map(group => <section className="panel mm-settings-panel" key={group}><h3>{t(names[group])}</h3><div className="mm-fields">
      {automaticFields.filter(field => field.section === group || group === "lmsr" && field.key === "priceTickAtoms").map(field => {
        const key = field.key as keyof AutomaticTradingOptions;
        const inheritedText = automaticFieldText(field, inherited[key]);
        const isInherited = draft[key] === undefined;
        const locked = lmsrLocked && (key === "lmsrB" || key === "initialYesPriceAtoms");
        const disabled = !snapshot.canManage || busy || locked || scope !== "Global" && key === "globalRiskLimitAtoms";
        const ceiling = scope === "Global" ? automaticCentralCeiling(snapshot, key) : automaticCeilingKeys.includes(key as typeof automaticCeilingKeys[number]) ? global[key] as number : undefined;
        return <div className="ops-field amm-field" key={key}>
          <span className="mm-field-label"><label htmlFor={`amm-${key}`}>{t(field.label)}</label><MmInfo label={t(field.label)} tip={field.tip} /></span>
          {field.kind === "boolean" ? <select id={`amm-${key}`} value={draft[key] ?? ""} disabled={disabled} onChange={event => edit(key, event.target.value || undefined)}><option value="">{t("Наследовать")} · {t(inherited[key] ? "Включено" : "Отключено")}</option><option value="true">{t("Включено")}</option><option value="false">{t("Отключено")}</option></select> : <>
            <div className="amm-inherit"><label><input type="checkbox" checked={isInherited} disabled={disabled} onChange={event => edit(key, event.target.checked ? undefined : inheritedText)} />{t(key === "tradingFeeRate" && scope === "Market" ? "Наследовать комиссию категории" : "Наследовать")}</label>{key === "tradingFeeRate" && scope === "Market" && <MmInfo label={t("Наследовать комиссию категории")} tip={automaticInfo.inheritFee} />}</div>
            <div className="mm-money-input"><input id={`amm-${key}`} type="number" value={draft[key] ?? inheritedText} disabled={disabled || isInherited} min={field.min} max={field.max ?? 900_000_000_000} step={field.step ?? "any"} onChange={event => edit(key, event.target.value)} />{field.kind === "atoms" && <span>VUSD</span>}{field.kind === "percent" && <span>%</span>}</div>
            <small>{t("Диапазон: {min} — {max}", { min: field.min ?? 0, max: field.max ?? 900_000_000_000 })}</small>
            {ceiling != null && <small>{t("Глобальный предел: {value} VUSD", { value: formatAutomaticAtoms(ceiling, locale, false) })}</small>}
          </>}
          {locked && <small>{t("Открытая экспозиция: параметры LMSR заблокированы.")}</small>}
        </div>;
      })}
    </div>{group === "lmsr" && <div className="amm-lmsr-summary"><span>{t("Начальная цена NO")}: <strong>{formatAutomaticAtoms(10_000 - effective.initialYesPriceAtoms, locale, false)}</strong><MmInfo label={t("Начальная цена NO")} tip={automaticInfo.initialNo} /></span><span>{t("Теоретический максимальный убыток LMSR")}: <strong>{theoreticalLmsrLoss(effective.lmsrB, effective.initialYesPriceAtoms).toLocaleString(locale === "en" ? "en-US" : "ru-RU", { minimumFractionDigits: 2, maximumFractionDigits: 2 })} VUSD</strong><MmInfo label={t("Теоретический максимальный убыток LMSR")} tip={automaticInfo.theoretical} /></span><small>{effective.initialYesPriceAtoms === 5_000 ? "b × ln(2)" : "−b × ln(min(p, 1 − p))"}</small></div>}</section>)}
    {section === "automatic" && scope === "Market" && <div className="ops-field"><span className="mm-field-label"><label htmlFor="amm-costs">{t("Прочие расходы (VUSD)")}</label>
      <MmInfo label={t("Прочие расходы (VUSD)")} tip="Общая сумма уже понесённых расходов рынка. Уменьшает результат компании без списания с торгового кошелька." /></span>
      <input id="amm-costs" type="number" min="0" max="900000000000" step="0.0001" disabled={!snapshot.canManage || busy}
        value={entry?.costs ?? String(savedCosts / 10_000)} onChange={event => setDrafts(current => ({ ...current, [draftKey]: { revision: entry?.revision ?? snapshot.revision, draft, reason, costs: event.target.value } }))} /></div>}
    {entry && snapshot.revision !== entry.revision && <p className="ops-notice ops-notice--warning">{t(automaticErrorMessages.automatic_settings_revision_conflict)}</p>}
    <section className="panel mm-save-panel"><div className="ops-field"><label htmlFor="amm-reason">{t("Причина изменения Automatic")}</label><input id="amm-reason" value={reason} minLength={5} maxLength={500} disabled={!snapshot.canManage || busy} onChange={event => setDrafts(current => ({ ...current, [draftKey]: { revision: entry?.revision ?? snapshot.revision, draft, costs: entry?.costs, reason: event.target.value } }))} /></div><div className="ops-actions"><button type="button" className="button button--secondary" disabled={busy} onClick={reset}>{t("Сбросить изменения")}</button><button type="button" className="button button--primary" disabled={!snapshot.canManage || busy || !changed} onClick={prepare}>{t("Проверить и сохранить")}</button></div></section>
    {error && !review && <p role="alert" className="mm-error">{t(error)}</p>}
    <dialog ref={dialog} className="ops-dialog mm-confirm-dialog" aria-labelledby="amm-review-title" onCancel={event => { if (busy) event.preventDefault(); else setReview(null); }} onClose={() => setReview(null)}>{review && <><h2 id="amm-review-title">{t("Подтвердить настройки Automatic")}</h2><p>{title}</p><p>{t("Новые настройки применяются к новым заявкам. Открытые позиции, обязательства и история сохраняются.")}</p><dl className="mm-confirm-summary"><div><dt>{t("Режим исполнения")}</dt><dd>{automaticModes.find(mode => mode.value === effective.tradingMode)?.label}</dd></div>{automaticFields.filter(field => draft[field.key] !== automaticDraft(saved?.overrides ?? {})[field.key]).map(field => <div key={field.key}><dt>{t(field.label)}</dt><dd>{draft[field.key] ? field.kind === "boolean" ? t(draft[field.key] === "true" ? "Включено" : "Отключено") : `${draft[field.key]}${field.kind === "atoms" ? " VUSD" : field.kind === "percent" ? "%" : ""}` : t("Наследовать")}</dd></div>)}{review.otherCostsAtoms != null && <div><dt>{t("Прочие расходы")}</dt><dd>{formatAutomaticAtoms(review.otherCostsAtoms, locale)}</dd></div>}</dl><p>{t("Причина")}: {review.reason}</p>{error && <p role="alert" className="mm-error">{t(error)}</p>}<div className="ops-actions"><button type="button" className="button button--secondary" disabled={busy} onClick={() => { setReview(null); dialog.current?.close(); }}>{t("Отмена")}</button><button type="button" className="button button--primary" disabled={busy} onClick={() => void save()}>{t(busy ? "Сохранение…" : "Подтверждаю")}</button></div></>}</dialog>
  </div>;
}

function LossStopForm({ stop, disabled, onReset }: {
  stop: AutomaticLossStop; disabled: boolean; onReset: (input: AutomaticLossStopResetRequest) => Promise<void>;
}) {
  const { t } = useAdminI18n();
  const [reason, setReason] = useState("");
  const [error, setError] = useState("");

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (disabled || reason.trim().length < 5) return;
    setError("");
    try { await onReset({ scope: stop.scope, scopeId: stop.scopeId, stopId: stop.stopId, reason: reason.trim() }); }
    catch (failure) { setError(failure instanceof Error ? failure.message : "Не удалось сбросить стоп-лосс Automatic."); }
  }

  return <form className="panel mm-settings-panel" onSubmit={submit}>
    <h3>{t("Активный стоп-лосс Automatic")}</h3>
    <p>{t(automaticErrorMessages[stop.reason] ?? stop.reason)} <LocalDateTime value={stop.triggeredAt} /></p>
    <div className="ops-field">
      <label htmlFor="amm-loss-stop-reason">{t("Причина сброса стоп-лосса")}</label>
      <input id="amm-loss-stop-reason" value={reason} onChange={event => setReason(event.target.value)} minLength={5} maxLength={1000} required disabled={disabled} />
    </div>
    <div className="ops-actions"><button type="submit" className="button button--secondary" disabled={disabled || reason.trim().length < 5}>{t("Сбросить стоп-лосс")}</button></div>
    {error && <p className="mm-error" role="alert">{t(error)}</p>}
  </form>;
}
