"use client";

import { useEffect, useState } from "react";
import { AdminClientApiError, getMarketMaker, setMarketMakerKillSwitch, updateMarketMaker } from "@/lib/admin-client-api";
import type { MarketMakerConfigInput, MarketMonitor } from "@/lib/admin-types";
import { formatContractPrice, formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { useAdminI18n } from "@/i18n/provider";
import { Badge } from "./ui";
import { Icon } from "./icon";

type MmState = MarketMonitor["mm"];
type EligibleSystemAccount = NonNullable<MarketMonitor["eligibleSystemAccounts"]>[number];
type RequestState = "idle" | "loading" | "saving" | "kill";

const configFromInitial = (initial: MmState): MarketMakerConfigInput => ({
  systemAccountId: initial.systemAccountId ?? "",
  enabled: initial.enabled,
  spreadAtoms: initial.spreadAtoms ?? Math.max(2, Math.round(initial.targetSpread * 100)),
  levels: initial.levels ?? 3,
  levelSpacingAtoms: initial.levelSpacingAtoms ?? 100,
  quoteSize: initial.quoteSize ?? initial.orderSize,
  maxCashBudgetAtoms: initial.maxCashBudgetAtoms ?? initial.treasuryLimitAtoms,
  maxInventoryPerOutcome: initial.maxInventoryPerOutcome ?? initial.maxInventory,
});

export function MmControl({ marketId, initial, eligibleSystemAccounts, mockMode }: { marketId: string; initial: MmState; eligibleSystemAccounts: EligibleSystemAccount[]; mockMode: boolean }) {
  const { locale, t } = useAdminI18n();
  const runtimeLocked = !initial.runtimeEnabled;
  const [config, setConfig] = useState(() => ({
    ...configFromInitial(initial),
    systemAccountId: initial.systemAccountId ?? eligibleSystemAccounts[0]?.id ?? (mockMode ? "mock-system-mm" : ""),
  }));
  const [hasRemoteConfig, setHasRemoteConfig] = useState(Boolean(initial.systemAccountId) || mockMode);
  const [killSwitch, setKillSwitch] = useState(initial.killSwitch ?? false);
  const [expanded, setExpanded] = useState(false);
  const [requestState, setRequestState] = useState<RequestState>(mockMode ? "idle" : "loading");
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const usage = initial.treasuryLimitAtoms > 0 ? Math.round((initial.treasuryUsedAtoms / initial.treasuryLimitAtoms) * 100) : 0;
  const inventories = initial.inventories?.length ? [...initial.inventories].sort((left, right) => left.sortOrder - right.sortOrder) : [
    { outcomeId: "yes", title: "ДА", sortOrder: 0, quantity: initial.currentYesInventory, reservedQuantity: 0 },
    { outcomeId: "no", title: "НЕТ", sortOrder: 1, quantity: initial.currentNoInventory, reservedQuantity: 0 },
  ];
  const inventoryTotal = inventories.reduce((total, inventory) => total + inventory.quantity, 0);

  useEffect(() => {
    if (mockMode) return;
    let cancelled = false;
    getMarketMaker(marketId)
      .then(({ config: remote }) => {
        if (cancelled) return;
        setConfig({
          systemAccountId: remote.systemAccountId,
          enabled: remote.enabled,
          spreadAtoms: remote.spreadAtoms,
          levels: remote.levels,
          levelSpacingAtoms: remote.levelSpacingAtoms,
          quoteSize: remote.quoteSize,
          maxCashBudgetAtoms: remote.maxCashBudgetAtoms,
          maxInventoryPerOutcome: remote.maxInventoryPerOutcome,
        });
        setKillSwitch(remote.killSwitch);
        setHasRemoteConfig(true);
        setRequestState("idle");
      })
      .catch((error) => {
        if (cancelled) return;
        setRequestState("idle");
        setFeedback({ tone: error instanceof AdminClientApiError && error.status === 404 ? "success" : "error", text: t(error instanceof AdminClientApiError && error.status === 404 ? runtimeLocked ? "MM не настроен — это ожидаемо для режима запуска между участниками." : "MM ещё не настроен: выберите параметры и создайте конфигурацию." : error instanceof Error ? error.message : "Не удалось загрузить MM") });
      });
    return () => { cancelled = true; };
  }, [marketId, mockMode, runtimeLocked, t]);

  const setNumber = (key: keyof MarketMakerConfigInput, value: string) => {
    setConfig((current) => ({ ...current, [key]: Number(value) }));
  };

  const save = async () => {
    if (!config.systemAccountId) {
      setFeedback({ tone: "error", text: t("API не вернул system account для MM; создание новой конфигурации пока недоступно.") });
      return;
    }
    const numeric = [config.spreadAtoms, config.levels, config.levelSpacingAtoms, config.quoteSize, config.maxCashBudgetAtoms, config.maxInventoryPerOutcome];
    if (numeric.some((value) => !Number.isFinite(value) || value <= 0) || config.spreadAtoms < 2 || config.spreadAtoms >= 10_000 || config.levels > 10) {
      setFeedback({ tone: "error", text: t("Проверьте лимиты: spread 2–9999 atoms, levels 1–10, остальные значения должны быть положительными.") });
      return;
    }
    setRequestState("saving");
    setFeedback(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else await updateMarketMaker(marketId, config);
      setHasRemoteConfig(true);
      setFeedback({ tone: "success", text: t(mockMode ? "Mock-настройки сохранены" : "Конфигурация MM сохранена") });
      setExpanded(false);
    } catch (error) {
      setFeedback({ tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось сохранить MM") });
    } finally {
      setRequestState("idle");
    }
  };

  const toggleKillSwitch = async () => {
    const active = !killSwitch;
    if (active && !window.confirm(t("Активировать kill switch и снять котировки System MM?"))) return;
    setRequestState("kill");
    setFeedback(null);
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else await setMarketMakerKillSwitch(marketId, active);
      setKillSwitch(active);
      setFeedback({ tone: "success", text: t(active ? "Kill switch активирован" : "Kill switch снят") });
    } catch (error) {
      setFeedback({ tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось изменить kill switch") });
    } finally {
      setRequestState("idle");
    }
  };

  const active = initial.runtimeEnabled && config.enabled && !killSwitch;

  return (
    <section className="panel mm-panel">
      <div className="mm-panel__top">
        <div><span className="section-icon"><Icon name="zap" width={19} height={19} /></span><div><h2>{t("System MM · будущий этап")}</h2><p>{runtimeLocked ? t("На запуске Premarex не выставляет собственные заявки") : initial.strategy}</p></div></div>
        <label className="switch" title={runtimeLocked ? t("Функция физически отключена конфигурацией запуска") : undefined}><input type="checkbox" checked={active} onChange={(event) => setConfig((current) => ({ ...current, enabled: event.target.checked }))} disabled={runtimeLocked || requestState !== "idle"} aria-label={t("Включить System MM")} /><span /></label>
      </div>
      <div className={`mm-state mm-state--${active ? "on" : "off"}`}><span /><strong>{t(runtimeLocked ? "Отключён на запуске" : killSwitch ? "Kill switch активен" : active ? "Котирование активно" : "Котирование остановлено")}</strong><small>{t(runtimeLocked ? "торгуют только участники" : requestState === "loading" ? "загрузка конфигурации…" : "heartbeat · 2 сек назад")}</small></div>
      <div className="mm-quote-grid"><div><span>{t("Справедливая цена")}</span><strong>{formatContractPrice(initial.fairValue, locale)}</strong></div><div><span>{t("Целевой спред")}</span><strong>{formatVusdFromAtoms(config.spreadAtoms, false, locale)}</strong></div><div><span>{t("Размер ордера")}</span><strong>{formatNumber(config.quoteSize, locale)}</strong></div></div>
      <div className="inventory-block">
        <div className="inventory-head"><span>{t("Инвентарь")}</span><b>{formatNumber(inventoryTotal, locale)} / {formatNumber(config.maxInventoryPerOutcome, locale)}</b></div>
        <div className="inventory-outcomes">{inventories.map((inventory) => <span key={inventory.outcomeId}><strong>{t(inventory.title)}</strong><b>{formatNumber(inventory.quantity, locale)}</b><small>{formatNumber(inventory.reservedQuantity, locale)} {t("в резерве")}</small></span>)}</div>
      </div>
      <div className="treasury-block"><div><span>{t("Казначейство")}</span><strong>{formatVusdFromAtoms(initial.treasuryUsedAtoms, true, locale)} <small>{t("из {value}", { value: formatVusdFromAtoms(config.maxCashBudgetAtoms, true, locale) })}</small></strong></div><div className="progress-bar"><span style={{ width: `${Math.min(100, usage)}%` }} /></div></div>
      {!runtimeLocked && expanded ? <div className="mm-settings mm-settings--api">
        <label>{t("Системный аккаунт")} <div><select value={config.systemAccountId} onChange={(event) => setConfig((current) => ({ ...current, systemAccountId: event.target.value }))} disabled={Boolean(initial.systemAccountId)}>{eligibleSystemAccounts.length ? eligibleSystemAccounts.map((account) => <option value={account.id} key={account.id}>{account.name}</option>) : <option value={config.systemAccountId}>{config.systemAccountId || t("Нет доступного аккаунта")}</option>}</select></div></label>
        <label>{t("Спред, атомы")} <div><input type="number" min="2" max="9999" value={config.spreadAtoms} onChange={(event) => setNumber("spreadAtoms", event.target.value)} /></div></label>
        <label>{t("Уровни котирования")} <div><input type="number" min="1" max="10" value={config.levels} onChange={(event) => setNumber("levels", event.target.value)} /></div></label>
        <label>{t("Шаг уровней")} <div><input type="number" min="1" value={config.levelSpacingAtoms} onChange={(event) => setNumber("levelSpacingAtoms", event.target.value)} /></div></label>
        <label>{t("Размер котировки")} <div><input type="number" min="1" value={config.quoteSize} onChange={(event) => setNumber("quoteSize", event.target.value)} /></div></label>
        <label>{t("Денежный лимит")} <div><input type="number" min="1" value={config.maxCashBudgetAtoms} onChange={(event) => setNumber("maxCashBudgetAtoms", event.target.value)} /></div></label>
        <label>{t("Максимальный инвентарь")} <div><input type="number" min="1" value={config.maxInventoryPerOutcome} onChange={(event) => setNumber("maxInventoryPerOutcome", event.target.value)} /></div></label>
      </div> : null}
      {feedback ? <div className={`inline-feedback inline-feedback--${feedback.tone}`}>{feedback.text}</div> : null}
      <div className="mm-actions">
        {runtimeLocked ? <Badge tone="neutral">{t("Функция отключена · MarketMaker:Enabled=false")}</Badge> : <>
          {expanded ? <button className="button button--primary" type="button" onClick={() => void save()} disabled={requestState !== "idle"}>{requestState === "saving" ? <span className="button-spinner" /> : <Icon name="check" width={15} height={15} />} {t(requestState === "saving" ? "Сохраняем…" : "Сохранить")}</button> : <button className="button button--secondary" type="button" onClick={() => setExpanded(true)} disabled={requestState === "loading"}><Icon name="sliders" width={15} height={15} /> {t("Параметры")}</button>}
          <button className={`button ${killSwitch ? "button--secondary" : "button--danger"}`} type="button" onClick={() => void toggleKillSwitch()} disabled={requestState !== "idle" || !hasRemoteConfig}>{requestState === "kill" ? <span className={killSwitch ? "button-spinner button-spinner--dark" : "button-spinner"} /> : <Icon name={killSwitch ? "play" : "pause"} width={15} height={15} />} {t(killSwitch ? "Снять kill switch" : "Kill switch")}</button>
        </>}
      </div>
      <div className="mm-guard"><Icon name="shield" width={15} height={15} /><span>{t(runtimeLocked ? "Включение потребует отдельного пилота, риск-капитала и двух подтверждений" : "Лимиты риска применяются независимо от стратегии")}</span><Badge tone={runtimeLocked || killSwitch ? "warning" : "positive"}>{t(runtimeLocked ? "Запуск отключён" : killSwitch ? "Остановлено" : "Под защитой")}</Badge></div>
    </section>
  );
}
