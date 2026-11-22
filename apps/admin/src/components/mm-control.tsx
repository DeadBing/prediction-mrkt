"use client";

import { useEffect, useRef, useState } from "react";
import { AdminClientApiError, confirmMarketMakerCapital, getMarketMaker, getMarketMakerCapital, marketMakerErrorMessage,
  previewMarketMakerValuation, proposeMarketMakerCapital, refreshMarketMakerProposalValuation, setMarketMakerKillSwitch, updateMarketMaker } from "@/lib/admin-client-api";
import { mockMarketMakerValuation } from "@/lib/mock-mm-valuation";
import { getCurrentAdmin } from "@/lib/auth-api";
import type { MarketMakerCapitalRequest, MarketMakerCapitalSnapshot, MarketMakerConfigInput, MarketMakerResponse, MarketMakerValuationPreview, MarketMonitor } from "@/lib/admin-types";
import { marketMakerStatus, marketMakerValuationExpired, savedMarketMakerConfig } from "@/lib/mm-state";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { useAdminI18n } from "@/i18n/provider";
import { Badge } from "./ui";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";

const quoteFields = [
  ["spreadAtoms", "Спред, атомы"], ["levels", "Уровни котирования"], ["levelSpacingAtoms", "Шаг уровней"],
  ["quoteSize", "Размер котировки"], ["maxCashBudgetAtoms", "Бюджет заявок BUY, атомы"], ["maxInventoryPerOutcome", "Максимальный инвентарь"],
] as const;

const configFromInitial = (initial: MarketMonitor["mm"]): MarketMakerConfigInput => ({
  systemAccountId: initial.systemAccountId ?? "", enabled: initial.enabled,
  spreadAtoms: initial.spreadAtoms ?? Math.max(2, Math.round(initial.targetSpread * 100)), levels: initial.levels ?? 3,
  levelSpacingAtoms: initial.levelSpacingAtoms ?? 100, quoteSize: initial.quoteSize ?? initial.orderSize,
  maxCashBudgetAtoms: initial.maxCashBudgetAtoms ?? initial.treasuryLimitAtoms,
  maxInventoryPerOutcome: initial.maxInventoryPerOutcome ?? initial.maxInventory,
});

type Action = "start" | "stop" | "kill" | "propose" | "confirm" | "renew";
async function readMmConfig(marketId: string) {
  try { return await getMarketMaker(marketId); }
  catch (error) {
    if (error instanceof AdminClientApiError && error.status === 404) return null;
    throw error;
  }
}

