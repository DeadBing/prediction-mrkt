"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { AdminClientApiError, setNaturalCityActive, setNaturalCountryActive } from "@/lib/admin-client-api";
import type { NaturalCityConfig, NaturalCountryConfig } from "@/lib/admin-types";
import { formatNumber } from "@/lib/format";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

type Scope = "countries" | "cities";

type Row = {
  key: string;
  code: string;
  scope: Scope;
  primary: string;
  secondary: string;
  detail: string;
  isActive: boolean;
  updatedAt: string;
};

const countryRow = (country: NaturalCountryConfig, locale: "ru" | "en"): Row => ({
  key: `country:${country.code}`,
  code: country.code,
  scope: "countries",
  primary: locale === "en" ? country.nameEn : country.nameRu,
  secondary: country.code,
  detail: locale === "en" ? country.nameRu : country.nameEn,
  isActive: country.isActive,
  updatedAt: country.updatedAt,
});

const cityRow = (city: NaturalCityConfig, locale: "ru" | "en"): Row => ({
  key: `city:${city.code}`,
  code: city.code,
  scope: "cities",
  primary: locale === "en" ? city.cityNameEn : city.cityNameRu,
  secondary: `${locale === "en" ? city.countryNameEn : city.countryNameRu} · ${city.countryCode}`,
  detail: city.timeZoneId,
  isActive: city.isActive,
  updatedAt: city.updatedAt,
});

/**
 * Activation only decides whether the next occurrence opens markets: occurrences that already exist keep running to
 * settlement. Every change needs a recorded reason, exactly like the other audited admin mutations.
 */
