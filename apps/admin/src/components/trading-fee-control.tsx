"use client";

import { useRef, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { getTradingFees, updateTradingFees } from "@/lib/admin-client-api";
import { applyMockTradingFeeUpdate } from "@/lib/trading-fees-mock";
import { tradingFeeDraft, tradingFeeMetricFields, tradingFeeRateFields, tradingFeeUpdate, tradingFeeVusd,
  type TradingFeeRateKey, type TradingFeeSnapshot } from "@/lib/trading-fees";
import { MmInfo } from "./market-making-control";
import { PageHeader } from "./ui";
import { Icon } from "./icon";

export function TradingFeeControl({ initial, mockMode }: { initial: TradingFeeSnapshot; mockMode: boolean }) {
  const { t, locale } = useAdminI18n();
  const [snapshot, setSnapshot] = useState(initial);
  const [draft, setDraft] = useState(() => tradingFeeDraft(initial));
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const busy = useRef(false);
  const number = (value: number, digits = 4) => value.toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: digits });
  const money = (atoms: number) => `${number(tradingFeeVusd(atoms))} VUSD`;
  const percent = (value: number) => `${number(value * 100, 6)}%`;
  const disabled = !snapshot.settings.canEdit || pending;
  const changed = JSON.stringify(draft) !== JSON.stringify(tradingFeeDraft(snapshot));
  const categoryName = (title: string) => t(title);

  async function run(save: boolean) {
    if (busy.current) return;
    busy.current = true; setPending(true); setError(""); setNotice("");
    try {
      const remote = save ? (mockMode ? applyMockTradingFeeUpdate(snapshot, tradingFeeUpdate(snapshot, draft)) : await updateTradingFees(tradingFeeUpdate(snapshot, draft)))
        : mockMode ? snapshot : await getTradingFees();
      setSnapshot(remote); setDraft(tradingFeeDraft(remote));
      if (save) setNotice("Настройки торговых комиссий сохранены.");
    } catch (failure) { setError(failure instanceof Error ? failure.message : "Не удалось обновить торговые комиссии."); }
    finally { busy.current = false; setPending(false); }
  }
  function rateInput(key: TradingFeeRateKey, categoryId?: string) {
    const field = tradingFeeRateFields.find(item => item.key === key)!;
    const category = categoryId ? draft.categories.find(item => item.categoryId === categoryId) : undefined;
    const id = `fees-${categoryId ?? "global"}-${key}`;
    return <div className="ops-field"><span className="mm-field-label"><label htmlFor={id}>{t(field.label)}</label><MmInfo label={t(field.label)} tip={field.tip} /></span>
      <input id={id} type="number" min="0" max="1" step="0.000001" value={category ? category[key] : draft[key]} disabled={disabled}
        placeholder={category ? draft[key] : undefined} aria-label={categoryId ? `${t(field.label)} · ${categoryName(snapshot.settings.categories.find(item => item.categoryId === categoryId)!.title)}` : t(field.label)}
        onChange={event => setDraft(current => categoryId ? { ...current, categories: current.categories.map(item => item.categoryId === categoryId ? { ...item, [key]: event.target.value } : item) } : { ...current, [key]: event.target.value })} />
      {!category ? <small>{t("Ставка задаётся десятичной дробью: 0.04 = 4%.")}</small> : null}</div>;
  }

  return <div className="mm-workspace trading-fees-workspace">
    <PageHeader eyebrow={t("Торговые комиссии")} title="Trading Fees" description={t("Ставки Maker/Taker и комиссионный доход по фактически исполненным сделкам.")}
      actions={<button type="button" className="button button--secondary" disabled={pending} onClick={() => void run(false)}><Icon name="refresh" width={16} height={16} />{t("Обновить")}</button>} />
    {!snapshot.settings.canEdit ? <p className="ops-notice ops-notice--warning">{t("Просмотр доступен администратору. Изменения доступны только SUPER_ADMIN.")}</p> : null}
    <section className="ops-metrics mm-metrics" aria-label={t("Комиссионный доход")}>
      {tradingFeeMetricFields.map(({ key, label, tip }) => <article className="ops-metric" key={key}><div><span>{t(label)}</span><MmInfo label={t(label)} tip={tip} /></div>
        <strong>{key === "effectiveFeeRate" ? percent(snapshot.revenue[key]) : money(snapshot.revenue[key])}</strong>
        <small>{key === "todayRevenueAtoms" ? `${snapshot.revenue.todayStart.slice(0, 10)} · UTC` : key === "monthRevenueAtoms" ? `${snapshot.revenue.monthStart.slice(0, 7)} · UTC` : t("За всё время")}</small>
      </article>)}
    </section>
    <form onSubmit={event => { event.preventDefault(); void run(true); }}>
      <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Глобальные ставки комиссий")}</h2><p>{t("Комиссия = количество × ставка × цена × (1 − цена). Цена выражена в VUSD.")}</p></div></div>
        <div className="mm-fields mm-fields--quotes">{tradingFeeRateFields.map(field => <div key={field.key}>{rateInput(field.key)}</div>)}</div>
      </section>
      <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Ставки по категориям")}</h2><p>{t("Пустая ставка использует глобальную. Ноль явно отключает комиссию этого типа в категории.")}</p></div><MmInfo label={t("Ставки по категориям")} tip="Категория может переопределить ставки Maker и Taker независимо. Пустые поля наследуют соответствующие глобальные ставки." /></div>
        <div className="table-scroll"><table className="data-table ops-table trading-fees-table"><thead><tr><th>{t("Категория")}</th><th>{t("Ставка Taker")}</th><th>{t("Ставка Maker")}</th><th>{t("Действующие ставки")}</th><th>{t("Глобальные ставки")}</th></tr></thead><tbody>
          {snapshot.settings.categories.map(category => { const edited = draft.categories.find(item => item.categoryId === category.categoryId)!;
            return <tr key={category.categoryId}><td><strong>{categoryName(category.title)}</strong></td><td>{rateInput("takerFeeRate", category.categoryId)}</td><td>{rateInput("makerFeeRate", category.categoryId)}</td>
              <td><small>Taker {percent(category.effectiveTakerFeeRate)}</small><small>Maker {percent(category.effectiveMakerFeeRate)}</small></td>
              <td><button type="button" className="button button--ghost" disabled={disabled || edited.takerFeeRate === "" && edited.makerFeeRate === ""} onClick={() => setDraft(current => ({ ...current, categories: current.categories.map(item => item.categoryId === category.categoryId ? { ...item, takerFeeRate: "", makerFeeRate: "" } : item) }))}>{t("Использовать глобальные")}</button></td></tr>; })}
        </tbody></table></div>
      </section>
      <p className="ops-notice">{t("Новые ставки действуют только для будущих исполнений. Уже начисленные комиссии сохраняются. Размещение, отмена неисполненной заявки и settlement бесплатны.")}</p>
      <div className="ops-actions"><button className="button button--secondary" type="button" disabled={pending || !changed} onClick={() => { setDraft(tradingFeeDraft(snapshot)); setError(""); setNotice(""); }}>{t("Сбросить изменения")}</button>
        <button className="button button--primary" type="submit" disabled={disabled || !changed}>{t(pending ? "Сохранение…" : "Сохранить ставки")}</button></div>
    </form>
    {error ? <p role="alert" className="mm-error">{t(error)}</p> : null}{notice ? <p role="status" className="mm-success">{t(notice)}</p> : null}
    <section className="panel mm-settings-panel"><div className="section-heading"><div><h2>{t("Комиссионный доход по категориям")}</h2><p>{t("Торговые комиссии учитываются отдельно от финансового результата собственного Market Making.")}</p></div><MmInfo label={t("Комиссионный доход по категориям")} tip="Фактический комиссионный доход и торговый объём каждой категории за всё время. Изменение ставки не пересчитывает прошлые сделки." /></div>
      <div className="table-scroll"><table className="data-table ops-table"><thead><tr><th>{t("Категория")}</th><th><span className="mm-field-label">{t("Комиссионный доход")}<MmInfo label={t("Комиссионный доход")} tip="Сумма фактически начисленных торговых комиссий за всё время. Финансовый результат Market Making сюда не входит." /></span></th>
        <th><span className="mm-field-label">{t("Общий торговый объём")}<MmInfo label={t("Общий торговый объём")} tip={tradingFeeMetricFields[2].tip} /></span></th><th><span className="mm-field-label">{t("Эффективная ставка комиссии")}<MmInfo label={t("Эффективная ставка комиссии")} tip={tradingFeeMetricFields[3].tip} /></span></th></tr></thead>
        <tbody>{snapshot.revenue.categories.map(category => <tr key={category.categoryId}><td>{categoryName(category.title)}</td><td>{money(category.revenueAtoms)}</td><td>{money(category.tradingVolumeAtoms)}</td><td>{percent(category.effectiveFeeRate)}</td></tr>)}</tbody></table></div>
    </section>
  </div>;
}
