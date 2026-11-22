"use client";

import Link from "next/link";
import { useEffect, useRef, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { getMarketMaking, updateMarketMaking } from "@/lib/admin-client-api";
import { applyMockMarketMakingUpdate } from "@/lib/market-making-mock";
import { changedMmParameters, increasesMmRisk, marketMakingDraft, marketMakingUpdate, mmErrorMessages, mmLimitFields, mmMetricFields, mmQuoteFields, mmStatusLabels, mmUsagePercent, mmUtcPeriods, type MarketMakingDraft, type MarketMakingSnapshot, type MmLimitKey } from "@/lib/market-making";
import { Badge, PageHeader } from "./ui";
import { Icon } from "./icon";

import { MmInfo } from "./mm-info";
export { MmInfo } from "./mm-info";

const categoryNames: Record<string, string> = { crypto: "Криптовалюты", sports: "Спорт", politics: "Политика", economics: "Экономика", weather: "Погода", science: "Наука" };

export function MarketMakingControl({ initial, mockMode, embedded = false }: { initial: MarketMakingSnapshot; mockMode: boolean; embedded?: boolean }) {
  const { t, locale } = useAdminI18n();
  const [snapshot, setSnapshot] = useState(initial);
  const [baseline, setBaseline] = useState(initial);
  const [storedDraft, setDraft] = useState(() => marketMakingDraft(initial));
  let draft = storedDraft;
  const [previousSnapshot, setPreviousSnapshot] = useState(initial);
  if (previousSnapshot !== snapshot) {
    setPreviousSnapshot(snapshot);
    const next = marketMakingDraft(snapshot);
    if (!changedMmParameters(baseline, draft).length) {
      setBaseline(snapshot);
      draft = next;
    } else {
      const existing = new Map(draft.categories.map(row => [row.categoryId, row]));
      draft = { ...draft, categories: next.categories.map(row => existing.get(row.categoryId) ?? row) };
      const saved = new Map(baseline.categories.map(row => [row.categoryId, row]));
      setBaseline({ ...baseline, categories: snapshot.categories.map(row => saved.get(row.categoryId) ?? row) });
    }
    setDraft(draft);
  }
  const [reason, setReason] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [pending, setPending] = useState(false);
  const [reviewDraft, setReviewDraft] = useState<MarketMakingDraft | null>(null);
  const [expanded, setExpanded] = useState<string | null>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const saving = useRef(false);
  const readVersion = useRef(0);
  const number = (value: number) => value.toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 4 });
  const money = (value: number) => `${number(value)} VUSD`;
  const categoryName = (id: string) => { const category = snapshot.categories.find((item) => item.categoryId === id); return category ? t(categoryNames[category.slug] ?? category.title) : id; };
  const reasonText = (value: string) => value.split(";").map((code) => t(mmErrorMessages[code.trim()] ?? code.trim())).join(" ");
  const localizedError = (value: string) => Object.values(mmErrorMessages).reduce((message, text) => message.replaceAll(text, t(text)), t(value));
  const changes = changedMmParameters(baseline, draft);
  const reviewChanges = reviewDraft ? changedMmParameters(baseline, reviewDraft) : [];
  const active = snapshot.settings.mode === "EXCHANGE_WITH_MM";
  const periods = mmUtcPeriods(snapshot.updatedAt);
  const day = snapshot.metrics.dailyPeriodStart?.slice(0, 10) ?? periods.day;
  const month = snapshot.metrics.monthlyPeriodStart?.slice(0, 7) ?? periods.month;

  useEffect(() => {
    if (mockMode) return;
    let cancelled = false;
    let inFlight = false;
    const refresh = async () => {
      if (inFlight || saving.current || document.visibilityState === "hidden") return;
      inFlight = true;
      const version = ++readVersion.current;
      try { const remote = await getMarketMaking(); if (!cancelled && version === readVersion.current) setSnapshot(remote); }
      catch (failure) { if (!cancelled && version === readVersion.current) setError(failure instanceof Error ? failure.message : "Не удалось обновить показатели Market Making."); }
      finally { inFlight = false; }
    };
    const interval = window.setInterval(() => void refresh(), 5_000);
    const visible = () => { if (document.visibilityState === "visible") void refresh(); };
    document.addEventListener("visibilitychange", visible);
    return () => { cancelled = true; window.clearInterval(interval); document.removeEventListener("visibilitychange", visible); };
  }, [mockMode]);

  useEffect(() => { if (reviewDraft && !dialog.current?.open) dialog.current?.showModal(); }, [reviewDraft]);

  function closeReview() { dialog.current?.close(); setReviewDraft(null); }
  function review(next: MarketMakingDraft) {
    setError(""); setNotice("");
    try {
      marketMakingUpdate(baseline, next, reason);
      if (reason.trim().length < 5 || reason.trim().length > 500 || (reason.match(/[\p{L}\p{N}]/gu)?.length ?? 0) < 3) throw new Error("Укажите причину от 5 до 500 символов, содержащую не менее трёх букв или цифр.");
      if (next.mode === "EXCHANGE_WITH_MM" && !next.categories.some((category) => category.enabled)) throw new Error("Выберите хотя бы одну категорию для Market Making.");
      setReviewDraft(next);
    } catch (failure) { setError(failure instanceof Error ? failure.message : "Проверьте заполнение полей"); }
  }
  async function save() {
    if (!reviewDraft || pending) return;
    saving.current = true; ++readVersion.current;
    setPending(true); setError("");
    try {
      const input = marketMakingUpdate(baseline, reviewDraft, reason, true);
      const remote = mockMode ? applyMockMarketMakingUpdate(snapshot, input) : await updateMarketMaking(input);
      setSnapshot(remote); setBaseline(remote); setDraft(marketMakingDraft(remote)); setReason("");
      setNotice("Настройки Market Making сохранены."); closeReview();
    } catch (failure) { setError(failure instanceof Error ? failure.message : "Не удалось сохранить настройки Market Making."); }
    finally { saving.current = false; setPending(false); }
  }
  async function refresh() {
    if (saving.current) return;
    const version = ++readVersion.current;
    setError("");
    try { if (!mockMode) { const remote = await getMarketMaking(); if (version === readVersion.current) setSnapshot(remote); } }
    catch (failure) { if (version === readVersion.current) setError(failure instanceof Error ? failure.message : "Не удалось обновить показатели Market Making."); }
  }
  function editLimit(key: MmLimitKey, value: string, categoryId?: string) {
    setDraft((current) => categoryId ? { ...current, categories: current.categories.map((category) => category.categoryId === categoryId ? { ...category, overrides: { ...category.overrides, [key]: value } } : category) }
      : { ...current, limits: { ...current.limits, [key]: value } });
  }
  const field = (key: MmLimitKey, label: string, tip: string, categoryId?: string) => {
    const current = categoryId ? draft.categories.find((category) => category.categoryId === categoryId)!.overrides[key] : draft.limits[key];
    const id = `mm-${categoryId ?? "global"}-${key}`;
    return <div className="ops-field" key={key}>
      <span className="mm-field-label"><label htmlFor={id}>{t(label)}</label><MmInfo label={t(label)} tip={tip} /></span>
      <div className="mm-money-input"><input id={id} type="number" min="0" step="0.0001" value={current} placeholder={categoryId ? draft.limits[key] : undefined} disabled={!snapshot.canManage || pending} onChange={(event) => editLimit(key, event.target.value, categoryId)} /><span>VUSD</span></div>
      {categoryId ? <small>{t("Глобальный предел: {value} VUSD", { value: draft.limits[key] })}</small> : null}
    </div>;
  };
  const changeValue = (value: string, label: string) => value === "" ? t("Глобальный лимит") : value === "true" ? t("Включено") : value === "false" ? t("Отключено") : value === "EXCHANGE_ONLY" ? "OFF · Exchange Only" : value === "EXCHANGE_WITH_MM" ? "ON · Exchange + Market Maker" : mmLimitFields.some((item) => item.label === label) ? `${value} VUSD` : value;

  return <div className="mm-workspace">
    {!embedded && <PageHeader eyebrow={t("Собственная ликвидность")} title="Market Making" description={t("Premarex дополняет ликвидность участников в пределах капитала и сценарного риска.")} actions={<button type="button" className="button button--secondary" disabled={pending} onClick={() => void refresh()}><Icon name="refresh" width={16} height={16} />{t("Обновить")}</button>} />}
    <section className="mm-mode-panel" aria-label={t("Режим MM")}>
      <div><span className="eyebrow">{t("Режим торговли")}</span><h2>{active ? "ON · Exchange + Market Maker" : "OFF · Exchange Only"}</h2><p>{t(active ? "Premarex может исполнять заявки в пределах утверждённых лимитов." : "Сделки исполняются между участниками и внешними поставщиками ликвидности.")}</p></div>
      <button type="button" role="switch" aria-checked={active} aria-label={t("Режим MM")} className={`mm-mode-switch ${active ? "mm-mode-switch--on" : ""}`} disabled={!snapshot.canManage || pending} onClick={() => review({ ...(active ? marketMakingDraft(baseline) : draft), mode: active ? "EXCHANGE_ONLY" : "EXCHANGE_WITH_MM" })}><span /><strong>{active ? "ON" : "OFF"}</strong></button>
    </section>
    {!snapshot.canManage ? <p className="ops-notice ops-notice--warning">{t("Просмотр доступен администратору. Изменения доступны только SUPER_ADMIN.")}</p> : null}
    {snapshot.settings.stopReason ? <p className="ops-notice ops-notice--warning">{t("Причина остановки: {reason}", { reason: reasonText(snapshot.settings.stopReason) })}</p> : null}
    {snapshot.metrics.status === "DAILY_PAUSED" ? <p className="ops-notice ops-notice--warning">{t("После завершения суток UTC требуется ручное возобновление.")}<button type="button" className="button button--secondary" disabled={!snapshot.canManage || pending} onClick={() => review({ ...draft, mode: "EXCHANGE_WITH_MM" })}>{t("Возобновить MM")}</button></p> : null}
    <div className="mm-periods"><span>{t("Сутки UTC: {date}", { date: day })}</span><span>{t("Месяц UTC: {date}", { date: month })}</span><span>{t("Автообновление каждые 5 секунд")}</span></div>
    <section className="ops-metrics mm-metrics" aria-label={t("Мониторинг MM")}>
      {mmMetricFields.map(({ key, label, tip }) => <article className="ops-metric" key={key} data-mm-metric={key}>
        <div><span>{t(label)}</span><MmInfo label={t(label)} tip={tip} /></div>
        <strong className={(key === "dailyPnl" || key === "monthlyPnl") && snapshot.metrics[key] < 0 ? "ops-negative" : undefined}>{key === "status" ? t(mmStatusLabels[snapshot.metrics.status] ?? snapshot.metrics.status) : key === "activeMmOrders" ? number(snapshot.metrics[key]) : money(snapshot.metrics[key])}</strong>
        <small>{key === "currentRisk" ? t("Лимит: {value} VUSD", { value: number(snapshot.settings.limits.globalRiskLimit) }) : key === "dailyVolume" ? t("Лимит: {value} VUSD", { value: number(snapshot.settings.limits.dailyVolumeLimit) }) : key === "monthlyVolume" ? t("Лимит: {value} VUSD", { value: number(snapshot.settings.limits.monthlyVolumeLimit) }) : key.startsWith("daily") ? "UTC" : key.startsWith("monthly") ? "UTC" : key === "status" ? active ? "Exchange + Market Maker" : "Exchange Only" : "\u00a0"}</small>
      </article>)}
    </section>
    <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Капитал и глобальные лимиты")}</h2><p>{t("Все суммы в VUSD. Глобальные ограничения действуют одновременно для всех категорий.")}</p></div><Badge tone="info">VUSD · UTC</Badge></div><div className="mm-fields">{mmLimitFields.map(({ key, label, tip }) => field(key, label, tip))}</div></section>
    <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Глубина стакана")}</h2><p>{t("Цена и spread рассчитываются существующим Quote Engine.")}</p></div></div><div className="mm-fields mm-fields--quotes">{mmQuoteFields.map(({ key, label, tip }) => <div className="ops-field" key={key}><span className="mm-field-label"><label htmlFor={`mm-${key}`}>{t(label)}</label><MmInfo label={t(label)} tip={tip} /></span><input id={`mm-${key}`} type="number" min="1" max={key === "quoteLevels" ? 10 : 1_000_000} step="1" value={draft[key]} disabled={!snapshot.canManage || pending} onChange={(event) => setDraft((current) => ({ ...current, [key]: event.target.value }))} /><small>{t(key === "quoteLevels" ? "По умолчанию: 3 уровня с каждой стороны" : "По умолчанию: 4 контракта")}</small></div>)}</div></section>
    <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Категории Market Making")}</h2><p>{t("Пустое поле использует глобальный лимит. Индивидуальный лимит не может превысить глобальный.")}</p></div></div>
      <div className="table-wrap"><table className="data-table ops-table mm-category-table"><thead><tr><th>{t("Категория")}</th><th>{t("Состояние MM")}</th><th>{t("Текущий риск")} / {t("Лимит")}</th><th>{t("Дневной объём")}</th><th>{t("Месячный объём")}</th><th>{t("Индивидуальные лимиты")}</th></tr></thead><tbody>
        {snapshot.categories.map((category) => { const edited = draft.categories.find((item) => item.categoryId === category.categoryId)!; const usage = mmUsagePercent(category.currentRisk, category.effectiveLimits.globalRiskLimit); return <tr key={category.categoryId}><td><label className="mm-category-check"><input type="checkbox" checked={edited.enabled} disabled={!snapshot.canManage || pending} onChange={(event) => setDraft((current) => ({ ...current, categories: current.categories.map((item) => item.categoryId === category.categoryId ? { ...item, enabled: event.target.checked } : item) }))} />{categoryName(category.categoryId)}</label></td>
          <td><Badge tone={category.stopReason || category.dailyPausedUntil || active && category.enabled && ["STOPPED", "VOLUME_PAUSED", "DAILY_PAUSED", "STALE"].includes(snapshot.metrics.status) ? "warning" : active && category.enabled ? "positive" : "neutral"}>{t(category.dailyPausedUntil ? "Дневная пауза" : category.stopReason ? "Остановлен" : active && category.enabled ? mmStatusLabels[snapshot.metrics.status] ?? "Включено" : "Отключено")}</Badge>{category.stopReason ? <small>{reasonText(category.stopReason)}</small> : null}</td><td><span className="ops-money">{money(category.currentRisk)} / {money(category.effectiveLimits.globalRiskLimit)}</span><small>{number(usage)}%</small><progress max="100" value={Math.min(100, usage)} aria-label={t("Использование риска: {category}", { category: categoryName(category.categoryId) })} /></td>
          <td><span className="ops-money">{money(category.dailyVolume)}</span><small>{number(mmUsagePercent(category.dailyVolume, category.effectiveLimits.dailyVolumeLimit))}% · {t("Лимит: {value} VUSD", { value: number(category.effectiveLimits.dailyVolumeLimit) })}</small></td>
          <td><span className="ops-money">{money(category.monthlyVolume)}</span><small>{number(mmUsagePercent(category.monthlyVolume, category.effectiveLimits.monthlyVolumeLimit))}% · {t("Лимит: {value} VUSD", { value: number(category.effectiveLimits.monthlyVolumeLimit) })}</small></td>
          <td><button type="button" className="button button--ghost" aria-expanded={expanded === category.categoryId} onClick={() => setExpanded(expanded === category.categoryId ? null : category.categoryId)}>{t("Лимиты: {category}", { category: categoryName(category.categoryId) })}<Icon name="chevron-down" width={14} height={14} /></button></td></tr>; })}
      </tbody></table></div>
      {expanded ? <section className="mm-category-editor" aria-label={t("Лимиты: {category}", { category: categoryName(expanded) })}><h3>{categoryName(expanded)}</h3><div className="mm-fields">{mmLimitFields.map(({ key, label, tip }) => field(key, label, tip, expanded))}</div></section> : null}
    </section>
    <p className="ops-notice"><Icon name="wallet" width={18} height={18} /><span>{t("Выбор категории разрешает котирование. Выделение капитала и согласование оценки выполняются в карточке рынка.")} <Link href="/events" className="text-link">{t("События и рынки")}<Icon name="arrow-right" width={14} height={14} /></Link></span></p>
    {snapshot.activationBlockers.length ? <section className="ops-notice ops-notice--warning"><Icon name="shield" width={18} height={18} /><div><strong>{t("Проверки перед активацией")}</strong><ul>{snapshot.activationBlockers.map((blocker) => <li key={blocker}>{reasonText(blocker)}</li>)}</ul></div></section> : null}
    {snapshot.settings.revision !== baseline.settings.revision ? <p className="ops-notice ops-notice--warning">{t("Настройки изменены другим администратором. Обновите данные.")}</p> : null}
    <section className="panel mm-save-panel"><div className="ops-field"><label htmlFor="mm-change-reason">{t("Причина изменения")}</label><input id="mm-change-reason" value={reason} disabled={!snapshot.canManage || pending} onChange={(event) => setReason(event.target.value)} minLength={5} maxLength={500} placeholder={t("Обоснование для журнала изменений")} /></div><div className="ops-actions"><span>{t("Изменено параметров: {count}", { count: changes.length })}</span><button className="button button--secondary" type="button" disabled={pending} onClick={() => { setBaseline(snapshot); setDraft(marketMakingDraft(snapshot)); setReason(""); setError(""); }}>{t("Сбросить изменения")}</button><button className="button button--primary" type="button" disabled={!snapshot.canManage || pending || changes.length === 0} onClick={() => review(draft)}>{t("Проверить и сохранить")}</button></div></section>
    {error && !reviewDraft ? <p role="alert" className="mm-error">{localizedError(error)}</p> : null}{notice ? <p role="status" className="mm-success">{t(notice)}</p> : null}
    <dialog ref={dialog} className="ops-dialog mm-confirm-dialog" aria-labelledby="mm-confirm-title" onCancel={(event) => { if (pending) event.preventDefault(); else setReviewDraft(null); }} onClose={() => setReviewDraft(null)}>
      {reviewDraft ? <><div className="ops-dialog__header"><h2 id="mm-confirm-title">{t(reviewDraft.mode === "EXCHANGE_WITH_MM" && !active ? "Подтвердить включение Market Making" : reviewDraft.mode === "EXCHANGE_ONLY" && active ? "Подтвердить отключение Market Making" : "Подтвердить настройки Market Making")}</h2><button type="button" className="icon-button" disabled={pending} onClick={closeReview} aria-label={t("Закрыть")}><Icon name="x" width={18} height={18} /></button></div>
        <p>{t("Изменения подтверждает SUPER_ADMIN. Второй администратор и дополнительная 2FA для режима не требуются.")}</p>
        {increasesMmRisk(baseline, reviewDraft) ? <p className="ops-notice ops-notice--warning">{t("Вы подтверждаете увеличение допустимого риска Premarex.")}</p> : null}
        <dl className="mm-confirm-summary"><div><dt>{t("Режим MM")}</dt><dd>{reviewDraft.mode === "EXCHANGE_WITH_MM" ? "ON · Exchange + Market Maker" : "OFF · Exchange Only"}</dd></div><div><dt>{t("Выбранные категории")}</dt><dd>{reviewDraft.categories.filter((category) => category.enabled).map((category) => categoryName(category.categoryId)).join(", ") || t("Нет")}</dd></div>{mmLimitFields.map(({ key, label }) => <div key={key}><dt>{t(label)}</dt><dd>{reviewDraft.limits[key]} VUSD</dd></div>)}</dl>
        {reviewDraft.mode === "EXCHANGE_ONLY" ? <p className="ops-notice">{t("Неисполненные заявки MM будут отменены. Позиции и обязательства сохраняются до settlement. Пользовательские заявки продолжают торговаться.")}</p> : null}
        <h3>{t("Список изменений")}</h3><ul className="mm-change-list">{reviewChanges.map((change, index) => <li key={index}><span>{change.categoryId ? `${categoryName(change.categoryId)} · ` : ""}{t(change.label)}</span><strong>{changeValue(change.before, change.label)} → {changeValue(change.after, change.label)}</strong></li>)}</ul>
        <p className="mm-confirm-reason">{t("Причина")}: {reason}</p>{error ? <p role="alert" className="mm-error">{localizedError(error)}</p> : null}<div className="ops-actions"><button type="button" className="button button--secondary" disabled={pending} onClick={closeReview}>{t("Отмена")}</button><button type="button" className={`button ${reviewDraft.mode === "EXCHANGE_ONLY" && active ? "button--danger" : "button--primary"}`} disabled={pending} onClick={() => void save()}>{t(pending ? "Сохранение…" : "Подтверждаю")}</button></div></> : null}
    </dialog>
  </div>;
}
