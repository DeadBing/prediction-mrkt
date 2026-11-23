"use client";

import { useEffect, useRef, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { fundAutomaticMarketMaking, getAutomaticHistory, getAutomaticMarketMaking, resetAutomaticLossStop, updateAutomaticMarketMaking } from "@/lib/admin-client-api";
import { applyMockAutomaticFunding, applyMockAutomaticLossStopReset, applyMockAutomaticSettings, mockAutomaticHistory } from "@/lib/automatic-market-making-mock";
import { automaticErrorMessages, automaticModes, automaticStatusLabels, filterAutomaticMarkets, formatAutomaticAtoms, type AutomaticFundingRequest, type AutomaticHistoryPage, type AutomaticLossStopResetRequest, type AutomaticMarket, type AutomaticSettingsRequest, type AutomaticSnapshot } from "@/lib/automatic-market-making";
import { automaticSections, type AutomaticSection } from "@/lib/automatic-market-making-fields";
import { mmErrorMessages, mmVusdToAtoms, type MarketMakingSnapshot } from "@/lib/market-making";
import { AutomaticSettingsEditor } from "./automatic-settings-editor";
import { MarketMakingControl } from "./market-making-control";
import { Badge, PageHeader } from "./ui";
import { Icon } from "./icon";
import { MmInfo } from "./mm-info";

export function AutomaticMarketMakingControl({ initial, classic, mockMode }: { initial: AutomaticSnapshot; classic: MarketMakingSnapshot; mockMode: boolean }) {
  const { t, locale } = useAdminI18n();
  const [snapshot, setSnapshot] = useState(initial);
  const [section, setSection] = useState<AutomaticSection>("overview");
  const [category, setCategory] = useState("");
  const [mode, setMode] = useState("");
  const [status, setStatus] = useState("");
  const [query, setQuery] = useState("");
  const [selectedMarket, setSelectedMarket] = useState<string | null>(null);
  const [editorKey, setEditorKey] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [historyRevision, setHistoryRevision] = useState(0);
  const saving = useRef(false);
  const readVersion = useRef(0);
  const visible = filterAutomaticMarkets(snapshot.markets, category, mode, status, query);
  const money = (atoms: number) => formatAutomaticAtoms(atoms, locale);
  const percent = (value: number) => `${(value * 100).toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 2 })}%`;
  const categoryName = (id: string) => t(snapshot.categories.find(item => item.id === id)?.title ?? id);
  const statusName = (value: string) => t(automaticStatusLabels[value] ?? value);
  const reasonText = (value: string) => t(automaticErrorMessages[value] ?? mmErrorMessages[value] ?? value);
  useEffect(() => {
    if (mockMode) return;
    let cancelled = false; let inFlight = false;
    const refresh = async () => {
      if (inFlight || saving.current || document.visibilityState === "hidden") return;
      inFlight = true; const version = ++readVersion.current;
      try { const next = await getAutomaticMarketMaking(); if (!cancelled && version === readVersion.current) setSnapshot(next); }
      catch (failure) { if (!cancelled && version === readVersion.current) setError(failure instanceof Error ? failure.message : "Не удалось обновить Automatic."); }
      finally { inFlight = false; }
    };
    const timer = window.setInterval(() => void refresh(), 5_000);
    const onVisible = () => { if (document.visibilityState === "visible") void refresh(); };
    document.addEventListener("visibilitychange", onVisible);
    return () => { cancelled = true; window.clearInterval(timer); document.removeEventListener("visibilitychange", onVisible); };
  }, [mockMode]);
  async function refresh() {
    if (saving.current) return;
    const version = ++readVersion.current; setError(""); setHistoryRevision(value => value + 1);
    try { if (!mockMode) { const next = await getAutomaticMarketMaking(); if (version === readVersion.current) setSnapshot(next); } }
    catch (failure) { if (version === readVersion.current) setError(failure instanceof Error ? failure.message : "Не удалось обновить Automatic."); }
  }
  async function save(input: AutomaticSettingsRequest) {
    if (saving.current) throw new Error("Дождитесь завершения текущей операции.");
    saving.current = true; ++readVersion.current; setBusy(true); setError(""); setNotice("");
    try { const next = mockMode ? applyMockAutomaticSettings(snapshot, input) : await updateAutomaticMarketMaking(input); setSnapshot(next); setNotice("Настройки Automatic сохранены."); setHistoryRevision(value => value + 1); }
    finally { saving.current = false; setBusy(false); }
  }
  async function fund(marketId: string, input: AutomaticFundingRequest) {
    if (saving.current) throw new Error("Дождитесь завершения текущей операции.");
    saving.current = true; ++readVersion.current; setBusy(true); setError(""); setNotice("");
    try { const next = mockMode ? applyMockAutomaticFunding(snapshot, marketId, input) : await fundAutomaticMarketMaking(marketId, input); setSnapshot(next); setNotice("Капитал Smart MM выделен."); }
    finally { saving.current = false; setBusy(false); }
  }
  async function resetLossStop(input: AutomaticLossStopResetRequest) {
    if (saving.current) throw new Error("Дождитесь завершения текущей операции.");
    saving.current = true;
    ++readVersion.current;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const next = mockMode ? applyMockAutomaticLossStopReset(snapshot, input) : await resetAutomaticLossStop(input);
      setSnapshot(next);
      setNotice("Стоп-лосс Automatic сброшен.");
    } finally {
      saving.current = false;
      setBusy(false);
    }
  }
  function openSettings(market: AutomaticMarket) { setSelectedMarket(market.marketId); setEditorKey(value => value + 1); setSection(market.tradingMode === "P2POnly" ? "p2p" : "automatic"); }
  const riskMarket = snapshot.markets.find(market => market.marketId === selectedMarket) ?? snapshot.markets[0];
  return <div className="mm-workspace amm-workspace">
    <PageHeader title="Market Making" description={t("Режимы исполнения, ликвидность участников и риск компании.")} actions={<button type="button" className="button button--secondary" disabled={busy} onClick={() => void refresh()}><Icon name="refresh" width={16} height={16} />{t("Обновить")}</button>} />
    <nav className="amm-tabs" aria-label={t("Разделы Market Making")}>{automaticSections.map(item => <button key={item.key} type="button" className={section === item.key ? "amm-tab amm-tab--active" : "amm-tab"} aria-current={section === item.key ? "page" : undefined} onClick={() => { setSection(item.key); setNotice(""); }}>{t(item.label)}</button>)}</nav>
    {!snapshot.canManage && section !== "classic" && <p className="ops-notice ops-notice--warning">{t("Просмотр доступен администратору. Изменения доступны только SUPER_ADMIN.")}</p>}
    {!snapshot.runtimeEnabled && section !== "classic" && <p className="ops-notice ops-notice--warning">{t("Automatic отключён конфигурацией запуска. Настройки можно подготовить, исполнение недоступно.")}</p>}
    {error && <p role="alert" className="mm-error">{reasonText(error)}</p>}{notice && <p role="status" className="mm-success">{t(notice)}</p>}
    {section !== "classic" && <div className="mm-periods"><span>{t("Обновлено: {time}", { time: new Date(snapshot.updatedAt).toLocaleString(locale === "en" ? "en-GB" : "ru-RU", { timeZone: "UTC" }) })} UTC</span><span>{t("Автообновление каждые 5 секунд")}</span></div>}
    <div hidden={section !== "classic"}><MarketMakingControl initial={classic} mockMode={mockMode} embedded /></div>
    {section === "overview" && <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Обзор рынков")}</h2><p>{t("Оборот и комиссии показывают фактические исполнения. Риск сохраняется при смене режима.")}</p></div></div>
      <div className="amm-filters"><div className="ops-field"><label htmlFor="amm-category-filter">{t("Категория")}</label><select id="amm-category-filter" value={category} onChange={event => setCategory(event.target.value)}><option value="">{t("Все категории")}</option>{snapshot.categories.map(item => <option key={item.id} value={item.id}>{t(item.title)}</option>)}</select></div><div className="ops-field"><label htmlFor="amm-mode-filter">{t("Режим исполнения")}</label><select id="amm-mode-filter" value={mode} onChange={event => setMode(event.target.value)}><option value="">{t("Все режимы")}</option>{automaticModes.map(item => <option value={item.value} key={item.value}>{item.label}</option>)}</select></div><div className="ops-field"><label htmlFor="amm-status-filter">{t("Статус")}</label><select id="amm-status-filter" value={status} onChange={event => setStatus(event.target.value)}><option value="">{t("Все статусы")}</option>{["Active", "Disabled", "Paused"].map(value => <option key={value} value={value}>{statusName(value)}</option>)}</select></div><div className="ops-field"><label htmlFor="amm-search">{t("Название или ID рынка")}</label><input id="amm-search" type="search" value={query} onChange={event => setQuery(event.target.value)} /></div></div>
      <div className="table-wrap"><table className="data-table ops-table amm-overview"><thead><tr>{["Категория", "Рынок", "Режим исполнения", "Статус", "Состояние MM", "Текущий риск / лимит", "Дневной объём", "Месячный объём", "Объём MM", "Объём P2P", "Доля P2P", "Полученные комиссии", "Настройки"].map(label => <th key={label}>{t(label)}</th>)}</tr></thead><tbody>{visible.map(market => <tr key={market.marketId}><td>{categoryName(market.categoryId)}</td><td><strong>{t(market.title)}</strong><small>{market.marketId}</small></td><td>{automaticModes.find(item => item.value === market.tradingMode)?.label}</td><td><Badge tone={market.status === "Active" ? "positive" : "neutral"}>{statusName(market.status)}</Badge></td><td><Badge tone={market.mmStatus === "Active" ? "positive" : market.mmStatus === "RiskLimited" ? "warning" : "neutral"}>{statusName(market.mmStatus)}</Badge></td><td>{money(market.currentRiskAtoms)} / {money(market.effective.eventRiskLimitAtoms)}</td><td>{money(market.dailyVolumeAtoms)}</td><td>{money(market.monthlyVolumeAtoms)}</td><td>{money(market.mmVolumeAtoms)}</td><td>{money(market.p2pVolumeAtoms)}</td><td>{percent(market.p2pFillRate)}</td><td>{money(market.feesEarnedAtoms)}</td><td><button type="button" className="button button--ghost" aria-label={t("Настройки: {market}", { market: t(market.title) })} onClick={() => openSettings(market)}>{t("Настройки")}</button></td></tr>)}</tbody></table></div>{visible.length === 0 && <p className="amm-empty">{t("Нет рынков по выбранным фильтрам.")}</p>}
    </section>}
    {(section === "p2p" || section === "automatic") && <AutomaticSettingsEditor key={editorKey} snapshot={snapshot} section={section} selectedMarket={selectedMarket} busy={busy} onSave={save} onResetLossStop={resetLossStop} />}
    {section === "risk" && <><section className="panel mm-settings-panel"><h2>{t("Мониторинг риска")}</h2><div className="ops-field"><label htmlFor="amm-risk-market">{t("Рынок")}</label><select id="amm-risk-market" value={riskMarket?.marketId ?? ""} onChange={event => setSelectedMarket(event.target.value)}>{snapshot.markets.map(market => <option key={market.marketId} value={market.marketId}>{t(market.title)}</option>)}</select></div></section>{riskMarket ? <>
      <section className="ops-metrics amm-risk-metrics">{[
        ["Режим исполнения", automaticModes.find(item => item.value === riskMarket.tradingMode)?.label ?? riskMarket.tradingMode], ["Состояние Smart MM", statusName(riskMarket.mmStatus)], ["LMSR b", String(riskMarket.effective.lmsrB)],
        ["Цена YES", money(riskMarket.yesPriceAtoms)], ["Цена NO", money(riskMarket.noPriceAtoms)], ["Обязательства YES (контракты)", String(riskMarket.yesContracts)], ["Обязательства NO (контракты)", String(riskMarket.noContracts)],
        ["Результат при YES", money(riskMarket.resultYesAtoms)], ["Результат при NO", money(riskMarket.resultNoAtoms)], ["Текущий риск", money(riskMarket.currentRiskAtoms)], ["Лимит риска события", money(riskMarket.effective.eventRiskLimitAtoms)],
        ["Зарезервированный капитал", money(riskMarket.reservedCapitalAtoms)], ["Доступный капитал", money(riskMarket.availableCapitalAtoms)], ["Объём MM", money(riskMarket.mmVolumeAtoms)], ["Объём P2P", money(riskMarket.p2pVolumeAtoms)], ["Доля P2P", percent(riskMarket.p2pFillRate)],
        ["Полученные комиссии", money(riskMarket.feesEarnedAtoms)], ["Реализованный P&L", money(riskMarket.realizedPnlAtoms)], ["Прочие расходы", money(riskMarket.otherCostsAtoms)], ["Чистый P&L компании", money(riskMarket.netCompanyPnlAtoms)], ["Худший P&L компании", money(riskMarket.worstCaseCompanyPnlAtoms)],
      ].map(([label, value]) => <article className="ops-metric" key={label}><span>{t(label)}</span><strong>{value}</strong></article>)}</section>
      {riskMarket.blockers.length > 0 && <section className="ops-notice ops-notice--warning"><div><strong>{t("Причины ограничения Smart MM")}</strong><ul>{riskMarket.blockers.map(blocker => <li key={blocker}>{reasonText(blocker)}</li>)}</ul></div></section>}
      <FundingForm key={riskMarket.marketId} snapshot={snapshot} market={riskMarket} busy={busy} onFund={fund} />
      <button type="button" className="button button--secondary" onClick={() => { setSelectedMarket(riskMarket.marketId); setSection("history"); }}>{t("История котировок и риска")}</button>
    </> : <p className="amm-empty">{t("Рынки пока отсутствуют.")}</p>}</>}
    {section === "history" && <ExecutionHistory snapshot={snapshot} mockMode={mockMode} initialMarket={selectedMarket ?? ""} revision={historyRevision} />}
  </div>;
}