export function MmControl({ marketId, initial, mockMode }: {
  marketId: string; initial: MarketMonitor["mm"]; mockMode: boolean;
}) {
  const { locale, t } = useAdminI18n();
  const [config, setConfig] = useState(() => configFromInitial(initial));
  const [snapshot, setSnapshot] = useState<MarketMakerResponse | null>(() => mockMode ? {
    config: { ...configFromInitial(initial), killSwitch: initial.killSwitch ?? false },
    state: { lastRefreshAt: initial.lastHeartbeat, lastError: null, consecutiveErrors: 0 },
    runtimeEnabled: false, refreshSeconds: 5, activeQuotes: 0, reservedQuoteAtoms: 0,
    fairValueValidUntil: null,
    inventories: initial.inventories ?? [], acceptsOrders: false, observedAt: initial.lastHeartbeat,
  } : null);
  const [budget, setBudget] = useState<MarketMakerCapitalSnapshot | null>(() => mockMode ? {
    runtimeEnabled: false, pilotMaxLossAtoms: 0, pilotUsedRiskAtoms: 0, capital: null, pendingProposal: null,
  } : null);
  const [draft, setDraft] = useState({ capitalAtoms: 0, maxLossAtoms: 0, completeSets: 0, reason: "" });
  const [fairDraft, setFairDraft] = useState({ source: "", observedAt: "", validUntil: "", probabilitiesBps: {} as Record<string, number> });
  const [automatic, setAutomatic] = useState(false);
  const [modelPreview, setModelPreview] = useState<MarketMakerValuationPreview | null>(null);
  const [calculating, setCalculating] = useState(false);
  const [switchReason, setSwitchReason] = useState("");
  const [adminId, setAdminId] = useState(mockMode ? "mock-admin" : "");
  const [isSuperAdmin, setIsSuperAdmin] = useState(mockMode);
  const [expanded, setExpanded] = useState(false);
  const [now, setNow] = useState(0);
  const [loading, setLoading] = useState(!mockMode);
  const [fresh, setFresh] = useState(mockMode);
  const [action, setAction] = useState<Action | null>(null);
  const [feedback, setFeedback] = useState<{ error: boolean; text: string } | null>(null);
  const busy = useRef(false);
  const version = useRef(0);
  const proposalRetry = useRef<{ body: string; id: string } | null>(null);
  const renewalRetry = useRef<{ pendingId: string; request: MarketMakerCapitalRequest } | null>(null);
  const capital = budget?.capital;
  const pending = budget?.pendingProposal;
  const runtime = snapshot?.runtimeEnabled && budget?.runtimeEnabled;
  const killSwitch = snapshot?.config.killSwitch ?? initial.killSwitch ?? false;
  const saved = snapshot ? savedMarketMakerConfig(snapshot.config) : configFromInitial(initial);
  const amount = (atoms: number) => formatVusdFromAtoms(atoms, false, locale);
  const pendingExpired = marketMakerValuationExpired(pending?.request.fairValue?.validUntil, now);

  useEffect(() => {
    if (mockMode) return;
    let cancelled = false;
    const read = async (first: boolean) => {
      const current = ++version.current;
      try {
        const [remote, remoteBudget, admin] = await Promise.all([
          readMmConfig(marketId), getMarketMakerCapital(marketId), first ? getCurrentAdmin() : Promise.resolve(null),
        ]);
        if (cancelled || current !== version.current) return;
        setSnapshot(remote); setBudget(remoteBudget); setFresh(true); setNow(Date.now());
        if (admin) { setAdminId(admin.id); setIsSuperAdmin(admin.isSuperAdmin === true); }
        if (first) {
          if (remote) setConfig(savedMarketMakerConfig(remote.config));
          if (remoteBudget.capital) setDraft((previous) => ({ ...previous,
            capitalAtoms: remoteBudget.capital!.fundedAtoms, maxLossAtoms: remoteBudget.capital!.maxLossAtoms }));
        }
      } catch {
        if (!cancelled && current === version.current) setFresh(false);
      } finally {
        if (!cancelled && current === version.current) setLoading(false);
      }
    };
    void read(true);
    const timer = window.setInterval(() => { setNow(Date.now()); if (!busy.current) void read(false); }, 5_000);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [marketId, mockMode]);

  const inventories = snapshot?.inventories ?? initial.inventories ?? [];

  const calculateModel = async () => {
    if (busy.current || !isSuperAdmin) return;
    busy.current = true; ++version.current; setCalculating(true); setFeedback(null);
    try {
      const result = mockMode ? mockMarketMakerValuation() : await previewMarketMakerValuation(marketId);
      setModelPreview(result);
      if (!result.available) setFeedback({ error: true, text: marketMakerErrorMessage(result.error ?? "mm_model_source_unavailable") });
    } catch (error) {
      setModelPreview(null);
      setFeedback({ error: true, text: error instanceof AdminClientApiError ? error.message : "Не удалось рассчитать оценку MM" });
    } finally { setCalculating(false); busy.current = false; }
  };

  const renewPending = async () => {
    if (busy.current || !isSuperAdmin || !fresh || !pending?.request.automaticModel) return;
    busy.current = true; const current = ++version.current; setAction("renew"); setFeedback(null);
    try {
      let request = renewalRetry.current?.pendingId === pending.id ? renewalRetry.current.request : null;
      if (!request || marketMakerValuationExpired(request.fairValue?.validUntil, Date.now())) {
        const result = mockMode ? mockMarketMakerValuation() : await previewMarketMakerValuation(marketId);
        if (!result.available || !result.valuation) {
          setFeedback({ error: true, text: marketMakerErrorMessage(result.error ?? "mm_model_source_unavailable") }); return;
        }
        if (result.valuation.marketId !== marketId || result.valuation.model !== pending.request.automaticModel) {
          setFeedback({ error: true, text: marketMakerErrorMessage("mm_model_binding_changed") }); return;
        }
        request = { ...pending.request, id: crypto.randomUUID(), automaticModel: result.valuation.model,
          valuationId: result.valuation.id, fairValue: result.valuation.fairValue };
        renewalRetry.current = { pendingId: pending.id, request };
      }
      // Refresh only the displayed proposal's evidence. Never confirm funding, mint or start quotes here.
      const latest = await getMarketMakerCapital(marketId);
      if (latest.pendingProposal?.id !== pending.id || (latest.capital?.revision ?? 0) !== pending.expectedRevision) {
        renewalRetry.current = null; setBudget(latest);
        setFeedback({ error: true, text: "Предложение изменилось. Обновите страницу и проверьте параметры." }); return;
      }
      await refreshMarketMakerProposalValuation(marketId, pending.id, request);
      const [remote, remoteBudget] = await Promise.all([readMmConfig(marketId), getMarketMakerCapital(marketId)]);
      if (current !== version.current) return;
      renewalRetry.current = null; setSnapshot(remote); setBudget(remoteBudget); setFresh(true); setNow(Date.now());
      setFeedback({ error: false, text: "Оценка предложения обновлена. Проверьте новые вероятности и подтвердите выделение средств." });
    } catch (error) {
      if (current === version.current) setFeedback({ error: true,
        text: error instanceof AdminClientApiError ? error.message : "Не удалось обновить оценку предложения" });
    } finally { if (current === version.current) setAction(null); busy.current = false; }
  };

  const mutate = async (requested: Exclude<Action, "renew">) => {
    if (busy.current) return;
    if (!isSuperAdmin) { setFeedback({ error: true, text: "Изменять Market Making может только SUPER_ADMIN." }); return; }
    if ((requested === "start" || (requested === "kill" && killSwitch)) && switchReason.trim().length < 5) {
      setFeedback({ error: true, text: "Укажите причину переключения MM: от 5 до 1000 символов" }); return;
    }
    let proposal: MarketMakerCapitalRequest | null = null;
    if (requested === "confirm" && marketMakerValuationExpired(pending?.request.fairValue?.validUntil, Date.now())) {
      setNow(Date.now()); setFeedback({ error: true, text: "Срок оценки предложения истёк. Обновите оценку перед подтверждением." }); return;
    }
    if (requested === "propose") {
      const selectedFair = automatic ? modelPreview?.valuation?.fairValue : fairDraft;
      if (!selectedFair || (automatic && !modelPreview?.available)) {
        setFeedback({ error: true, text: "Сначала рассчитайте действующую оценку модели" }); return;
      }
      const observedAt = Date.parse(selectedFair.observedAt), validUntil = Date.parse(selectedFair.validUntil);
      const probabilities = Object.values(selectedFair.probabilitiesBps);
      if (selectedFair.source.trim().length < 5 || !Number.isFinite(observedAt) || !Number.isFinite(validUntil) ||
          observedAt > Date.now() || validUntil <= Date.now() || validUntil - observedAt > 900_000 ||
          inventories.length < 2 || inventories.length > 10 || inventories.some((x) => !Number.isInteger(selectedFair.probabilitiesBps[x.outcomeId])) ||
          probabilities.length !== inventories.length || probabilities.some((x) => x < 100 || x > 9900) || probabilities.reduce((a, b) => a + b, 0) !== 10_000) {
        setFeedback({ error: true, text: "Укажите источник, вероятности и срок оценки до 15 минут" }); return;
      }
      const values = [...quoteFields.map(([key]) => config[key]), draft.capitalAtoms, draft.maxLossAtoms, draft.completeSets];
      if (values.some((value) => !Number.isSafeInteger(value) || value < 0) || draft.capitalAtoms <= 0 ||
          draft.capitalAtoms < (capital?.fundedAtoms ?? 0) || draft.maxLossAtoms > draft.capitalAtoms || draft.completeSets > 10_000 ||
          draft.reason.trim().length < 5 || draft.reason.trim().length > 1000 || config.spreadAtoms < 2 || config.spreadAtoms >= 10_000 ||
          config.levels < 1 || config.levels > 10 || config.levelSpacingAtoms < 1 || config.levelSpacingAtoms >= 10_000 ||
          config.quoteSize <= 0 || config.maxCashBudgetAtoms <= 0 || config.maxInventoryPerOutcome <= 0) {
        setFeedback({ error: true, text: "Проверьте капитал, лимит потерь, полные наборы и причину" }); return;
      }
      const fields = { ...draft, fairValue: { ...selectedFair, source: selectedFair.source.trim(), observedAt: new Date(observedAt).toISOString(), validUntil: new Date(validUntil).toISOString() },
        ...(automatic ? { automaticModel: modelPreview!.valuation!.model, valuationId: modelPreview!.valuation!.id } : {}),
        reason: draft.reason.trim(), spreadAtoms: config.spreadAtoms, levels: config.levels,
        levelSpacingAtoms: config.levelSpacingAtoms, quoteSize: config.quoteSize,
        maxCashBudgetAtoms: config.maxCashBudgetAtoms, maxInventoryPerOutcome: config.maxInventoryPerOutcome };
      const body = JSON.stringify(fields);
      if (proposalRetry.current?.body !== body) proposalRetry.current = { body, id: crypto.randomUUID() };
      proposal = { ...fields, id: proposalRetry.current.id };
    }
    busy.current = true; const current = ++version.current; setAction(requested); setFeedback(null);
    try {
      let error: string | null = null;
      if (mockMode) {
        if (requested !== "propose" || !proposal) throw new Error();
        setBudget((previous) => previous && ({ ...previous, pendingProposal: {
          id: proposal.id, proposedBy: adminId, confirmedBy: null, expectedRevision: capital?.revision ?? 0,
          createdAt: new Date().toISOString(), confirmedAt: null, cancelledAt: null, request: proposal,
        } }));
      } else {
        if (requested === "propose" && proposal) await proposeMarketMakerCapital(marketId, proposal);
        else if (requested === "confirm" && pending) await confirmMarketMakerCapital(marketId, pending.id);
        else if (requested === "kill") error = (await setMarketMakerKillSwitch(marketId, !killSwitch, switchReason)).error;
        else error = (await updateMarketMaker(marketId, { ...saved, enabled: requested === "start", reason: switchReason })).error;
        const [remote, remoteBudget] = await Promise.all([readMmConfig(marketId), getMarketMakerCapital(marketId)]);
        if (current !== version.current) return;
        setSnapshot(remote); setBudget(remoteBudget); setFresh(true); setNow(Date.now());
        if (requested === "confirm" && remote && remoteBudget.capital) {
          setConfig(savedMarketMakerConfig(remote.config));
          setDraft((previous) => ({ ...previous, completeSets: 0,
            capitalAtoms: remoteBudget.capital!.fundedAtoms, maxLossAtoms: remoteBudget.capital!.maxLossAtoms }));
        }
      }
      if (requested === "propose") proposalRetry.current = null;
      setFeedback({ error: !!error, text: error ? marketMakerErrorMessage(error) : requested === "propose"
        ? "Предложение сохранено. Подтвердите параметры как SUPER_ADMIN." : requested === "confirm"
          ? "Капитал согласован. Можно запустить утверждённые котировки." : "Состояние MM обновлено" });
    } catch (error) {
      if (current === version.current) setFeedback({ error: true,
        text: error instanceof AdminClientApiError ? error.message : "Не удалось подтвердить состояние MM" });
    } finally { if (current === version.current) setAction(null); busy.current = false; }
  };

  const status = loading ? "загрузка конфигурации…" : marketMakerStatus(snapshot, now);
  const canStart = fresh && runtime && capital && !capital.returnedAt && !killSwitch && snapshot?.acceptsOrders &&
    Date.parse(snapshot.fairValueValidUntil ?? "") > now &&
    capital.risk.worstLossAtoms <= capital.maxLossAtoms && budget.pilotMaxLossAtoms > 0 && budget.pilotUsedRiskAtoms <= budget.pilotMaxLossAtoms;
  const stopped = !snapshot?.config.enabled;
  const terminal = !!capital?.returnedAt;
  const heartbeat = snapshot?.state?.lastRefreshAt;
  const heartbeatText = heartbeat ? new Intl.DateTimeFormat(locale === "ru" ? "ru-RU" : "en-US",
    { dateStyle: "short", timeStyle: "medium" }).format(new Date(heartbeat)) : t("Обновлений ещё не было");

  return <section className="panel mm-panel">
    <div className="mm-panel__top"><div><span className="section-icon"><Icon name="zap" width={19} height={19} /></span>
      <div><h2>{t("System MM · риск-капитал")}</h2><p>{t("Отдельный бюджет рынка · подтверждение SUPER_ADMIN")}</p></div></div>
      <Badge tone={status === "Котирование активно" ? "positive" : "neutral"}>{t(status)}</Badge></div>
    <p className="inline-feedback">{t("Последнее обновление: {value}", { value: heartbeatText })}</p>
    {!fresh && !loading ? <p className="inline-feedback inline-feedback--error">{t("Не удалось подтвердить состояние MM")}</p> : null}
    {snapshot?.state?.lastError ? <p className="inline-feedback inline-feedback--error">{t(marketMakerErrorMessage(snapshot.state.lastError))}</p> : null}
    <div className="mm-quote-grid">
      <div><span>{t("Выделенный капитал")}</span><strong>{amount(capital?.fundedAtoms ?? 0)}</strong></div>
      <div><span>{t("Доступные средства")}</span><strong>{amount(capital?.availableAtoms ?? 0)}</strong></div>
      <div><span>{t("Резерв BUY этого рынка")}</span><strong>{amount(capital?.reservedAtoms ?? 0)}</strong></div>
    </div>
    <div className="mm-quote-grid">
      <div><span>{t("Риск по худшему исходу")}</span><strong>{amount(capital?.risk.worstLossAtoms ?? 0)}</strong></div>
      <div><span>{t("Лимит потерь")}</span><strong>{amount(capital?.maxLossAtoms ?? 0)}</strong></div>
      <div><span>{t("Остаток лимита")}</span><strong>{amount(Math.max(0, (capital?.maxLossAtoms ?? 0) - (capital?.risk.worstLossAtoms ?? 0)))}</strong></div>
    </div>
    <p className="inline-feedback">{t("Общий риск пилота: {used} из {limit}", { used: amount(budget?.pilotUsedRiskAtoms ?? 0), limit: amount(budget?.pilotMaxLossAtoms ?? 0) })}</p>
    {capital && capital.reservedRiskAtoms > capital.maxLossAtoms ? <p className="inline-feedback inline-feedback--error">{t("Новый лимит ниже накопленного риска. Котирование остановлено, прежний риск остаётся в бюджете пилота.")}</p> : null}
    {terminal ? <p className="inline-feedback">{t("Возвращено Treasury: {value}. Итог: {result}.", {
      value: amount(capital.returnedAtoms), result: amount(capital.returnedAtoms - capital.fundedAtoms),
    })}</p> : <div className="inventory-outcomes">{inventories.map((inventory) => {
      const risk = capital?.risk.outcomes.find((outcome) => outcome.outcomeId === inventory.outcomeId);
      return <span key={inventory.outcomeId}><strong>{t(inventory.title)}</strong><b>{formatNumber(inventory.quantity, locale)} {t("токенов")}</b>
        <small>{formatNumber(inventory.reservedQuantity, locale)} {t("в резерве")}</small>
        {risk ? <><small>{t("Остаток при победе: {value}", { value: amount(risk.terminalAtoms) })}</small><small>{t("Результат: {value}", { value: amount(risk.profitLossAtoms) })}</small></> : null}</span>;
    })}</div>}
    <p className="inline-feedback">{t("MM доступен для всех типов рынков")}. {t("Оценка действует до")} · <LocalDateTime value={capital?.fairValue?.validUntil ?? null} /></p>
    {capital?.fairValue ? <p className="inline-feedback">{capital.fairValue.source}</p> : null}
    {capital?.valuation ? <details><summary>{t("Данные и допущения модели")} · {capital.valuation.model}</summary>
      <pre style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{capital.valuation.evidenceJson}</pre></details> : null}
    <label className="mm-capital-reason">{t("Причина переключения MM")}<textarea maxLength={1000} value={switchReason}
      onChange={(event) => setSwitchReason(event.target.value)} /></label>
    <div className="mm-actions">
      <button className="button button--primary" type="button" disabled={!isSuperAdmin || !!action || !snapshot || (stopped && !canStart)}
        onClick={() => void mutate(stopped ? "start" : "stop")}>{t(stopped ? "Запустить утверждённые котировки" : "Остановить котирование")}</button>
      <button className={`button ${killSwitch ? "button--secondary" : "button--danger"}`} type="button"
        disabled={!isSuperAdmin || !!action || !snapshot || (killSwitch && (!fresh || !runtime || !capital || terminal))}
        onClick={() => void mutate("kill")}>{t(killSwitch ? "Снять kill switch" : "Kill switch")}</button>
    </div>
    {!capital ? <p className="inline-feedback">{t("Сначала подтвердите риск-капитал как SUPER_ADMIN")}</p> : null}
    {!runtime ? <p className="inline-feedback">{t("Для финансирования включите пилот и задайте общий лимит риска")}</p> : null}
    {pending ? <div className="mm-capital-proposal">
      <h3>{t("Ожидает подтверждения SUPER_ADMIN")}</h3>
      <p>{t("Автор: {id}. Версия бюджета: {revision}.", { id: pending.proposedBy, revision: pending.expectedRevision })}</p>
      <dl><dt>{t("Выделенный капитал")}</dt><dd>{amount(pending.request.capitalAtoms)}</dd>
        <dt>{t("Лимит потерь")}</dt><dd>{amount(pending.request.maxLossAtoms)}</dd>
        <dt>{t("Добавить полных наборов")}</dt><dd>{formatNumber(pending.request.completeSets, locale)}</dd>
        {quoteFields.map(([key, label]) => <div key={key}><dt>{t(label)}</dt><dd>{formatNumber(pending.request[key], locale)}</dd></div>)}</dl>
      <p>{pending.request.reason}</p>
      {pending.request.automaticModel ? <p>{t("Автоматическое обновление оценки")} · {pending.request.automaticModel}</p> : null}
      {pending.request.fairValue ? <><p>{pending.request.fairValue.source}</p>
        <p>{t("Время оценки")} · <LocalDateTime value={pending.request.fairValue.observedAt} /> · {t("Оценка действует до")} · <LocalDateTime value={pending.request.fairValue.validUntil} /></p>
        <dl>{inventories.map((item) => <div key={item.outcomeId}><dt>{t(item.title)}</dt><dd>{formatNumber((pending.request.fairValue!.probabilitiesBps[item.outcomeId] ?? 0) / 100, locale)}%</dd></div>)}</dl></> : null}
      {pendingExpired ? <p className="inline-feedback inline-feedback--error">{t("Срок оценки предложения истёк. Обновите оценку перед подтверждением.")}</p> : null}
      {pending.request.automaticModel ? <button className="button button--secondary" type="button" onClick={() => void renewPending()}
        disabled={!isSuperAdmin || !!action || !fresh || !runtime || !snapshot?.acceptsOrders || terminal || pending.expectedRevision !== (capital?.revision ?? 0)}>
        {t(action === "renew" ? "Обновление оценки…" : "Обновить оценку предложения")}</button> : null}
      <button className="button button--primary" type="button" onClick={() => void mutate("confirm")}
        disabled={!isSuperAdmin || !!action || !fresh || !runtime || !adminId || !snapshot?.acceptsOrders || terminal || pendingExpired || pending.expectedRevision !== (capital?.revision ?? 0)}>
        {t("Подтвердить параметры и выделить средства")}</button>
      <p>{t("Подтвердить может тот же SUPER_ADMIN. Второй администратор и дополнительная 2FA не требуются.")}</p>
    </div> : null}
    {!terminal ? <>
      <button className="button button--secondary" type="button" onClick={() => setExpanded(!expanded)}>{t(expanded ? "Скрыть параметры" : "Предложить капитал и параметры")}</button>
      {expanded ? <fieldset className="mm-capital-form" disabled={!isSuperAdmin || !!action || calculating}>
        <p>{t("Суммы в атомах: 10 000 атомов = 1 VUSD. Капитал — итоговая сумма выделения; наборы добавляются один раз при подтверждении.")}</p>
        <div className="mm-settings">
          {([["capitalAtoms", "Капитал, атомы"], ["maxLossAtoms", "Лимит потерь, атомы"], ["completeSets", "Добавить полных наборов"]] as const).map(([key, label]) =>
            <label key={key}>{t(label)}<div><input type="number" min="0" step="1" value={draft[key]} onChange={(event) => setDraft((previous) => ({ ...previous, [key]: Number(event.target.value) }))} /></div></label>)}
          {quoteFields.map(([key, label]) => <label key={key}>{t(label)}<div><input type="number" min="1" step="1" value={config[key]}
            onChange={(event) => setConfig((previous) => ({ ...previous, [key]: Number(event.target.value) }))} /></div></label>)}
        </div>
        <label><input type="checkbox" checked={automatic} onChange={(event) => setAutomatic(event.target.checked)} /> {t("Автоматическое обновление оценки")}</label>
        {automatic ? <>
          <p>{t("Модель обновляет только оценку этого рынка после согласования. Недостаток данных останавливает котирование. Базовые модели ещё не прошли статистическую калибровку.")}</p>
          <button className="button button--secondary" type="button" onClick={() => void calculateModel()}>{t(calculating ? "Расчёт оценки…" : "Рассчитать независимую оценку")}</button>
          {modelPreview?.valuation ? <div>
            <p>{modelPreview.valuation.model} · {t("Оценка действует до")} · <LocalDateTime value={modelPreview.valuation.fairValue.validUntil} /></p>
            <dl>{inventories.map((item) => <div key={item.outcomeId}><dt>{t(item.title)}</dt><dd>{formatNumber((modelPreview.valuation!.fairValue.probabilitiesBps[item.outcomeId] ?? 0) / 100, locale)}%</dd></div>)}</dl>
            <details><summary>{t("Данные и допущения модели")}</summary><pre style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{modelPreview.valuation.evidenceJson}</pre></details>
          </div> : null}
        </> : <>
        <p>{t("Оценка рынка: независимый источник, все исходы с суммой 10 000 bps, срок до 15 минут. При известном результате остановите MM.")}</p>
        <label className="mm-capital-reason">{t("Источник оценки")}<textarea maxLength={1000} value={fairDraft.source}
          onChange={(event) => setFairDraft((previous) => ({ ...previous, source: event.target.value }))} /></label>
        <div className="mm-settings">
          {([["observedAt", "Время оценки"], ["validUntil", "Оценка действует до"]] as const).map(([key, label]) =>
            <label key={key}>{t(label)}<div><input type="datetime-local" value={fairDraft[key]} onChange={(event) => setFairDraft((previous) => ({ ...previous, [key]: event.target.value }))} /></div></label>)}
          {inventories.map((item) => <label key={item.outcomeId}>{t(item.title)} · {t("Вероятность, bps")}<div><input type="number" min="100" max="9900" step="1"
            value={fairDraft.probabilitiesBps[item.outcomeId] ?? ""} onChange={(event) => setFairDraft((previous) => ({ ...previous,
              probabilitiesBps: { ...previous.probabilitiesBps, [item.outcomeId]: Number(event.target.value) } }))} /></div></label>)}
        </div>
        </>}
        <label className="mm-capital-reason">{t("Причина")}<textarea maxLength={1000} value={draft.reason} onChange={(event) => setDraft((previous) => ({ ...previous, reason: event.target.value }))} /></label>
        <p>{t("Новое предложение заменяет прежнее согласование. Финансирование само по себе не запускает котировки.")}</p>
        <button className="button button--primary" type="button" disabled={!fresh} onClick={() => void mutate("propose")}>{t("Отправить на согласование")}</button>
      </fieldset> : null}
    </> : null}
    {feedback ? <p role="status" className={`inline-feedback inline-feedback--${feedback.error ? "error" : "success"}`}>{t(feedback.text)}</p> : null}
    <div className="mm-guard"><Icon name="shield" width={15} height={15} /><span>{t("Автопополнения нет. После остановки позиции остаются до расчёта рынка.")}</span></div>
  </section>;
}
