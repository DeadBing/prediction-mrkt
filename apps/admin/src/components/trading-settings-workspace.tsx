"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import * as liveSettings from "@/lib/admin-client-api";
import { AdminClientApiError, type WhiteLabelSelectorOption,
  type CatalogAccessChange, type CatalogAccessSnapshot } from "@/lib/admin-client-api";
import { createDemoSettings, type DemoSettingsSeed, type SettingsApi } from "@/lib/admin-settings-demo";
import { useAdminSession } from "./admin-shell";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

/**
 * Trading Settings of a white label (ADR 0004): which part of the shared catalog its site shows. The platform allows
 * categories and events; the white label switches off what it does not want inside that set. Everything is shown
 * by default, and hiding never touches existing positions: holders can still sell, and markets settle as usual.
 */
export function TradingSettingsWorkspace({ demo }: { demo?: DemoSettingsSeed }) {
  const [api] = useState<SettingsApi>(() => demo ? createDemoSettings(demo) : liveSettings);
  const { t } = useAdminI18n();
  const session = useAdminSession();
  const isPlatform = session?.isPlatform === true;
  const [whiteLabels, setWhiteLabels] = useState<WhiteLabelSelectorOption[]>([]);
  const [selectorError, setSelectorError] = useState(false);
  const [selectorAttempt, setSelectorAttempt] = useState(0);
  const [whiteLabelId, setWhiteLabelId] = useState<string>(isPlatform ? "" : session?.whiteLabelId ?? "");
  useEffect(() => {
    if (!isPlatform) return;
    let cancelled = false;
    void api.getWhiteLabelSelector().then((options) => {
      if (cancelled) return;
      setWhiteLabels(options);
      setSelectorError(false);
      setWhiteLabelId((current) => current || options.find((option) => !option.isPlatform)?.id || options[0]?.id || "");
    }).catch(() => { if (!cancelled) setSelectorError(true); });
    return () => { cancelled = true; };
  }, [api, isPlatform, selectorAttempt]);

  return (
    <div className="page-stack">
      <header className="page-header">
        <div>
          <div className="eyebrow">{t("White Label")}</div>
          <h1>{t("Настройки торговли")}</h1>
          <p>{t("Какие категории и события общего каталога показывает сайт White Label. Скрытие не затрагивает открытые позиции: их можно продать, и рынки рассчитываются как обычно.")}</p>
        </div>
      </header>

      {isPlatform ? (
        <section className="panel">
          {selectorError && <p role="alert">{t("Не удалось загрузить список брендов.")} <button type="button" onClick={() => setSelectorAttempt(value => value + 1)}>{t("Повторить")}</button></p>}
          <label className="ops-field"><span>{t("White Label")}</span>
            <select value={whiteLabelId} onChange={(event) => setWhiteLabelId(event.target.value)} aria-label={t("White Label")}>
              {whiteLabels.map((option) => <option key={option.id} value={option.id}>{option.name}{option.isPlatform ? ` · ${t("платформа")}` : ""}</option>)}
            </select>
          </label>
        </section>
      ) : null}

      {whiteLabelId && <CatalogSettings key={whiteLabelId} whiteLabelId={whiteLabelId} api={api} isPlatformBrand={whiteLabels.some(brand => brand.id === whiteLabelId && brand.isPlatform)} />}
    </div>
  );
}