function FundingForm({ snapshot, market, busy, onFund }: { snapshot: AutomaticSnapshot; market: AutomaticMarket; busy: boolean; onFund: (marketId: string, input: AutomaticFundingRequest) => Promise<void> }) {
  const { t, locale } = useAdminI18n();
  const [capital, setCapital] = useState(""); const [loss, setLoss] = useState(""); const [sets, setSets] = useState(""); const [reason, setReason] = useState(""); const [confirmed, setConfirmed] = useState(false); const [error, setError] = useState("");
  const operation = useRef<AutomaticFundingRequest | null>(null);
  const disabled = busy || !snapshot.canManage || !snapshot.runtimeEnabled || market.status !== "Active" || (market.tradingMode === "ClassicMm" && market.mmStatus === "Active");
  function changed() { operation.current = null; setConfirmed(false); setError(""); }
  async function submit() {
    try {
      setError("");
      const capitalAtoms = mmVusdToAtoms(capital); const maxLossAtoms = mmVusdToAtoms(loss);
      if (!confirmed || capitalAtoms <= 0 || maxLossAtoms < 0 || maxLossAtoms > capitalAtoms || !/^\d+$/.test(sets) || !Number.isSafeInteger(Number(sets)) || Number(sets) * 10_000 > capitalAtoms || reason.trim().length < 5) throw new Error("Проверьте капитал, лимит потерь, полные наборы и причину");
      operation.current ??= { expectedRevision: snapshot.revision, operationId: crypto.randomUUID(), capitalAtoms, maxLossAtoms, completeSets: Number(sets), reason: reason.trim() };
      await onFund(market.marketId, operation.current);
      operation.current = null;
      setConfirmed(false);
    } catch (failure) { setError(failure instanceof Error ? failure.message : "Не удалось выделить капитал Smart MM."); }
  }
  return <section className="panel mm-settings-panel"><h3>{t("Выделение капитала Smart MM")}</h3><p>{t("Средства Treasury переводятся в отдельный кошелёк рынка. Полные наборы полностью обеспечены; комиссии не пополняют этот резерв.")}</p><p>{t("Глобальный предел: {value} VUSD", { value: formatAutomaticAtoms(market.effective.capitalAtoms, locale, false) })}</p>
    {market.fundedCapitalAtoms > 0 && <p className="ops-notice">{t("Уже выделено: {amount}. Укажите новый общий капитал; полные наборы добавляются к существующим.", { amount: formatAutomaticAtoms(market.fundedCapitalAtoms, locale) })}</p>}
    <div className="mm-fields"><div className="ops-field"><span className="mm-field-label"><label htmlFor="amm-fund-capital">{t("Общий выделенный капитал (VUSD)")}</label><MmInfo label={t("Общий выделенный капитал (VUSD)")} tip="Капитал переводится из Treasury и резервируется за этим рынком. Он недоступен для финансирования других рынков." /></span><input id="amm-fund-capital" type="number" min="0.0001" step="0.0001" value={capital} disabled={disabled} onChange={event => { changed(); setCapital(event.target.value); }} /></div><div className="ops-field"><span className="mm-field-label"><label htmlFor="amm-fund-loss">{t("Лимит потерь капитала (VUSD)")}</label><MmInfo label={t("Лимит потерь капитала (VUSD)")} tip="Максимальный разрешённый убыток из выделенного обеспечения. Не может превышать капитал и действующие риск-лимиты." /></span><input id="amm-fund-loss" type="number" min="0" step="0.0001" value={loss} disabled={disabled} onChange={event => { changed(); setLoss(event.target.value); }} /></div><div className="ops-field"><span className="mm-field-label"><label htmlFor="amm-fund-sets">{t("Дополнительные полные наборы")}</label><MmInfo label={t("Дополнительные полные наборы")} tip="Один полный набор содержит YES и NO и требует 1 VUSD обеспечения. Оставшийся капитал хранится в кошельке рынка." /></span><input id="amm-fund-sets" type="number" min="0" step="1" value={sets} disabled={disabled} onChange={event => { changed(); setSets(event.target.value); }} /></div></div>
    <div className="ops-field"><label htmlFor="amm-fund-reason">{t("Причина выделения капитала")}</label><input id="amm-fund-reason" value={reason} minLength={5} maxLength={500} disabled={disabled} onChange={event => { changed(); setReason(event.target.value); }} /></div><label className="amm-inherit"><input type="checkbox" checked={confirmed} disabled={disabled} onChange={event => setConfirmed(event.target.checked)} />{t("Подтверждаю выделение указанного капитала и лимит потерь.")}</label>{error && <p role="alert" className="mm-error">{t(error)}</p>}<button type="button" className="button button--primary" disabled={disabled || !confirmed} onClick={() => void submit()}>{t(busy ? "Сохранение…" : "Выделить капитал")}</button>
  </section>;
}