export function NaturalActivationTable({
  countries,
  cities,
  mockMode,
}: {
  countries: NaturalCountryConfig[];
  cities: NaturalCityConfig[];
  mockMode: boolean;
}) {
  const { locale, t } = useAdminI18n();
  const router = useRouter();
  const [scope, setScope] = useState<Scope>("countries");
  const [countryRows, setCountryRows] = useState(countries);
  const [cityRows, setCityRows] = useState(cities);
  const [previous, setPrevious] = useState({ countries, cities });
  if (previous.countries !== countries || previous.cities !== cities) {
    setPrevious({ countries, cities }); setCountryRows(countries); setCityRows(cities);
  }
  const [editingKey, setEditingKey] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const [pendingKey, setPendingKey] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<Record<string, { tone: "success" | "error"; text: string }>>({});

  const rows = scope === "countries"
    ? countryRows.map((country) => countryRow(country, locale))
    : cityRows.map((city) => cityRow(city, locale));
  const activeCount = rows.filter((row) => row.isActive).length;

  const beginChange = (key: string) => {
    setEditingKey(key);
    setReason("");
    setFeedback((current) => { const next = { ...current }; delete next[key]; return next; });
  };

  const cancelChange = () => {
    setEditingKey(null);
    setReason("");
  };

  const applyChange = async (row: Row) => {
    const normalizedReason = reason.trim();
    if (normalizedReason.length < 5) {
      setFeedback((current) => ({ ...current, [row.key]: { tone: "error", text: t("Укажите содержательную причину") } }));
      return;
    }
    const nextActive = !row.isActive;
    setPendingKey(row.key);
    setFeedback((current) => { const next = { ...current }; delete next[row.key]; return next; });
    try {
      const result = mockMode ? { isActive: nextActive, code: row.code } : await (
        row.scope === "countries" ? setNaturalCountryActive : setNaturalCityActive
      )(row.code, { isActive: nextActive, reason: normalizedReason });
      const updatedAt = new Date().toISOString();
      if (row.scope === "countries") {
        setCountryRows(current => current.map(item => item.code === result.code ? { ...item, isActive: result.isActive, updatedAt } : item));
      } else {
        setCityRows(current => current.map(item => item.code === result.code ? { ...item, isActive: result.isActive, updatedAt } : item));
      }
      if (!mockMode) router.refresh();
      setEditingKey(null);
      setReason("");
      setFeedback((current) => ({
        ...current,
        [row.key]: { tone: "success", text: t(nextActive ? "Активировано для следующего периода" : "Деактивировано; текущие рынки дойдут до расчёта") },
      }));
    } catch (error) {
      setFeedback((current) => ({
        ...current,
        [row.key]: { tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Ошибка операции") },
      }));
    } finally {
      setPendingKey(null);
    }
  };

  return (
    <>
      <div className="list-toolbar">
        <div className="segmented-control">
          {(["countries", "cities"] as const).map((option) => (
            <button
              className={scope === option ? "segmented-control__active" : ""}
              type="button"
              key={option}
              onClick={() => { setScope(option); cancelChange(); }}
            >
              {t(option === "countries" ? "Страны · землетрясения" : "Города · температура")}{" "}
              <b>{option === "countries" ? countryRows.length : cityRows.length}</b>
            </button>
          ))}
        </div>
        <div className="toolbar-actions">
          <span className="dispute-toolbar__hint">
            <Icon name="help" width={13} height={13} />
            {t("Активно · {active} из {total}", { active: formatNumber(activeCount, locale), total: formatNumber(rows.length, locale) })}
          </span>
        </div>
      </div>
      <div className="table-scroll">
        <table className="data-table natural-activation-table">
          <thead>
            <tr>
              <th>{t(scope === "countries" ? "Страна" : "Город")}</th>
              <th>{t("Код")}</th>
              <th>{t(scope === "countries" ? "Название на другом языке" : "Часовой пояс")}</th>
              <th>{t("Активна")}</th>
              <th>{t("Изменено")}</th>
              <th>{t("Действие")}</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const rowFeedback = feedback[row.key];
              const editing = editingKey === row.key;
              const actionLabel = row.isActive ? "Деактивировать" : "Активировать";
              return (
                <tr key={row.key}>
                  <td><strong>{row.primary}</strong><small className="muted-value"> {row.secondary}</small></td>
                  <td><code>{row.code}</code></td>
                  <td>{row.detail}</td>
                  <td><Badge tone={row.isActive ? "positive" : "neutral"} dot>{t(row.isActive ? "Активна" : "Отключена")}</Badge></td>
                  <td><LocalDateTime value={row.updatedAt} /></td>
                  <td>
                    <div className="user-action-cell">
                      {editing ? (
                        <div className="user-action-editor">
                          <input
                            value={reason}
                            maxLength={500}
                            onChange={(event) => setReason(event.target.value)}
                            aria-label={t("Причина операции · {action} · {code}", { action: t(actionLabel), code: row.code })}
                            placeholder={t("Обязательная причина")}
                            disabled={pendingKey !== null}
                            autoFocus
                          />
                          <div>
                            <button className="button button--ghost" type="button" onClick={cancelChange} disabled={pendingKey !== null}>{t("Отмена")}</button>
                            <button
                              className={`button ${row.isActive ? "button--danger" : "button--secondary"}`}
                              type="button"
                              onClick={() => void applyChange(row)}
                              disabled={pendingKey !== null || reason.trim().length < 5}
                            >
                              {pendingKey === row.key ? <span className={row.isActive ? "button-spinner" : "button-spinner button-spinner--dark"} /> : null}
                              {pendingKey === row.key ? "…" : t("Подтвердить")}
                            </button>
                          </div>
                        </div>
                      ) : (
                        <button
                          className={`button ${row.isActive ? "button--danger" : "button--secondary"}`}
                          type="button"
                          onClick={() => beginChange(row.key)}
                          disabled={pendingKey !== null || editingKey !== null}
                        >
                          <Icon name={row.isActive ? "pause" : "play"} width={14} height={14} /> {t(actionLabel)}
                        </button>
                      )}
                      {rowFeedback ? <small className={`inline-feedback inline-feedback--${rowFeedback.tone}`} role="status">{rowFeedback.text}</small> : null}
                    </div>
                  </td>
                </tr>
              );
            })}
          </tbody>
          {!rows.length ? <tbody><tr><td colSpan={6}><div className="table-empty"><strong>{t("Список пуст")}</strong><span>{t("Автоматика не найдёт ни одной активной записи для следующего периода.")}</span></div></td></tr></tbody> : null}
        </table>
      </div>
      <div className="table-footer">
        <span>{t("Деактивация действует только на следующий период; уже открытые рынки доходят до расчёта.")}</span>
      </div>
    </>
  );
}