function CatalogSettings({ whiteLabelId, api, isPlatformBrand }: { whiteLabelId: string; api: SettingsApi; isPlatformBrand: boolean }) {
  const { t } = useAdminI18n();
  const requestVersion = useRef(0);
  const [snapshot, setSnapshot] = useState<CatalogAccessSnapshot | null>(null);
  const [search, setSearch] = useState("");
  const [pending, setPending] = useState(false);
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);

  const load = useCallback(async (query: string) => {
    const version = ++requestVersion.current;
    try {
      const result = await api.getCatalogAccess(whiteLabelId, query);
      if (version === requestVersion.current && result.whiteLabelId === whiteLabelId) setSnapshot(result);
    } catch (error) {
      if (version === requestVersion.current) setFeedback({ tone: "error", text: error instanceof AdminClientApiError ? error.message : "Не удалось загрузить настройки" });
    }
  }, [api, whiteLabelId]);

  useEffect(() => {
    const version = ++requestVersion.current;
    let cancelled = false;
    api.getCatalogAccess(whiteLabelId).then(result => {
      if (!cancelled && version === requestVersion.current && result.whiteLabelId === whiteLabelId) setSnapshot(result);
    }).catch((error: unknown) => {
      if (!cancelled && version === requestVersion.current) setFeedback({ tone: "error", text: error instanceof AdminClientApiError ? error.message : "Не удалось загрузить настройки" });
    });
    return () => { cancelled = true; };
  }, [api, whiteLabelId]);

  const change = async (action: () => Promise<unknown>) => {
    setPending(true);
    setFeedback(null);
    try {
      await action();
      await load(search);
      setFeedback({ tone: "success", text: t("Сохранено") });
    } catch (error) {
      setFeedback({ tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Не удалось сохранить") });
    } finally {
      setPending(false);
    }
  };

  const switches = (allowed: boolean, enabled: boolean, apply: (change: CatalogAccessChange) => Promise<unknown>) => (
    <>
      <td><input type="checkbox" aria-label={t("Разрешено платформой")} checked={allowed} disabled={pending || !snapshot?.canManagePlatform}
        onChange={(event) => void change(() => apply({ allowedByPlatform: event.target.checked }))} /></td>
      <td><input type="checkbox" aria-label={t("Показывать на сайте")} checked={enabled} disabled={pending || !snapshot?.canManageTenant || !allowed}
        onChange={(event) => void change(() => apply({ enabledByTenant: event.target.checked }))} /></td>
      <td><Badge tone={allowed && enabled ? "positive" : "neutral"} dot>{t(allowed && enabled ? "Виден" : "Скрыт")}</Badge></td>
    </>
  );

  return <>
      {feedback ? <p className={`inline-feedback inline-feedback--${feedback.tone}`} role="status">{feedback.text}</p> : null}

      {snapshot ? <>
        <section className="panel">
          <div className="panel__header"><div><h2>{t("Доступ к рынкам")}</h2>
            <p>{t("Выключенный доступ скрывает весь каталог на сайте {name}. Решение принимает платформа.", { name: snapshot.whiteLabelName })}</p></div>
            <label className="checkbox-row"><input type="checkbox" checked={snapshot.marketsEnabled} disabled={pending || !snapshot.canManagePlatform || isPlatformBrand}
              onChange={(event) => void change(() => api.setMarketsEnabled(snapshot.whiteLabelId, event.target.checked))} /> {t(snapshot.marketsEnabled ? "Включён" : "Выключен")}</label>
          </div>
        </section>

        <section className="panel">
          <div className="panel__header"><div><h2>{t("Категории")}</h2><p>{t("Новые события включённой категории появляются на сайте автоматически.")}</p></div></div>
          <div className="table-scroll"><table className="data-table">
            <thead><tr><th>{t("Категория")}</th><th>{t("Разрешено платформой")}</th><th>{t("Показывать на сайте")}</th><th>{t("Итог")}</th></tr></thead>
            <tbody>{snapshot.categories.map((category) => (
              <tr key={category.id}><td><strong>{category.title}</strong><br /><small className="muted-value">{category.slug}</small></td>
                {switches(category.allowedByPlatform, category.enabledByTenant, (value) => api.setCategoryAccess(snapshot.whiteLabelId, category.id, value))}</tr>
            ))}</tbody>
          </table></div>
        </section>

        <section className="panel">
          <div className="panel__header"><div><h2>{t("События")}</h2><p>{t("Отдельные события внутри разрешённых категорий.")}</p></div>
            <form className="compact-search" onSubmit={(event) => { event.preventDefault(); void load(search); }}>
              <input value={search} onChange={(event) => setSearch(event.target.value)} placeholder={t("Поиск события")} aria-label={t("Поиск события")} />
            </form>
          </div>
          <div className="table-scroll"><table className="data-table">
            <thead><tr><th>{t("Событие")}</th><th>{t("Категория")}</th><th>{t("Разрешено платформой")}</th><th>{t("Показывать на сайте")}</th><th>{t("Итог")}</th></tr></thead>
            <tbody>{snapshot.events.map((item) => (
              <tr key={item.id}>
                <td><strong>{item.title}</strong><br /><small className="muted-value">{t("Открытых рынков: {count}", { count: item.openMarkets })} · <LocalDateTime value={item.createdAt} /></small></td>
                <td>{snapshot.categories.find((category) => category.id === item.categoryId)?.title ?? "—"}</td>
                {switches(item.allowedByPlatform, item.enabledByTenant, (value) => api.setEventAccess(snapshot.whiteLabelId, item.id, value))}
              </tr>
            ))}
            {snapshot.events.length === 0 ? <tr><td colSpan={5}><div className="table-empty"><strong>{t("События не найдены")}</strong></div></td></tr> : null}</tbody>
          </table></div>
        </section>
      </> : null}
  </>;
}