function ExecutionHistory({ snapshot, mockMode, initialMarket, revision }: { snapshot: AutomaticSnapshot; mockMode: boolean; initialMarket: string; revision: number }) {
  const { t, locale } = useAdminI18n();
  const [market, setMarket] = useState(initialMarket); const [source, setSource] = useState(""); const [offset, setOffset] = useState(0);
  const [result, setResult] = useState<{ key: string; page: AutomaticHistoryPage; error: string } | null>(null);
  const requestKey = `${market}:${source}:${offset}:${revision}`;
  useEffect(() => {
    let cancelled = false;
    const task = mockMode ? Promise.resolve(mockAutomaticHistory(offset)) : getAutomaticHistory(market, source, offset);
    void task.then(page => { if (!cancelled) setResult({ key: requestKey, page, error: "" }); }).catch((failure: unknown) => { if (!cancelled) setResult({ key: requestKey, page: { items: [], total: 0, offset, limit: 50 }, error: failure instanceof Error ? failure.message : "Не удалось загрузить историю Automatic." }); });
    return () => { cancelled = true; };
  }, [market, source, offset, mockMode, requestKey]);
  const ready = result?.key === requestKey; const page = ready ? result.page : null;
  const money = (atoms: number) => formatAutomaticAtoms(atoms, locale);
  return <section className="panel mm-settings-panel"><h2>{t("История исполнений")}</h2><p>{t("Котировки, риск и комиссии сохраняются вместе с исполнением. Отказ не означает списание средств.")}</p><div className="amm-filters"><div className="ops-field"><label htmlFor="amm-history-market">{t("Рынок")}</label><select id="amm-history-market" value={market} onChange={event => { setMarket(event.target.value); setOffset(0); }}><option value="">{t("Все рынки")}</option>{snapshot.markets.map(item => <option key={item.marketId} value={item.marketId}>{t(item.title)}</option>)}</select></div><div className="ops-field"><label htmlFor="amm-history-source">{t("Источник ликвидности")}</label><select id="amm-history-source" value={source} onChange={event => { setSource(event.target.value); setOffset(0); }}><option value="">{t("Все источники")}</option><option value="P2P">P2P</option><option value="SmartMM">Smart MM</option><option value="ClassicMM">Classic MM</option><option value="None">{t("Без исполнения")}</option></select></div></div>
    {!ready ? <p aria-live="polite">{t("Загрузка истории…")}</p> : result.error ? <p role="alert" className="mm-error">{t(result.error)}</p> : <><div className="table-wrap"><table className="data-table ops-table amm-history"><thead><tr>{["Дата и время", "Рынок", "Источник ликвидности", "Исход", "Количество", "Цена исполнения", "Стоимость", "Комиссия", "Котировка YES до → после", "Риск до → после", "Состояние Smart MM", "Детали"].map(label => <th key={label}>{t(label)}</th>)}</tr></thead><tbody>{page?.items.map(item => <tr key={item.id}><td>{new Date(item.createdAt).toLocaleString(locale === "en" ? "en-GB" : "ru-RU", { timeZone: "UTC" })} UTC</td><td>{t(snapshot.markets.find(row => row.marketId === item.marketId)?.title ?? item.marketId)}</td><td>{item.liquiditySource === "SmartMM" ? "Smart MM" : item.liquiditySource === "None" ? t("Без исполнения") : item.liquiditySource}</td><td>{t(item.outcomeLabel || item.outcomeId)}</td><td>{item.quantity}</td><td>{money(item.priceAtoms)}</td><td>{money(item.grossAtoms)}</td><td>{money(item.feeAtoms)}</td><td>{item.yesPriceBeforeAtoms != null && item.yesPriceAfterAtoms != null ? `${money(item.yesPriceBeforeAtoms)} → ${money(item.yesPriceAfterAtoms)}` : "—"}</td><td>{item.riskBeforeAtoms != null && item.riskAfterAtoms != null ? `${money(item.riskBeforeAtoms)} → ${money(item.riskAfterAtoms)}` : "—"}</td><td>{item.mmStatus ? t(automaticStatusLabels[item.mmStatus] ?? item.mmStatus) : "—"}</td><td><details><summary>{t("Детали")}</summary><dl className="amm-history-details"><dt>Market ID</dt><dd>{item.marketId}</dd><dt>Order ID</dt><dd>{item.orderId}</dd><dt>User ID</dt><dd>{item.userId ?? t("Системный счёт")}</dd><dt>Account ID</dt><dd>{item.accountId}</dd><dt>Outcome ID</dt><dd>{item.outcomeId}</dd><dt>{t("Сторона")}</dt><dd>{t(item.side === "Buy" ? "Покупка" : item.side === "Sell" ? "Продажа" : item.side)}</dd><dt>Fill ID</dt><dd>{item.fillId ?? "—"}</dd>{item.reason && <><dt>{t("Причина ограничения / отказа")}</dt><dd>{t(automaticErrorMessages[item.reason] ?? item.reason)}</dd></>}</dl></details></td></tr>)}</tbody></table></div>{!page?.items.length && <p className="amm-empty">{t("Исполнений по выбранным фильтрам пока нет.")}</p>}<div className="amm-pagination"><button type="button" className="button button--secondary" disabled={offset === 0} onClick={() => setOffset(value => Math.max(0, value - 50))}>{t("Назад")}</button><span>{t("Записей: {count}", { count: page?.total ?? 0 })}</span><button type="button" className="button button--secondary" disabled={!page || offset + page.items.length >= page.total} onClick={() => setOffset(value => value + 50)}>{t("Далее")}</button></div></>}
  </section>;
}
