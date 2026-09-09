"use client";

import { useEffect, useRef, useState } from "react";
import { AdminClientApiError, getMarketMaker, setMarketMakerKillSwitch, updateMarketMaker } from "@/lib/admin-client-api";
import type { MarketMakerConfigInput, MarketMakerResponse, MarketMonitor } from "@/lib/admin-types";
import { marketMakerStatus, savedMarketMakerConfig } from "@/lib/mm-state";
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
  const [config, setConfig] = useState(() => ({
    ...configFromInitial(initial),
    systemAccountId: initial.systemAccountId ?? eligibleSystemAccounts[0]?.id ?? (mockMode ? "mock-system-mm" : ""),
  }));
  const [snapshot, setSnapshot] = useState<MarketMakerResponse | null>(() => mockMode ? {
    config: { ...configFromInitial(initial), killSwitch: initial.killSwitch ?? false },
    state: { lastRefreshAt: initial.lastHeartbeat, lastError: null, consecutiveErrors: 0 },
    runtimeEnabled: initial.runtimeEnabled, refreshSeconds: 5, activeQuotes: 0, reservedQuoteAtoms: 0,
    inventories: initial.inventories ?? [], acceptsOrders: false, observedAt: initial.lastHeartbeat,
  } : null);
  const [nowMilliseconds, setNowMilliseconds] = useState(0);
  const [expanded, setExpanded] = useState(false);
  const [requestState, setRequestState] = useState<RequestState>(mockMode ? "idle" : "loading");
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);
  const requestVersion = useRef(0);
  const busy = useRef(false);
  const runtimeLocked = !(snapshot?.runtimeEnabled ?? initial.runtimeEnabled);
  const killSwitch = snapshot?.config.killSwitch ?? initial.killSwitch ?? false;
  const hasRemoteConfig = snapshot !== null;
  const saved = snapshot ? savedMarketMakerConfig(snapshot.config) : configFromInitial(initial);
  const dirty = JSON.stringify(config) !== JSON.stringify(saved);
  const reservedQuoteAtoms = snapshot?.reservedQuoteAtoms ?? 0;
  const usage = saved.maxCashBudgetAtoms > 0 ? Math.round(reservedQuoteAtoms / saved.maxCashBudgetAtoms * 100) : 0;
  const inventories = snapshot?.inventories.length ? snapshot.inventories : initial.inventories ?? [];
  const inventoryTotal = inventories.reduce((total, inventory) => total + inventory.quantity, 0);

  useEffect(() => {
    if (mockMode) return;
    let cancelled = false;
    const read = async (first: boolean) => {
      const version = ++requestVersion.current;
      try {
        const remote = await getMarketMaker(marketId);
        if (cancelled || version !== requestVersion.current) return;
        setSnapshot(remote);
        setNowMilliseconds(Date.now());
        if (first) setConfig(savedMarketMakerConfig(remote.config));
      } catch (error) {
        if (cancelled || version !== requestVersion.current) return;
        if (error instanceof AdminClientApiError && error.status === 404) setSnapshot(null);
        else setFeedback({ tone: "error", text: t("Не удалось подтвердить состояние MM") });
      } finally {
        if (first && !cancelled && version === requestVersion.current) setRequestState("idle");
      }
    };
    void read(true);
    const timer = window.setInterval(() => {
      setNowMilliseconds(Date.now());
      if (!busy.current) void read(false);
    }, 5_000);
    return () => { cancelled = true; requestVersion.current++; window.clearInterval(timer); };
  }, [marketId, mockMode, t]);

  const setNumber = (key: keyof MarketMakerConfigInput, value: string) => {
    setConfig((current) => ({ ...current, [key]: Number(value) }));
  };

  const mutate = async (action: "save" | "kill") => {
    const activeKillSwitch = action === "kill" ? !killSwitch : killSwitch;
    if (action === "kill" && activeKillSwitch && !window.confirm(t("Активировать kill switch и снять котировки System MM?"))) return;
    if (action === "save") {
      const numeric = [config.spreadAtoms, config.levels, config.levelSpacingAtoms, config.quoteSize, config.maxCashBudgetAtoms, config.maxInventoryPerOutcome];
      if (!config.systemAccountId || numeric.some((value) => !Number.isSafeInteger(value) || value <= 0) ||
          config.spreadAtoms < 2 || config.spreadAtoms >= 10_000 || config.levels > 10 || config.levelSpacingAtoms >= 10_000) {
        setFeedback({ tone: "error", text: t("Проверьте лимиты: spread 2–9999 atoms, levels 1–10, остальные значения должны быть положительными.") });
        return;
      }
    }
    busy.current = true;
    const version = ++requestVersion.current;
    setRequestState(action === "save" ? "saving" : "kill");
    setFeedback(null);
    try {
      let error: string | null = null;
      let remote: MarketMakerResponse;
      if (mockMode && snapshot) {
        remote = { ...snapshot, config: { ...(action === "save" ? config : snapshot.config), killSwitch: activeKillSwitch } };
      } else {
        const result = action === "save"
          ? await updateMarketMaker(marketId, config)
          : await setMarketMakerKillSwitch(marketId, activeKillSwitch);
        error = result.error;
        remote = await getMarketMaker(marketId);
      }
      if (version !== requestVersion.current) return;
      setSnapshot(remote);
      setNowMilliseconds(Date.now());
      if (action === "save") { setConfig(savedMarketMakerConfig(remote.config)); setExpanded(false); }
      setFeedback(error
        ? { tone: "error", text: t("Настройки сохранены, но котирование остановлено с ошибкой.") }
        : { tone: "success", text: t(action === "save" ? "Конфигурация MM сохранена" : activeKillSwitch ? "Kill switch активирован" : "Kill switch снят") });
    } catch {
      if (version === requestVersion.current) setFeedback({ tone: "error", text: t("Не удалось подтвердить состояние MM") });
    } finally {
      if (version === requestVersion.current) setRequestState("idle");
      busy.current = false;
    }
  };

  const status = requestState === "loading" ? "загрузка конфигурации…" : runtimeLocked ? "Отключён на запуске" : marketMakerStatus(snapshot, nowMilliseconds);
  const active = status === "Котирование активно";
  const heartbeat = snapshot?.state?.lastRefreshAt;
  const heartbeatText = heartbeat && Number.isFinite(Date.parse(heartbeat))
    ? new Intl.DateTimeFormat(locale === "ru" ? "ru-RU" : "en-US", { dateStyle: "short", timeStyle: "medium" }).format(new Date(heartbeat))
    : t("Обновлений ещё не было");

  return (
    <section className="panel mm-panel">
      <div className="mm-panel__top">
        <div><span className="section-icon"><Icon name="zap" width={19} height={19} /></span><div><h2>{t("System MM · будущий этап")}</h2><p>{runtimeLocked ? t("На запуске Premarex не выставляет собственные заявки") : initial.strategy}</p></div></div>
        <label className="switch" title={runtimeLocked ? t("Функция физически отключена конфигурацией запуска") : undefined}><input type="checkbox" checked={config.enabled} onChange={(event) => { setConfig((current) => ({ ...current, enabled: event.target.checked })); setExpanded(true); }} disabled={runtimeLocked || requestState !== "idle"} aria-label={t("Включить System MM")} /><span /></label>
      </div>
      <div className={`mm-state mm-state--${active ? "on" : "off"}`}><span /><strong>{t(status)}</strong><small>{t("Последнее обновление: {value}", { value: heartbeatText })}</small></div>
      <div className="mm-quote-grid"><div><span>{t("Справедливая цена")}</span><strong>{formatContractPrice(initial.fairValue, locale)}</strong></div><div><span>{t("Целевой спред")}</span><strong>{formatVusdFromAtoms(config.spreadAtoms, false, locale)}</strong></div><div><span>{t("Размер ордера")}</span><strong>{formatNumber(config.quoteSize, locale)}</strong></div></div>
      <div className="inventory-block">
        <div className="inventory-head"><span>{t("Инвентарь")}</span><b>{formatNumber(inventoryTotal, locale)} / {formatNumber(config.maxInventoryPerOutcome, locale)}</b></div>
        <div className="inventory-outcomes">{inventories.map((inventory) => <span key={inventory.outcomeId}><strong>{t(inventory.title)}</strong><b>{formatNumber(inventory.quantity, locale)}</b><small>{formatNumber(inventory.reservedQuantity, locale)} {t("в резерве")}</small></span>)}</div>
      </div>
      <div className="treasury-block"><div><span>{t("Резерв BUY этого рынка")}</span><strong>{formatVusdFromAtoms(reservedQuoteAtoms, true, locale)} <small>{t("из {value}", { value: formatVusdFromAtoms(config.maxCashBudgetAtoms, true, locale) })}</small></strong></div><div className="progress-bar"><span style={{ width: `${Math.min(100, usage)}%` }} /></div></div>
      {!runtimeLocked && expanded ? <div className="mm-settings mm-settings--api">
        <label>{t("Системный аккаунт")} <div><select value={config.systemAccountId} onChange={(event) => setConfig((current) => ({ ...current, systemAccountId: event.target.value }))} disabled={hasRemoteConfig}>{eligibleSystemAccounts.length ? eligibleSystemAccounts.map((account) => <option value={account.id} key={account.id}>{account.name}</option>) : <option value={config.systemAccountId}>{config.systemAccountId || t("Нет доступного аккаунта")}</option>}</select></div></label>
        <label>{t("Спред, атомы")} <div><input type="number" min="2" max="9999" value={config.spreadAtoms} onChange={(event) => setNumber("spreadAtoms", event.target.value)} /></div></label>
        <label>{t("Уровни котирования")} <div><input type="number" min="1" max="10" value={config.levels} onChange={(event) => setNumber("levels", event.target.value)} /></div></label>
        <label>{t("Шаг уровней")} <div><input type="number" min="1" value={config.levelSpacingAtoms} onChange={(event) => setNumber("levelSpacingAtoms", event.target.value)} /></div></label>
        <label>{t("Размер котировки")} <div><input type="number" min="1" value={config.quoteSize} onChange={(event) => setNumber("quoteSize", event.target.value)} /></div></label>
        <label>{t("Бюджет заявок BUY, атомы")} <div><input type="number" min="1" value={config.maxCashBudgetAtoms} onChange={(event) => setNumber("maxCashBudgetAtoms", event.target.value)} /></div></label>
        <label>{t("Максимальный инвентарь")} <div><input type="number" min="1" value={config.maxInventoryPerOutcome} onChange={(event) => setNumber("maxInventoryPerOutcome", event.target.value)} /></div></label>
      </div> : null}
      {dirty && !runtimeLocked ? <p className="inline-feedback">{t("Есть несохранённые изменения")}</p> : null}
      {feedback ? <div className={`inline-feedback inline-feedback--${feedback.tone}`}>{feedback.text}</div> : null}
      <div className="mm-actions">
        {runtimeLocked ? <Badge tone="neutral">{t("Функция отключена · MarketMaker:Enabled=false")}</Badge> : <>
          {expanded ? <button className="button button--primary" type="button" onClick={() => void mutate("save")} disabled={requestState !== "idle"}>{requestState === "saving" ? <span className="button-spinner" /> : <Icon name="check" width={15} height={15} />} {t(requestState === "saving" ? "Сохраняем…" : "Сохранить")}</button> : <button className="button button--secondary" type="button" onClick={() => setExpanded(true)} disabled={requestState === "loading"}><Icon name="sliders" width={15} height={15} /> {t("Параметры")}</button>}
          <button className={`button ${killSwitch ? "button--secondary" : "button--danger"}`} type="button" onClick={() => void mutate("kill")} disabled={requestState !== "idle" || !hasRemoteConfig}>{requestState === "kill" ? <span className={killSwitch ? "button-spinner button-spinner--dark" : "button-spinner"} /> : <Icon name={killSwitch ? "play" : "pause"} width={15} height={15} />} {t(killSwitch ? "Снять kill switch" : "Kill switch")}</button>
        </>}
      </div>
      <div className="mm-guard"><Icon name="shield" width={15} height={15} /><span>{t(runtimeLocked ? "Включение потребует отдельного пилота, риск-капитала и двух подтверждений" : "Бюджет BUY ограничивает заявки; он не является лимитом общего убытка.")}</span><Badge tone={active ? "positive" : "warning"}>{t(active ? "Котирование активно" : "Остановлено")}</Badge></div>
    </section>
  );
}
